package sidecar

import (
	"context"
	"crypto/rand"
	_ "embed"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

//go:embed worker.py
var workerScript []byte

type Options struct {
	PythonPath   string
	ModelsDir    string
	DataDir      string
	IntraThreads int
	BeamSize     int
	BatchSize    int
	BatchWaitMS  int
	LowMemory    bool
}

type Manager struct {
	mu       sync.Mutex
	opts     Options
	starting bool
	closed   bool
	readyCh  chan struct{}
	cmd      *exec.Cmd
	done     chan struct{}
	logFile  *os.File
	endpoint string
	token    string
	lastErr  string
	client   *http.Client
}

func NewManager(opts Options) *Manager {
	return &Manager{opts: opts, client: &http.Client{Timeout: 2 * time.Second}}
}

func (m *Manager) EnsureStarted(ctx context.Context) (string, error) {
	m.mu.Lock()
	if m.closed {
		m.mu.Unlock()
		return "", errors.New("本地推理管理器已关闭")
	}
	if m.cmd != nil && m.cmd.ProcessState == nil {
		ep, token := m.endpoint, m.token
		m.mu.Unlock()
		if m.healthy(ep, token) {
			return ep, nil
		}
		m.mu.Lock()
		m.killLocked()
	}
	if m.starting {
		ch := m.readyCh
		m.mu.Unlock()
		select {
		case <-ctx.Done():
			return "", ctx.Err()
		case <-ch:
			m.mu.Lock()
			ep, lastErr := m.endpoint, m.lastErr
			m.mu.Unlock()
			if ep != "" && m.healthy(ep, m.token) {
				return ep, nil
			}
			if lastErr != "" {
				return "", errors.New(lastErr)
			}
			return "", errors.New("本地推理进程启动失败")
		}
	}
	m.starting = true
	ch := make(chan struct{})
	m.readyCh = ch
	m.mu.Unlock()

	err := m.launch(ctx)
	m.mu.Lock()
	m.starting = false
	if err != nil {
		m.lastErr = err.Error()
		m.endpoint = ""
	} else {
		m.lastErr = ""
	}
	close(ch)
	ep := m.endpoint
	m.mu.Unlock()
	if err != nil {
		return "", err
	}
	return ep, nil
}

func (m *Manager) launch(ctx context.Context) error {
	python, err := FindPython(ctx, m.opts.PythonPath, m.opts.ModelsDir)
	if err != nil {
		return err
	}
	// Python executable lives in <root>/.runtime/python/python.exe; derive root for model dir fallback.
	modelsRoot := m.opts.ModelsDir
	dataDir := m.opts.DataDir
	runtimeDir := filepath.Join(dataDir, "runtime")
	logsDir := filepath.Join(dataDir, "logs")
	for _, d := range []string{runtimeDir, logsDir, modelsRoot} {
		if err := os.MkdirAll(d, 0o755); err != nil {
			return err
		}
	}
	scriptPath := filepath.Join(runtimeDir, "dict_worker.py")
	if err := os.WriteFile(scriptPath, workerScript, 0o600); err != nil {
		return err
	}

	port, err := freePort()
	if err != nil {
		return err
	}
	tokenBytes := make([]byte, 24)
	if _, err := rand.Read(tokenBytes); err != nil {
		return err
	}
	token := hex.EncodeToString(tokenBytes)
	endpoint := fmt.Sprintf("http://127.0.0.1:%d", port)

	logPath := filepath.Join(logsDir, "worker.log")
	lf, err := os.OpenFile(logPath, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}

	args := []string{
		scriptPath, "--host", "127.0.0.1", "--port", fmt.Sprint(port), "--token", token,
		"--models-root", modelsRoot, "--intra-threads", fmt.Sprint(m.opts.IntraThreads),
		"--beam-size", fmt.Sprint(m.opts.BeamSize), "--batch-size", fmt.Sprint(m.opts.BatchSize),
		"--batch-wait-ms", fmt.Sprint(m.opts.BatchWaitMS),
	}
	if m.opts.LowMemory {
		args = append(args, "--low-memory")
	}
	cmd := exec.Command(python, args...)
	cmd.Dir = dataDir
	cmd.Stdout = lf
	cmd.Stderr = lf
	cmd.Env = cleanPythonEnv()
	hideWindow(cmd)

	if err := cmd.Start(); err != nil {
		lf.Close()
		return fmt.Errorf("启动 Python 推理进程失败 (%s): %w", python, err)
	}
	done := make(chan struct{})
	m.mu.Lock()
	m.cmd, m.done, m.logFile, m.endpoint, m.token = cmd, done, lf, endpoint, token
	closed := m.closed
	m.mu.Unlock()
	if closed {
		m.killAndClear()
		return errors.New("本地推理管理器已关闭")
	}
	go func() {
		err := cmd.Wait()
		if err != nil {
			log.Printf("本地推理进程退出: %v（日志: %s）", err, logPath)
		}
		close(done)
		lf.Close()
	}()

	deadline := time.Now().Add(20 * time.Second)
	for time.Now().Before(deadline) {
		select {
		case <-ctx.Done():
			m.killAndClear()
			return ctx.Err()
		case <-done:
			m.killAndClear()
			return fmt.Errorf("Python 推理进程提前退出，请查看 %s", logPath)
		default:
		}
		if m.healthy(endpoint, token) {
			return nil
		}
		time.Sleep(150 * time.Millisecond)
	}
	m.killAndClear()
	return fmt.Errorf("Python 推理进程 20 秒内未就绪，请查看 %s", logPath)
}

func (m *Manager) healthy(endpoint, token string) bool {
	if endpoint == "" {
		return false
	}
	req, _ := http.NewRequest(http.MethodGet, endpoint+"/health", nil)
	resp, err := m.client.Do(req)
	if err != nil {
		return false
	}
	defer resp.Body.Close()
	_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 1024))
	return resp.StatusCode == http.StatusOK
}

func (m *Manager) CurrentEndpoint() (string, string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.endpoint, m.token
}

func (m *Manager) Status() map[string]any {
	m.mu.Lock()
	defer m.mu.Unlock()
	state := "stopped"
	pid := 0
	if m.starting {
		state = "starting"
	}
	if m.cmd != nil && m.cmd.ProcessState == nil {
		state = "running"
		pid = m.cmd.Process.Pid
	}
	return map[string]any{"mode": "local-sidecar", "state": state, "pid": pid, "last_error": m.lastErr, "endpoint": m.endpoint}
}

func (m *Manager) Close() error {
	m.mu.Lock()
	m.closed = true
	cmd, done := m.cmd, m.done
	ep, token := m.endpoint, m.token
	m.mu.Unlock()
	if cmd == nil || cmd.ProcessState != nil {
		return nil
	}
	if ep != "" {
		req, _ := http.NewRequest(http.MethodPost, ep+"/v1/shutdown", nil)
		req.Header.Set("Authorization", "Bearer "+token)
		if resp, err := m.client.Do(req); err == nil {
			resp.Body.Close()
		}
	}
	if done != nil {
		select {
		case <-done:
		case <-time.After(4 * time.Second):
			m.killAndClear()
		}
	}
	return nil
}

func (m *Manager) killAndClear() {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.killLocked()
}

func (m *Manager) killLocked() {
	if m.cmd != nil && m.cmd.Process != nil && m.cmd.ProcessState == nil {
		_ = m.cmd.Process.Kill()
	}
	m.cmd = nil
	m.endpoint = ""
	m.done = nil
}

func freePort() (int, error) {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		return 0, err
	}
	defer l.Close()
	return l.Addr().(*net.TCPAddr).Port, nil
}

func cleanPythonEnv() []string {
	out := make([]string, 0)
	for _, kv := range os.Environ() {
		k := strings.SplitN(kv, "=", 2)[0]
		if strings.EqualFold(k, "PYTHONPATH") || strings.EqualFold(k, "__COMPAT_LAYER") {
			continue
		}
		out = append(out, kv)
	}
	return append(out, "PYTHONNOUSERSITE=1", "PYTHONUTF8=1", "PYTHONUNBUFFERED=1")
}

func FindPython(ctx context.Context, configured, modelsDir string) (string, error) {
	var candidates []string
	if configured != "" {
		candidates = append(candidates, configured)
	}
	// Standard layout: <root>/.runtime/python/python.exe next to models/.
	root := filepath.Dir(modelsDir)
	candidates = append(candidates,
		filepath.Join(root, ".runtime", "python", "python.exe"),
		filepath.Join(root, "runtime", "python", "python.exe"),
		filepath.Join(root, ".venv", "Scripts", "python.exe"),
		filepath.Join(root, ".venv", "bin", "python"),
	)
	for _, name := range []string{"python3.12", "python3", "python"} {
		if p, err := exec.LookPath(name); err == nil {
			candidates = append(candidates, p)
		}
	}
	seen := map[string]bool{}
	var errs []string
	for _, c := range candidates {
		if c == "" || seen[strings.ToLower(c)] {
			continue
		}
		seen[strings.ToLower(c)] = true
		path := c
		if !strings.Contains(c, string(os.PathSeparator)) {
			p, err := exec.LookPath(c)
			if err != nil {
				continue
			}
			path = p
		}
		if info, err := os.Stat(path); err != nil || info.IsDir() {
			continue
		}
		probeCtx, cancel := context.WithTimeout(ctx, 15*time.Second)
		cmd := exec.CommandContext(probeCtx, path, "-c", "import sys,ctranslate2,sentencepiece; v=sys.version_info; assert (3,10)<=v[:2]<(3,13), v; print(ctranslate2.__version__)")
		cmd.Env = cleanPythonEnv()
		hideWindow(cmd)
		out, err := cmd.CombinedOutput()
		cancel()
		if err == nil {
			return path, nil
		}
		msg := strings.TrimSpace(string(out))
		if len(msg) > 180 {
			msg = msg[:180]
		}
		errs = append(errs, fmt.Sprintf("%s (%s)", path, msg))
	}
	return "", fmt.Errorf("未找到可正常导入 CTranslate2 的 Python 3.12 环境，请先运行 scripts/setup-windows.ps1。候选: %s", strings.Join(errs, "; "))
}
