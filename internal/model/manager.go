package model

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"dict/internal/core"
)

type FileSpec struct {
	Size   int64  `json:"size"`
	SHA256 string `json:"sha256"`
}

type Spec struct {
	Direction   core.Direction
	DisplayName string
	Repo        string
	Revision    string
	License     string
	Note        string
	Files       map[string]FileSpec
}

func Catalog() map[core.Direction]Spec {
	return map[core.Direction]Spec{
		core.DirectionENZH: {
			Direction:   core.DirectionENZH,
			DisplayName: "英 → 中（OPUS-MT int8）",
			Repo:        "Zoowr/opus-mt-en-zh-ct2-int8",
			Revision:    "ab1bacf09e2b2666025328d0dbf109503df2cf95",
			License:     "Apache-2.0",
			Note:        "基于 Helsinki-NLP 官方 opus-mt-en-zh 量化，模型卡记录了基座 revision 与校验值。",
			Files: map[string]FileSpec{
				"config.json":            {233, "72901fbd8abd89fb5cf4a388f26fc681f5c4c58a1e1a88b30b879f107270e7ee"},
				"model.bin":              {79567635, "327584c20bb83c7e89d595bcfa30b6ef3771c10816f707e892c4bbb1f808a8fb"},
				"shared_vocabulary.json": {1368888, "4821251fdc0a6c9e889837b42427a90cb3240f71aef89681a5a6de525182a634"},
				"source.spm":             {806435, "5775ddc9e3ff2fae91554da56468ad35ff56edaba870fea74447bc7234bfdaa8"},
				"target.spm":             {804600, "81dc94efa84e4025ef38d25d5d07429fe41e3eb29d44003f1db6fe98487b0052"},
				"vocab.json":             {1617791, "f1832ca38f7aa158b9a944ff583e4901e6b37d9d4ad9241f03838e636e9cfb03"},
				"LICENSE":                {11358, "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"},
			},
		},
		core.DirectionJAZH: {
			Direction:   core.DirectionJAZH,
			DisplayName: "日 → 中直译（社区 OPUS-MT int8）",
			Repo:        "guxiangzhuier/opus-mt-ja-zh-ct2-int8",
			Revision:    "095091cc2a8642db847f8d20359a68ead0723cf6",
			License:     "MIT（发布方标注；基座来源未完整披露）",
			Note:        "社区微调直译模型，已做真实推理验证但未经大规模市场验证；可在安装前按 README 替换评测。",
			Files: map[string]FileSpec{
				"config.json":            {234, "93022870e65ce5864615f9bc688c8004a745d9cde30d2e991d2dd4513d6ade42"},
				"model.bin":              {79568155, "7ab464d2b671fa1f1245e5565bf1fca90bbeefdcfb8b2fc88e80839bd31f746e"},
				"shared_vocabulary.json": {1427317, "7070c03f37d0671cdf4400ca77504ea6ffbc5084aeb2e6d0e89e0001fb5edd51"},
				"source.spm":             {1312134, "25103859c8bbbe317e69b07551c55c53dc7943eebf078c56fbf5bc7f96d63289"},
				"target.spm":             {1312134, "fe81460cde65383464718c26789ff8c5d818719c3f2c2c3cd36f42532579c56e"},
			},
		},
	}
}

type Status struct {
	Direction       string  `json:"direction"`
	DisplayName     string  `json:"display_name"`
	Repo            string  `json:"repo"`
	Revision        string  `json:"revision"`
	License         string  `json:"license"`
	Note            string  `json:"note"`
	Path            string  `json:"path"`
	TotalBytes      int64   `json:"total_bytes"`
	DownloadedBytes int64   `json:"downloaded_bytes"`
	Progress        float64 `json:"progress"`
	Installed       bool    `json:"installed"`
	Downloading     bool    `json:"downloading"`
	State           string  `json:"state"`
	Error           string  `json:"error,omitempty"`
}

type task struct {
	mu         sync.Mutex
	status     Status
	done       chan struct{}
	downloaded atomic.Int64
}

type Manager struct {
	mu        sync.Mutex
	root      string
	endpoints []string
	client    *http.Client
	catalog   map[core.Direction]Spec
	tasks     map[core.Direction]*task
}

func NewManager(root string, endpoints []string) *Manager {
	if len(endpoints) == 0 {
		endpoints = []string{"https://hf-mirror.com", "https://huggingface.co"}
	}
	tr := &http.Transport{
		TLSHandshakeTimeout:   15 * time.Second,
		ResponseHeaderTimeout: 30 * time.Second,
		MaxIdleConnsPerHost:   8,
	}
	return &Manager{
		root: root, endpoints: endpoints, catalog: Catalog(), tasks: make(map[core.Direction]*task),
		client: &http.Client{Transport: tr, Timeout: 10 * time.Minute},
	}
}

func (m *Manager) ModelDir(direction core.Direction) string {
	return filepath.Join(m.root, string(direction))
}

func (m *Manager) IsInstalled(direction core.Direction) bool {
	spec, ok := m.catalog[direction]
	if !ok {
		return false
	}
	dir := m.ModelDir(direction)
	for name, fs := range spec.Files {
		info, err := os.Stat(filepath.Join(dir, name))
		if err != nil || info.IsDir() || info.Size() != fs.Size {
			return false
		}
	}
	return true
}

func (m *Manager) Status(direction core.Direction) Status {
	spec := m.catalog[direction]
	m.mu.Lock()
	t := m.tasks[direction]
	m.mu.Unlock()
	installed := m.IsInstalled(direction)
	st := Status{
		Direction: string(direction), DisplayName: spec.DisplayName, Repo: spec.Repo, Revision: spec.Revision,
		License: spec.License, Note: spec.Note, Path: m.ModelDir(direction), TotalBytes: totalBytes(spec),
		Installed: installed, State: "ready", Progress: 1,
	}
	if installed {
		st.DownloadedBytes = st.TotalBytes
	}
	if t != nil {
		t.mu.Lock()
		st.Downloading = t.status.Downloading
		st.State = t.status.State
		st.Error = t.status.Error
		st.DownloadedBytes = t.downloaded.Load()
		t.mu.Unlock()
		st.Progress = float64(st.DownloadedBytes) / float64(st.TotalBytes)
		if st.Progress > 1 {
			st.Progress = 1
		}
	}
	return st
}

func (m *Manager) List() []Status {
	return []Status{m.Status(core.DirectionJAZH), m.Status(core.DirectionENZH)}
}

func (m *Manager) Start(direction core.Direction) (Status, error) {
	spec, ok := m.catalog[direction]
	if !ok {
		return Status{}, errors.New("未知的模型方向")
	}
	m.mu.Lock()
	if t, exists := m.tasks[direction]; exists {
		t.mu.Lock()
		active := t.status.Downloading || t.status.State == "done"
		t.mu.Unlock()
		if active {
			m.mu.Unlock()
			return m.Status(direction), nil
		}
	}
	t := &task{done: make(chan struct{})}
	t.status = Status{Direction: string(direction), State: "downloading", Downloading: true}
	m.tasks[direction] = t
	if m.IsInstalled(direction) {
		t.downloaded.Store(totalBytes(spec))
		t.status.Downloading = false
		t.status.State = "done"
		close(t.done)
		m.mu.Unlock()
		return m.Status(direction), nil
	}
	go m.downloadAll(direction, spec, t)
	m.mu.Unlock()
	return m.Status(direction), nil
}

func (m *Manager) EnsureInstalled(ctx context.Context, direction core.Direction) error {
	if m.IsInstalled(direction) {
		return nil
	}
	st, err := m.Start(direction)
	if err != nil {
		return err
	}
	m.mu.Lock()
	t := m.tasks[direction]
	m.mu.Unlock()
	if t == nil {
		return fmt.Errorf("模型 %s 下载任务异常", st.Direction)
	}
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-t.done:
		if m.IsInstalled(direction) {
			return nil
		}
		t.mu.Lock()
		defer t.mu.Unlock()
		if t.status.Error != "" {
			return errors.New(t.status.Error)
		}
		return errors.New("模型下载未完成")
	}
}

func (m *Manager) downloadAll(direction core.Direction, spec Spec, t *task) {
	fail := func(err error) {
		t.mu.Lock()
		t.status.Downloading = false
		t.status.State = "error"
		t.status.Error = err.Error()
		t.mu.Unlock()
		close(t.done)
	}
	if err := os.MkdirAll(m.ModelDir(direction), 0o755); err != nil {
		fail(err)
		return
	}

	names := make([]string, 0, len(spec.Files))
	for name := range spec.Files {
		names = append(names, name)
	}
	jobs := make(chan string)
	results := make(chan error, len(names))
	var wg sync.WaitGroup
	for w := 0; w < 4; w++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for name := range jobs {
				n := name
				needed, err := m.needFile(direction, n, spec.Files[n])
				if err != nil {
					results <- err
					continue
				}
				if !needed {
					t.downloaded.Add(spec.Files[n].Size)
					results <- nil
					continue
				}
				err = m.downloadOne(direction, spec, n, spec.Files[n], &t.downloaded)
				results <- err
			}
		}()
	}
	go func() {
		for _, n := range names {
			jobs <- n
		}
		close(jobs)
		wg.Wait()
		close(results)
	}()
	for err := range results {
		if err != nil {
			fail(err)
			return
		}
	}
	marker, _ := json.MarshalIndent(map[string]any{
		"revision": spec.Revision, "verified_at": time.Now().UTC().Format(time.RFC3339),
	}, "", "  ")
	if err := os.WriteFile(filepath.Join(m.ModelDir(direction), ".complete.json"), marker, 0o644); err != nil {
		fail(err)
		return
	}
	t.downloaded.Store(totalBytes(spec))
	t.mu.Lock()
	t.status.Downloading = false
	t.status.State = "done"
	t.mu.Unlock()
	close(t.done)
}

func (m *Manager) needFile(direction core.Direction, name string, fs FileSpec) (bool, error) {
	p := filepath.Join(m.ModelDir(direction), name)
	info, err := os.Stat(p)
	if errors.Is(err, os.ErrNotExist) {
		return true, nil
	}
	if err != nil {
		return false, err
	}
	if info.Size() != fs.Size {
		return true, nil
	}
	ok, err := verifyHash(p, fs.SHA256)
	return !ok, err
}

func (m *Manager) downloadOne(direction core.Direction, spec Spec, name string, fs FileSpec, downloaded *atomic.Int64) error {
	var lastErr error
	for _, endpoint := range m.endpoints {
		base := strings.TrimRight(endpoint, "/")
		u := fmt.Sprintf("%s/%s/resolve/%s/%s", base, spec.Repo, url.PathEscape(spec.Revision), name)
		lastErr = m.fetchFile(u, direction, name, fs, downloaded)
		if lastErr == nil {
			return nil
		}
	}
	return fmt.Errorf("下载 %s 失败（所有镜像均不可用）: %w", name, lastErr)
}

func (m *Manager) fetchFile(u string, direction core.Direction, name string, fs FileSpec, downloaded *atomic.Int64) (err error) {
	var added int64
	defer func() {
		if err != nil {
			downloaded.Add(-added)
		}
	}()
	ctx, cancel := context.WithTimeout(context.Background(), 12*time.Minute)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, u, nil)
	if err != nil {
		return err
	}
	req.Header.Set("User-Agent", "dict-offline-mt/1.0")
	resp, err := m.client.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return fmt.Errorf("HTTP %s", resp.Status)
	}

	tmp := filepath.Join(m.ModelDir(direction), name+".part")
	f, err := os.OpenFile(tmp, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	hasher := sha256.New()
	writer := io.MultiWriter(f, hasher)
	buf := make([]byte, 256*1024)
	var written int64
	for {
		n, readErr := resp.Body.Read(buf)
		if n > 0 {
			wn, werr := writer.Write(buf[:n])
			if werr != nil || wn != n {
				f.Close()
				os.Remove(tmp)
				if werr != nil {
					return werr
				}
				return io.ErrShortWrite
			}
			written += int64(n)
			added += int64(n)
			downloaded.Add(int64(n))
		}
		if errors.Is(readErr, io.EOF) {
			break
		}
		if readErr != nil {
			f.Close()
			os.Remove(tmp)
			return readErr
		}
	}
	if err := f.Close(); err != nil {
		os.Remove(tmp)
		return err
	}
	actualHash := hex.EncodeToString(hasher.Sum(nil))
	if written != fs.Size || !strings.EqualFold(actualHash, fs.SHA256) {
		os.Remove(tmp)
		return fmt.Errorf("文件 %s 校验失败（大小 %d，SHA-256 %s）", name, written, actualHash)
	}
	dest := filepath.Join(m.ModelDir(direction), name)
	if err := os.Remove(dest); err != nil && !os.IsNotExist(err) {
		return err
	}
	return os.Rename(tmp, dest)
}

func totalBytes(s Spec) int64 {
	var total int64
	for _, f := range s.Files {
		total += f.Size
	}
	return total
}

func verifyHash(path, want string) (bool, error) {
	f, err := os.Open(path)
	if err != nil {
		return false, err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return false, err
	}
	return strings.EqualFold(hex.EncodeToString(h.Sum(nil)), want), nil
}
