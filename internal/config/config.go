package config

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

type Config struct {
	Listen                string   `json:"listen"`
	OpenBrowser           bool     `json:"open_browser"`
	ModelsDir             string   `json:"models_dir"`
	DataDir               string   `json:"data_dir"`
	PythonPath            string   `json:"python_path"`
	HFEndpoints           []string `json:"hf_endpoints"`
	InferenceURLs         []string `json:"inference_urls"`
	WorkerToken           string   `json:"worker_token"`
	APIKey                string   `json:"api_key"`
	AutoDownload          bool     `json:"auto_download"`
	MaxTextChars          int      `json:"max_text_chars"`
	MaxConcurrent         int      `json:"max_concurrent"`
	RatePerSecond         float64  `json:"rate_per_second"`
	RateBurst             int      `json:"rate_burst"`
	RequestTimeoutSeconds int      `json:"request_timeout_seconds"`
	IntraThreads          int      `json:"intra_threads"`
	BeamSize              int      `json:"beam_size"`
	BatchSize             int      `json:"batch_size"`
	BatchWaitMS           int      `json:"batch_wait_ms"`
	LowMemory             bool     `json:"low_memory"`
}

func Default() Config {
	return Config{
		Listen:                "127.0.0.1:8787",
		OpenBrowser:           true,
		ModelsDir:             "models",
		DataDir:               "data",
		HFEndpoints:           []string{"https://hf-mirror.com", "https://huggingface.co"},
		AutoDownload:          true,
		MaxTextChars:          20000,
		MaxConcurrent:         32,
		RequestTimeoutSeconds: 180,
		IntraThreads:          2,
		BeamSize:              4,
		BatchSize:             8,
		BatchWaitMS:           20,
	}
}

func LoadOptional(path string) (Config, error) {
	cfg := Default()
	if strings.TrimSpace(path) == "" {
		return cfg, nil
	}
	b, err := os.ReadFile(path)
	if err == nil {
		if err := json.Unmarshal(b, &cfg); err != nil {
			return cfg, fmt.Errorf("解析配置文件 %s 失败: %w", path, err)
		}
	} else if !errors.Is(err, os.ErrNotExist) {
		return cfg, err
	}
	cfg.ApplyEnv()
	if err := cfg.NormalizeAndValidate(); err != nil {
		return cfg, err
	}
	return cfg, nil
}

func (c *Config) ApplyEnv() {
	strField := func(key string, dst *string) {
		if v := os.Getenv(key); v != "" {
			*dst = v
		}
	}
	intField := func(key string, dst *int) {
		if v := os.Getenv(key); v != "" {
			if n, err := strconv.Atoi(v); err == nil {
				*dst = n
			}
		}
	}
	boolField := func(key string, dst *bool) {
		if v := os.Getenv(key); v != "" {
			if b, err := strconv.ParseBool(v); err == nil {
				*dst = b
			}
		}
	}
	strField("DICT_LISTEN", &c.Listen)
	strField("DICT_MODELS_DIR", &c.ModelsDir)
	strField("DICT_DATA_DIR", &c.DataDir)
	strField("DICT_PYTHON", &c.PythonPath)
	strField("DICT_WORKER_TOKEN", &c.WorkerToken)
	strField("DICT_API_KEY", &c.APIKey)
	intField("DICT_MAX_TEXT_CHARS", &c.MaxTextChars)
	intField("DICT_MAX_CONCURRENT", &c.MaxConcurrent)
	intField("DICT_INTRA_THREADS", &c.IntraThreads)
	intField("DICT_BEAM_SIZE", &c.BeamSize)
	intField("DICT_BATCH_SIZE", &c.BatchSize)
	intField("DICT_BATCH_WAIT_MS", &c.BatchWaitMS)
	boolField("DICT_OPEN_BROWSER", &c.OpenBrowser)
	boolField("DICT_AUTO_DOWNLOAD", &c.AutoDownload)
	boolField("DICT_LOW_MEMORY", &c.LowMemory)
	if v := os.Getenv("DICT_HF_ENDPOINTS"); v != "" {
		c.HFEndpoints = splitCSV(v)
	}
	if v := os.Getenv("DICT_INFERENCE_URLS"); v != "" {
		c.InferenceURLs = splitCSV(v)
	}
	if v := os.Getenv("DICT_REQUEST_TIMEOUT_SECONDS"); v != "" {
		if n, err := strconv.Atoi(v); err == nil {
			c.RequestTimeoutSeconds = n
		}
	}
}

func (c *Config) ResolvePaths(root string) {
	if !filepath.IsAbs(c.ModelsDir) {
		c.ModelsDir = filepath.Join(root, c.ModelsDir)
	}
	if !filepath.IsAbs(c.DataDir) {
		c.DataDir = filepath.Join(root, c.DataDir)
	}
}

func (c *Config) NormalizeAndValidate() error {
	if c.Listen == "" {
		c.Listen = "127.0.0.1:8787"
	}
	if len(c.HFEndpoints) == 0 {
		c.HFEndpoints = []string{"https://hf-mirror.com", "https://huggingface.co"}
	}
	if c.MaxTextChars <= 0 {
		c.MaxTextChars = 20000
	}
	if c.MaxConcurrent <= 0 {
		c.MaxConcurrent = 32
	}
	if c.RequestTimeoutSeconds <= 0 {
		c.RequestTimeoutSeconds = 180
	}
	if c.IntraThreads <= 0 {
		c.IntraThreads = 2
	}
	if c.BeamSize < 1 || c.BeamSize > 8 {
		return errors.New("beam_size 必须在 1 到 8 之间")
	}
	if c.BatchSize < 1 || c.BatchSize > 128 {
		return errors.New("batch_size 必须在 1 到 128 之间")
	}
	if c.BatchWaitMS < 0 || c.BatchWaitMS > 200 {
		return errors.New("batch_wait_ms 必须在 0 到 200 之间")
	}
	return nil
}

func (c Config) PublicSettings() map[string]any {
	mode := "local"
	if len(c.InferenceURLs) > 0 {
		mode = "remote-worker-pool"
	}
	return map[string]any{
		"mode":           mode,
		"auto_download":  c.AutoDownload && len(c.InferenceURLs) == 0,
		"max_text_chars": c.MaxTextChars,
		"auth_required":  c.APIKey != "",
		"low_memory":     c.LowMemory,
		"beam_size":      c.BeamSize,
		"batch_size":     c.BatchSize,
		"engine":         "CTranslate2 int8（NMT，非大模型）",
	}
}

func splitCSV(s string) []string {
	parts := strings.Split(s, ",")
	out := make([]string, 0, len(parts))
	for _, p := range parts {
		if t := strings.TrimSpace(p); t != "" {
			out = append(out, strings.TrimRight(t, "/"))
		}
	}
	return out
}
