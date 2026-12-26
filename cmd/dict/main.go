package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"strings"
	"syscall"
	"time"

	"dict/internal/config"
	"dict/internal/core"
	"dict/internal/engine"
	"dict/internal/gateway"
	"dict/internal/model"
	"dict/internal/sidecar"
	"dict/internal/webui"
)

func main() {
	if err := run(os.Args[1:]); err != nil {
		log.Printf("启动失败: %v", err)
		os.Exit(1)
	}
}

func run(args []string) error {
	rootFlag := firstArg(args, "-root")
	configFlag := firstArg(args, "-config")
	root := resolveRoot(rootFlag)
	if configFlag == "" {
		candidate := filepath.Join(root, "config.json")
		if fileExists(candidate) {
			configFlag = candidate
		}
	}
	cfg, err := config.LoadOptional(configFlag)
	if err != nil {
		return err
	}
	if configFlag == "" {
		cfg.ApplyEnv()
	}

	fs := flag.NewFlagSet("dict", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	_ = fs.String("root", rootFlag, "项目根目录")
	cfgPathOut := fs.String("config", configFlag, "JSON 配置文件路径")
	listen := fs.String("listen", cfg.Listen, "HTTP 监听地址，如 127.0.0.1:8787")
	pythonPath := fs.String("python", cfg.PythonPath, "Python 3.12 解释器路径")
	modelsDir := fs.String("models", cfg.ModelsDir, "模型目录")
	dataDir := fs.String("data", cfg.DataDir, "运行数据与日志目录")
	openBrowser := fs.Bool("open-browser", cfg.OpenBrowser, "启动后自动打开浏览器")
	autoDownload := fs.Bool("auto-download", cfg.AutoDownload, "模型缺失时自动下载")
	inferenceURLs := fs.String("inference-urls", strings.Join(cfg.InferenceURLs, ","), "远程推理 Worker 地址，逗号分隔")
	workerToken := fs.String("worker-token", cfg.WorkerToken, "推理 Worker Bearer Token")
	apiKey := fs.String("api-key", cfg.APIKey, "网关 API Key")
	maxConcurrent := fs.Int("max-concurrent", cfg.MaxConcurrent, "最大并发翻译数")
	intraThreads := fs.Int("intra-threads", cfg.IntraThreads, "单次 CPU 推理线程数")
	beamSize := fs.Int("beam-size", cfg.BeamSize, "beam search 宽度 (1-8)")
	lowMemory := fs.Bool("low-memory", cfg.LowMemory, "只保留最近使用的模型驻留内存")
	ratePerSec := fs.Float64("rate-per-second", cfg.RatePerSecond, "按 IP 限流速率（0 表示不限）")
	downloadModels := fs.Bool("download-models", false, "仅下载/校验模型后退出")
	showVersion := fs.Bool("version", false, "显示版本")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if *showVersion {
		fmt.Println("dict 1.0.0 (Go gateway + CTranslate2 worker)")
		return nil
	}
	_ = cfgPathOut

	cfg.Listen = *listen
	cfg.PythonPath = *pythonPath
	cfg.ModelsDir = *modelsDir
	cfg.DataDir = *dataDir
	cfg.OpenBrowser = *openBrowser
	cfg.AutoDownload = *autoDownload
	cfg.InferenceURLs = splitList(*inferenceURLs)
	cfg.WorkerToken = *workerToken
	cfg.APIKey = *apiKey
	cfg.MaxConcurrent = *maxConcurrent
	cfg.IntraThreads = *intraThreads
	cfg.BeamSize = *beamSize
	cfg.LowMemory = *lowMemory
	cfg.RatePerSecond = *ratePerSec
	if err := cfg.NormalizeAndValidate(); err != nil {
		return err
	}
	cfg.ResolvePaths(root)

	if err := os.MkdirAll(filepath.Join(cfg.DataDir, "logs"), 0o755); err != nil {
		return err
	}
	logFile, err := os.OpenFile(filepath.Join(cfg.DataDir, "logs", "server.log"), os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	defer logFile.Close()
	log.SetOutput(io.MultiWriter(os.Stderr, logFile))
	log.SetFlags(log.LstdFlags | log.Lmicroseconds)

	catalogManager := model.NewManager(cfg.ModelsDir, cfg.HFEndpoints)
	if *downloadModels {
		return downloadBoth(catalogManager)
	}

	localMode := len(cfg.InferenceURLs) == 0
	var sidecarMgr *sidecar.Manager
	if localMode {
		sidecarMgr = sidecar.NewManager(sidecar.Options{
			PythonPath: cfg.PythonPath, ModelsDir: cfg.ModelsDir, DataDir: cfg.DataDir,
			IntraThreads: cfg.IntraThreads, BeamSize: cfg.BeamSize, BatchSize: cfg.BatchSize,
			BatchWaitMS: cfg.BatchWaitMS, LowMemory: cfg.LowMemory,
		})
	}

	mode := "remote"
	provider := func(ctx context.Context, start bool) ([]string, string, error) {
		return cfg.InferenceURLs, cfg.WorkerToken, nil
	}
	var localModels *model.Manager
	if localMode {
		mode = "local"
		localModels = catalogManager
		provider = func(ctx context.Context, start bool) ([]string, string, error) {
			if !start {
				ep, token := sidecarMgr.CurrentEndpoint()
				if ep == "" {
					return nil, token, nil
				}
				return []string{ep}, token, nil
			}
			ep, err := sidecarMgr.EnsureStarted(ctx)
			if err != nil {
				return nil, "", err
			}
			_, token := sidecarMgr.CurrentEndpoint()
			return []string{ep}, token, nil
		}
	}

	pool := engine.NewProviderPool(mode, provider, cfg.MaxConcurrent*2)
	coreSvc := &core.Service{Engine: pool, MaxRunes: cfg.MaxTextChars, Glossary: loadGlossary(root)}
	if localModels != nil {
		coreSvc.EnsureModel = func(ctx context.Context, direction core.Direction) error {
			if localModels.IsInstalled(direction) {
				return nil
			}
			if !cfg.AutoDownload {
				return fmt.Errorf("模型 %s 尚未安装，请在界面模型卡片点击“下载 / 安装模型”", direction)
			}
			log.Printf("模型 %s 未安装，开始自动下载…", direction)
			if err := localModels.EnsureInstalled(ctx, direction); err != nil {
				return fmt.Errorf("自动下载模型失败: %w", err)
			}
			log.Printf("模型 %s 下载并校验完成", direction)
			return nil
		}
	}

	gwCfg := gateway.Config{
		MaxBodyBytes: 1 << 20, MaxTextChars: cfg.MaxTextChars, MaxConcurrent: cfg.MaxConcurrent,
		RatePerSecond: cfg.RatePerSecond, RateBurst: int(cfg.RatePerSecond*4) + 8,
		Timeout: time.Duration(cfg.RequestTimeoutSeconds) * time.Second, APIKey: cfg.APIKey,
	}
	shutdownCh := make(chan struct{}, 1)
	deps := gateway.Deps{
		Translator: coreSvc, Engine: pool, Models: localModels,
		PublicSettings: cfg.PublicSettings,
		ExtraStatus: func() map[string]any {
			if sidecarMgr != nil {
				return map[string]any{"worker": sidecarMgr.Status()}
			}
			return map[string]any{"worker": map[string]any{"mode": "remote-pool", "endpoints": len(cfg.InferenceURLs)}}
		},
	}
	if localMode {
		deps.Shutdown = func() {
			select {
			case shutdownCh <- struct{}{}:
			default:
			}
		}
	}
	var srv *http.Server
	srv = &http.Server{
		Addr: cfg.Listen, Handler: gateway.New(gwCfg, deps).Handler(webui.Handler()),
		ReadHeaderTimeout: 10 * time.Second, ReadTimeout: 30 * time.Second,
		WriteTimeout: time.Duration(cfg.RequestTimeoutSeconds+30) * time.Second, IdleTimeout: 60 * time.Second,
	}

	if localMode {
		go func() {
			ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
			defer cancel()
			if _, err := sidecarMgr.EnsureStarted(ctx); err != nil {
				log.Printf("预启动推理服务未完成（首次翻译时会重试）: %v", err)
			}
		}()
	}

	errCh := make(chan error, 1)
	go func() {
		log.Printf("Dict 服务监听 http://%s （模式: %s）", cfg.Listen, mode)
		err := srv.ListenAndServe()
		if err != nil && !errors.Is(err, http.ErrServerClosed) {
			errCh <- err
		}
		close(errCh)
	}()

	openURL := browserURL(cfg.Listen)
	if cfg.OpenBrowser {
		time.Sleep(350 * time.Millisecond)
		openBrowserURL(openURL)
	}
	fmt.Fprintf(os.Stderr, "\nDict 已启动: %s\n关闭此窗口或服务进程即可停止本地服务。\n\n", openURL)

	sigCtx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	var runErr error
	select {
	case runErr = <-errCh:
	case <-sigCtx.Done():
		log.Println("收到退出信号，正在关闭服务…")
	case <-shutdownCh:
		log.Println("用户从网页请求退出本地服务…")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	_ = srv.Shutdown(ctx)
	_ = pool.Close()
	if sidecarMgr != nil {
		_ = sidecarMgr.Close()
	}
	return runErr
}

func downloadBoth(m *model.Manager) error {
	for _, d := range []core.Direction{core.DirectionJAZH, core.DirectionENZH} {
		if err := m.EnsureInstalled(context.Background(), d); err != nil {
			return err
		}
		fmt.Printf("模型就绪: %s (%s)\n", d, m.ModelDir(d))
	}
	return nil
}

func resolveRoot(flagRoot string) string {
	if flagRoot != "" {
		if abs, err := filepath.Abs(flagRoot); err == nil {
			return abs
		}
		return flagRoot
	}
	cwd, _ := os.Getwd()
	if cwd != "" && (fileExists(filepath.Join(cwd, "go.mod")) || dirExists(filepath.Join(cwd, "models"))) {
		return cwd
	}
	if exe, err := os.Executable(); err == nil {
		dir := filepath.Dir(exe)
		if dirExists(filepath.Join(dir, "models")) || fileExists(filepath.Join(dir, "config.json")) {
			return dir
		}
		if parent := filepath.Dir(dir); dirExists(filepath.Join(parent, "models")) && fileExists(filepath.Join(parent, "go.mod")) {
			return parent
		}
		return dir
	}
	return cwd
}

func browserURL(listen string) string {
	host, port, ok := strings.Cut(listen, ":")
	if !ok {
		return "http://" + listen
	}
	if host == "0.0.0.0" || host == "::" || host == "" {
		host = "127.0.0.1"
	}
	return "http://" + host + ":" + port
}

func loadGlossary(root string) map[string]string {
	b, err := os.ReadFile(filepath.Join(root, "glossary.json"))
	if err != nil {
		return nil
	}
	var g map[string]string
	if json.Unmarshal(b, &g) != nil {
		log.Println("glossary.json 格式无效，已忽略")
		return nil
	}
	log.Printf("已加载术语映射 %d 条", len(g))
	return g
}

func firstArg(args []string, key string) string {
	for i, a := range args {
		if a == key && i+1 < len(args) {
			return args[i+1]
		}
		if strings.HasPrefix(a, key+"=") {
			return strings.TrimPrefix(a, key+"=")
		}
	}
	return ""
}
func fileExists(p string) bool { info, err := os.Stat(p); return err == nil && !info.IsDir() }
func dirExists(p string) bool  { info, err := os.Stat(p); return err == nil && info.IsDir() }
func splitList(s string) []string {
	parts := strings.Split(s, ",")
	out := make([]string, 0, len(parts))
	for _, p := range parts {
		if t := strings.TrimSpace(p); t != "" {
			out = append(out, strings.TrimRight(t, "/"))
		}
	}
	return out
}
