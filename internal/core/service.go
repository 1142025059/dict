package core

import (
	"context"
	"sort"
	"strings"
	"sync"
	"time"
)

type Service struct {
	Engine          Engine
	EnsureModel     func(ctx context.Context, direction Direction) error
	Glossary        map[string]string
	MaxRunes        int
	SegmentParallel int
}

func (s *Service) Translate(ctx context.Context, req Request) (Response, error) {
	start := time.Now()
	if req.Target == "" {
		req.Target = "zh"
	}
	maxRunes := s.MaxRunes
	if maxRunes <= 0 {
		maxRunes = 20000
	}
	if err := ValidateRequest(req, maxRunes); err != nil {
		return Response{}, err
	}
	original := strings.TrimSpace(req.Text)
	if original == "" {
		return Response{}, ErrEmptyText
	}
	direction, detected := ResolveDirection(original, req.Source)
	if s.EnsureModel != nil {
		if err := s.EnsureModel(ctx, direction); err != nil {
			return Response{}, err
		}
	}
	segments := SegmentText(original, direction)
	if len(segments) == 0 {
		return Response{}, ErrEmptyText
	}

	parallel := s.SegmentParallel
	if parallel <= 0 {
		parallel = 4
	}
	if parallel > len(segments) {
		parallel = len(segments)
	}
	results := make([]ChunkResult, len(segments))
	errs := make([]error, len(segments))
	jobs := make(chan int)
	var wg sync.WaitGroup
	for w := 0; w < parallel; w++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for idx := range jobs {
				if segments[idx].Text == "" {
					continue
				}
				res, err := s.Engine.TranslateChunk(ctx, segments[idx].Text, direction)
				results[idx], errs[idx] = res, err
			}
		}()
	}
	for i := range segments {
		select {
		case jobs <- i:
		case <-ctx.Done():
			close(jobs)
			wg.Wait()
			return Response{}, ctx.Err()
		}
	}
	close(jobs)
	wg.Wait()
	for _, err := range errs {
		if err != nil {
			return Response{}, err
		}
	}

	parts := make([]string, len(segments))
	var modelName string
	var queueMS, inferenceMS int64
	for i, r := range results {
		parts[i] = applyGlossary(r.Text, s.Glossary)
		if modelName == "" {
			modelName = r.Model
		}
		queueMS += r.QueueMS
		inferenceMS += r.InferenceMS
	}

	// Punctuation is normally translated in each chunk. If a model drops a sentence-ending period,
	// restore a Chinese full stop between adjacent sentences rather than gluing them together.
	var joined strings.Builder
	for i, part := range parts {
		joined.WriteString(part)
		if i < len(parts)-1 {
			if segments[i].SeparatorAfter == "\n" {
				joined.WriteByte('\n')
			} else if segments[i].Text != "" && !endsPunctuation(part) && segments[i].SentenceEnd {
				joined.WriteRune('。')
			}
		}
	}
	return Response{
		Text:           joined.String(),
		DetectedSource: detected,
		Direction:      string(direction),
		Model:          modelName,
		QueueMS:        queueMS,
		InferenceMS:    inferenceMS,
		TotalMS:        time.Since(start).Milliseconds(),
	}, nil
}

func endsPunctuation(s string) bool {
	runes := []rune(strings.TrimSpace(s))
	for len(runes) > 0 && strings.ContainsRune("”’\"')）】》", runes[len(runes)-1]) {
		runes = runes[:len(runes)-1]
	}
	return len(runes) > 0 && strings.ContainsRune("。！？；.!?;…", runes[len(runes)-1])
}

func applyGlossary(text string, glossary map[string]string) string {
	if len(glossary) == 0 {
		return strings.TrimSpace(text)
	}
	keys := make([]string, 0, len(glossary))
	for k := range glossary {
		if k != "" {
			keys = append(keys, k)
		}
	}
	sort.Slice(keys, func(i, j int) bool { return len([]rune(keys[i])) > len([]rune(keys[j])) })
	for _, k := range keys {
		text = strings.ReplaceAll(text, k, glossary[k])
	}
	return strings.TrimSpace(text)
}
