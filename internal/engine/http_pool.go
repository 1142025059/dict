package engine

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"dict/internal/core"
)

type Provider func(ctx context.Context, startLocal bool) ([]string, string, error)

type Pool struct {
	provider Provider
	mode     string
	client   *http.Client
	rr       atomic.Uint64
	mu       sync.Mutex
	inflight map[string]int
	sem      chan struct{}
	closed   atomic.Bool
}

type HTTPError struct {
	StatusCode int
	Code       string
	Message    string
}

func (e *HTTPError) Error() string {
	if e.Code != "" {
		return fmt.Sprintf("%s (%s)", e.Message, e.Code)
	}
	return e.Message
}

func NewPool(mode string, urls []string, token string, maxInFlight int) *Pool {
	cleaned := make([]string, 0, len(urls))
	for _, u := range urls {
		if t := strings.TrimRight(strings.TrimSpace(u), "/"); t != "" {
			cleaned = append(cleaned, t)
		}
	}
	return NewProviderPool(mode, func(ctx context.Context, start bool) ([]string, string, error) { return cleaned, token, nil }, maxInFlight)
}

func NewProviderPool(mode string, provider Provider, maxInFlight int) *Pool {
	if maxInFlight <= 0 {
		maxInFlight = 64
	}
	return &Pool{
		provider: provider, mode: mode, client: providerClient(), rr: atomic.Uint64{}, inflight: make(map[string]int), sem: make(chan struct{}, maxInFlight),
	}
}

func providerClient() *http.Client {
	return &http.Client{
		Timeout:   90 * time.Second,
		Transport: &http.Transport{MaxIdleConns: 256, MaxIdleConnsPerHost: 32, IdleConnTimeout: 60 * time.Second, TLSHandshakeTimeout: 10 * time.Second},
	}
}

type chunkReq struct {
	Text      string `json:"text"`
	Direction string `json:"direction"`
}

type chunkResp struct {
	Text        string `json:"text"`
	Model       string `json:"model"`
	QueueMS     int64  `json:"queue_ms"`
	InferenceMS int64  `json:"inference_ms"`
	Error       string `json:"error"`
	Code        string `json:"code"`
}

func (p *Pool) TranslateChunk(ctx context.Context, text string, direction core.Direction) (core.ChunkResult, error) {
	if p.closed.Load() {
		return core.ChunkResult{}, errors.New("推理客户端已关闭")
	}
	select {
	case p.sem <- struct{}{}:
		defer func() { <-p.sem }()
	case <-ctx.Done():
		return core.ChunkResult{}, ctx.Err()
	}
	urls, token, err := p.provider(ctx, true)
	if err != nil {
		return core.ChunkResult{}, err
	}
	if len(urls) == 0 {
		return core.ChunkResult{}, core.ErrEngineUnavailable
	}

	start := (p.rr.Add(1) - 1) % uint64(len(urls))
	var lastErr error
	for attempt := 0; attempt < len(urls); attempt++ {
		u := urls[(int(start)+attempt)%len(urls)]
		res, status, err := p.translateOne(ctx, u, token, text, direction)
		if err == nil {
			return res, nil
		}
		lastErr = err
		var he *HTTPError
		if errors.As(err, &he) && status < 500 && status != http.StatusTooManyRequests {
			return core.ChunkResult{}, err
		}
	}
	return core.ChunkResult{}, lastErr
}

func (p *Pool) translateOne(ctx context.Context, base, token, text string, dir core.Direction) (core.ChunkResult, int, error) {
	body, _ := json.Marshal(chunkReq{Text: text, Direction: string(dir)})
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, base+"/v1/translate", bytes.NewReader(body))
	if err != nil {
		return core.ChunkResult{}, 0, err
	}
	req.Header.Set("Content-Type", "application/json")
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	p.addInflight(base, 1)
	defer p.addInflight(base, -1)
	resp, err := p.client.Do(req)
	if err != nil {
		return core.ChunkResult{}, 0, err
	}
	defer resp.Body.Close()
	b, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return core.ChunkResult{}, resp.StatusCode, err
	}
	var parsed chunkResp
	_ = json.Unmarshal(b, &parsed)
	if resp.StatusCode != http.StatusOK {
		msg := parsed.Error
		if msg == "" {
			msg = strings.TrimSpace(string(b))
		}
		if msg == "" {
			msg = http.StatusText(resp.StatusCode)
		}
		return core.ChunkResult{}, resp.StatusCode, &HTTPError{StatusCode: resp.StatusCode, Code: parsed.Code, Message: msg}
	}
	return core.ChunkResult{Text: parsed.Text, Model: parsed.Model, QueueMS: parsed.QueueMS, InferenceMS: parsed.InferenceMS}, resp.StatusCode, nil
}

func (p *Pool) addInflight(url string, delta int) {
	p.mu.Lock()
	p.inflight[url] += delta
	if p.inflight[url] == 0 {
		delete(p.inflight, url)
	}
	p.mu.Unlock()
}

func (p *Pool) Status(ctx context.Context) core.EngineStatus {
	urls, token, err := p.provider(ctx, false)
	st := core.EngineStatus{Mode: p.mode, Available: false, Detail: ""}
	if err != nil {
		st.Detail = err.Error()
		return st
	}
	if len(urls) == 0 {
		st.Detail = "本地推理进程尚未启动"
		return st
	}
	var wg sync.WaitGroup
	var lock sync.Mutex
	loaded := map[string]bool{}
	rssTotal := 0.0
	for _, u := range urls {
		wg.Add(1)
		go func(url string) {
			defer wg.Done()
			est := core.EndpointStat{URL: url}
			cctx, cancel := context.WithTimeout(ctx, 2*time.Second)
			defer cancel()
			req, _ := http.NewRequestWithContext(cctx, http.MethodGet, url+"/v1/status", nil)
			if token != "" {
				req.Header.Set("Authorization", "Bearer "+token)
			}
			resp, err := p.client.Do(req)
			if err == nil {
				if resp.StatusCode == http.StatusOK {
					var body struct {
						LoadedModels []string `json:"loaded_models"`
						WorkerRSSMB  float64  `json:"worker_rss_mb"`
					}
					if json.NewDecoder(resp.Body).Decode(&body) == nil {
						est.Healthy = true
					}
					lock.Lock()
					for _, m := range body.LoadedModels {
						loaded[m] = true
					}
					rssTotal += body.WorkerRSSMB
					lock.Unlock()
				}
				resp.Body.Close()
			} else {
				est.Error = err.Error()
			}
			lock.Lock()
			est.InFlight = p.inflight[url]
			st.Endpoints = append(st.Endpoints, est)
			lock.Unlock()
		}(u)
	}
	wg.Wait()
	for m := range loaded {
		st.LoadedModels = append(st.LoadedModels, m)
	}
	for _, e := range st.Endpoints {
		if e.Healthy {
			st.Available = true
			break
		}
	}
	st.WorkerRSSMB = rssTotal
	if !st.Available {
		st.Detail = "推理 Worker 未就绪（本地模型首次加载需要几秒）"
	}
	return st
}

func (p *Pool) Unload(ctx context.Context) error {
	urls, token, err := p.provider(ctx, false)
	if err != nil {
		return err
	}
	var firstErr error
	for _, u := range urls {
		req, _ := http.NewRequestWithContext(ctx, http.MethodPost, u+"/v1/unload", nil)
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		resp, err := p.client.Do(req)
		if err != nil {
			if firstErr == nil {
				firstErr = err
			}
			continue
		}
		resp.Body.Close()
	}
	return firstErr
}

func (p *Pool) Close() error { p.closed.Store(true); return nil }
