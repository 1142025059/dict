package gateway

import (
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"strings"
	"sync"
	"time"

	"dict/internal/core"
	"dict/internal/model"
)

type Config struct {
	MaxBodyBytes  int64
	MaxTextChars  int
	MaxConcurrent int
	RatePerSecond float64
	RateBurst     int
	Timeout       time.Duration
	APIKey        string
	AllowOrigin   string
}

type Deps struct {
	Translator     *core.Service
	Engine         core.Engine
	Models         *model.Manager // nil when using remote worker pool
	ExtraStatus    func() map[string]any
	PublicSettings func() map[string]any
	Shutdown       func() // non-nil only in desktop/local mode
}

type Server struct {
	cfg     Config
	deps    Deps
	slots   chan struct{}
	mu      sync.Mutex
	buckets map[string]*bucket
	lastGC  time.Time
}

type bucket struct {
	tokens float64
	last   time.Time
}

func New(cfg Config, deps Deps) *Server {
	if cfg.MaxBodyBytes <= 0 {
		cfg.MaxBodyBytes = 1 << 20
	}
	if cfg.MaxTextChars <= 0 {
		cfg.MaxTextChars = 20000
	}
	if cfg.MaxConcurrent <= 0 {
		cfg.MaxConcurrent = 32
	}
	if cfg.Timeout <= 0 {
		cfg.Timeout = 180 * time.Second
	}
	if cfg.RateBurst <= 0 {
		cfg.RateBurst = 60
	}
	return &Server{cfg: cfg, deps: deps, slots: make(chan struct{}, cfg.MaxConcurrent), buckets: make(map[string]*bucket), lastGC: time.Now()}
}

func (s *Server) Handler(staticHandler http.Handler) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /healthz", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, http.StatusOK, map[string]any{"status": "ok"})
	})
	mux.HandleFunc("GET /api/v1/status", s.handleStatus)
	mux.HandleFunc("GET /api/v1/settings", s.handleSettings)
	mux.HandleFunc("POST /api/v1/translate", s.withTranslationLimit(s.handleTranslate))
	mux.HandleFunc("POST /api/v1/models/download", s.handleModelDownload)
	mux.HandleFunc("POST /api/v1/models/unload", s.handleUnload)
	if s.deps.Shutdown != nil {
		mux.HandleFunc("POST /api/v1/local/shutdown", func(w http.ResponseWriter, r *http.Request) {
			writeJSON(w, http.StatusOK, map[string]string{"status": "shutting_down"})
			go func() { time.Sleep(150 * time.Millisecond); s.deps.Shutdown() }()
		})
	}
	if staticHandler != nil {
		mux.Handle("/", staticHandler)
	} else {
		mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) { http.NotFound(w, r) })
	}
	return s.middleware(mux)
}

func (s *Server) middleware(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("X-Frame-Options", "DENY")
		w.Header().Set("Referrer-Policy", "no-referrer")
		if strings.HasPrefix(r.URL.Path, "/api/") {
			w.Header().Set("Cache-Control", "no-store")
		}
		if s.cfg.AllowOrigin != "" {
			w.Header().Set("Access-Control-Allow-Origin", s.cfg.AllowOrigin)
			w.Header().Set("Vary", "Origin")
			w.Header().Set("Access-Control-Allow-Headers", "Content-Type, Authorization")
			w.Header().Set("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
			if r.Method == http.MethodOptions {
				w.WriteHeader(http.StatusNoContent)
				return
			}
		}
		if strings.HasPrefix(r.URL.Path, "/api/") {
			if !s.allowIP(clientIP(r)) {
				w.Header().Set("Retry-After", "1")
				writeJSON(w, http.StatusTooManyRequests, map[string]string{"error": "请求过于频繁，请稍后再试"})
				return
			}
			if r.Method == http.MethodPost && !strings.HasPrefix(strings.ToLower(r.Header.Get("Content-Type")), "application/json") {
				writeJSON(w, http.StatusUnsupportedMediaType, map[string]string{"error": "写接口必须使用 Content-Type: application/json"})
				return
			}
			if s.cfg.APIKey != "" {
				got := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
				if got != s.cfg.APIKey {
					writeJSON(w, http.StatusUnauthorized, map[string]string{"error": "需要有效的 API Key，请在页面右上角“访问设置”中填写"})
					return
				}
			}
		}
		next.ServeHTTP(w, r)
	})
}

func (s *Server) withTranslationLimit(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		select {
		case s.slots <- struct{}{}:
			defer func() { <-s.slots }()
		case <-r.Context().Done():
			return
		default:
			writeJSON(w, http.StatusTooManyRequests, map[string]string{"error": "当前并发请求较多，请稍后重试"})
			return
		}
		next(w, r)
	}
}

func (s *Server) handleTranslate(w http.ResponseWriter, r *http.Request) {
	r.Body = http.MaxBytesReader(w, r.Body, s.cfg.MaxBodyBytes)
	defer r.Body.Close()
	b, err := io.ReadAll(r.Body)
	if err != nil {
		writeJSON(w, http.StatusRequestEntityTooLarge, map[string]string{"error": "请求体过大"})
		return
	}
	var req core.Request
	if err := json.Unmarshal(b, &req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "JSON 格式无效"})
		return
	}
	if strings.TrimSpace(req.Text) == "" {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "请输入要翻译的内容"})
		return
	}
	if req.Target == "" {
		req.Target = "zh"
	}
	if err := core.ValidateRequest(req, s.cfg.MaxTextChars); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
		return
	}
	ctx, cancel := contextWithTimeout(r.Context(), s.cfg.Timeout)
	defer cancel()
	res, err := s.deps.Translator.Translate(ctx, req)
	if err != nil {
		status := http.StatusBadGateway
		if errors.Is(err, core.ErrEmptyText) || errors.Is(err, core.ErrUnsupportedLang) {
			status = http.StatusBadRequest
		}
		if errors.Is(err, contextDeadlineExceeded()) {
			status = http.StatusGatewayTimeout
		}
		writeJSON(w, status, map[string]string{"error": publicErrorMessage(err)})
		return
	}
	writeJSON(w, http.StatusOK, res)
}

func (s *Server) handleStatus(w http.ResponseWriter, r *http.Request) {
	ctx, cancel := contextWithTimeout(r.Context(), 3*time.Second)
	defer cancel()
	status := s.deps.Engine.Status(ctx)
	payload := map[string]any{"engine": status}
	if s.deps.Models != nil {
		payload["models"] = s.deps.Models.List()
	} else {
		payload["models"] = []any{}
	}
	if s.deps.ExtraStatus != nil {
		payload["runtime"] = s.deps.ExtraStatus()
	}
	writeJSON(w, http.StatusOK, payload)
}

func (s *Server) handleSettings(w http.ResponseWriter, r *http.Request) {
	if s.deps.PublicSettings == nil {
		writeJSON(w, http.StatusOK, map[string]any{})
		return
	}
	writeJSON(w, http.StatusOK, s.deps.PublicSettings())
}

func (s *Server) handleModelDownload(w http.ResponseWriter, r *http.Request) {
	if s.deps.Models == nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "远程推理模式不在 Go 网关上管理模型文件，请在推理 Worker 所在服务器安装模型"})
		return
	}
	var body struct {
		Direction string `json:"direction"`
	}
	if err := json.NewDecoder(http.MaxBytesReader(w, r.Body, 4096)).Decode(&body); err != nil {
		body.Direction = "all"
	}
	switch body.Direction {
	case "ja-zh":
		st, err := s.deps.Models.Start(core.DirectionJAZH)
		if err != nil {
			writeJSON(w, 500, map[string]string{"error": err.Error()})
			return
		}
		writeJSON(w, http.StatusAccepted, st)
	case "en-zh":
		st, err := s.deps.Models.Start(core.DirectionENZH)
		if err != nil {
			writeJSON(w, 500, map[string]string{"error": err.Error()})
			return
		}
		writeJSON(w, http.StatusAccepted, st)
	case "all", "":
		ja, _ := s.deps.Models.Start(core.DirectionJAZH)
		en, _ := s.deps.Models.Start(core.DirectionENZH)
		writeJSON(w, http.StatusAccepted, map[string]any{"tasks": []model.Status{ja, en}})
	default:
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "direction 仅支持 auto、ja-zh、en-zh"})
	}
}

func (s *Server) handleUnload(w http.ResponseWriter, r *http.Request) {
	if err := s.deps.Engine.Unload(r.Context()); err != nil {
		writeJSON(w, http.StatusBadGateway, map[string]string{"error": err.Error()})
		return
	}
	writeJSON(w, http.StatusOK, map[string]string{"status": "unloaded"})
}

func (s *Server) allowIP(ip string) bool {
	if s.cfg.RatePerSecond <= 0 {
		return true
	}
	now := time.Now()
	s.mu.Lock()
	defer s.mu.Unlock()
	if now.Sub(s.lastGC) > 5*time.Minute {
		for k, b := range s.buckets {
			if now.Sub(b.last) > 10*time.Minute {
				delete(s.buckets, k)
			}
		}
		s.lastGC = now
	}
	b := s.buckets[ip]
	if b == nil {
		b = &bucket{tokens: float64(s.cfg.RateBurst), last: now}
		s.buckets[ip] = b
	}
	b.tokens += now.Sub(b.last).Seconds() * s.cfg.RatePerSecond
	if b.tokens > float64(s.cfg.RateBurst) {
		b.tokens = float64(s.cfg.RateBurst)
	}
	b.last = now
	if b.tokens < 1 {
		return false
	}
	b.tokens--
	return true
}

func clientIP(r *http.Request) string {
	// Only use socket peer IP: never trust spoofable X-Forwarded-For without an explicit trusted proxy layer.
	host, _, err := net.SplitHostPort(r.RemoteAddr)
	if err == nil {
		return host
	}
	return r.RemoteAddr
}

func writeJSON(w http.ResponseWriter, code int, payload any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(payload)
}

func publicErrorMessage(err error) string {
	var he interface{ Error() string }
	_ = he
	msg := err.Error()
	if strings.Contains(msg, "model_not_installed") {
		return fmt.Sprintf("模型文件未安装：%s", msg)
	}
	return msg
}
