package core

import (
	"context"
	"errors"
	"fmt"
)

type Direction string

const (
	DirectionENZH Direction = "en-zh"
	DirectionJAZH Direction = "ja-zh"
)

var (
	ErrEmptyText         = errors.New("翻译文本不能为空")
	ErrUnsupportedLang   = errors.New("source 仅支持 auto、en、ja，target 仅支持 zh")
	ErrEngineUnavailable = errors.New("翻译服务暂不可用")
)

type Request struct {
	Text   string `json:"text"`
	Source string `json:"source"`
	Target string `json:"target"`
}

type Response struct {
	Text           string `json:"text"`
	DetectedSource string `json:"detected_source"`
	Direction      string `json:"direction"`
	Model          string `json:"model"`
	QueueMS        int64  `json:"queue_ms"`
	InferenceMS    int64  `json:"inference_ms"`
	TotalMS        int64  `json:"total_ms"`
}

type ChunkResult struct {
	Text        string
	Model       string
	QueueMS     int64
	InferenceMS int64
}

type EngineStatus struct {
	Mode         string         `json:"mode"`
	Available    bool           `json:"available"`
	Endpoints    []EndpointStat `json:"endpoints,omitempty"`
	LoadedModels []string       `json:"loaded_models,omitempty"`
	WorkerRSSMB  float64        `json:"worker_rss_mb"`
	Detail       string         `json:"detail,omitempty"`
}

type EndpointStat struct {
	URL      string `json:"url"`
	Healthy  bool   `json:"healthy"`
	InFlight int    `json:"in_flight"`
	Error    string `json:"error,omitempty"`
}

type Engine interface {
	TranslateChunk(ctx context.Context, text string, direction Direction) (ChunkResult, error)
	Status(ctx context.Context) EngineStatus
	Unload(ctx context.Context) error
	Close() error
}

func ValidateRequest(req Request, maxRunes int) error {
	if req.Target != "" && req.Target != "zh" {
		return fmt.Errorf("%w", ErrUnsupportedLang)
	}
	switch req.Source {
	case "", "auto", "en", "ja":
	default:
		return fmt.Errorf("%w", ErrUnsupportedLang)
	}
	if len([]rune(req.Text)) > maxRunes {
		return fmt.Errorf("文本过长：最多 %d 个字符", maxRunes)
	}
	return nil
}
