package gateway

import (
	"bytes"
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"

	"dict/internal/core"
)

type stubEngine struct{}

func (stubEngine) TranslateChunk(ctx context.Context, text string, d core.Direction) (core.ChunkResult, error) {
	return core.ChunkResult{Text: "中文:" + text, Model: "test"}, nil
}
func (stubEngine) Status(ctx context.Context) core.EngineStatus {
	return core.EngineStatus{Available: true}
}
func (stubEngine) Unload(ctx context.Context) error { return nil }
func (stubEngine) Close() error                     { return nil }

func TestTranslateEndpointAndAPIKey(t *testing.T) {
	e := stubEngine{}
	s := New(Config{APIKey: "secret", MaxConcurrent: 2}, Deps{Translator: &core.Service{Engine: e}, Engine: e})
	h := s.Handler(nil)

	body, _ := json.Marshal(core.Request{Text: "Hello", Source: "en", Target: "zh"})
	req := httptest.NewRequest(http.MethodPost, "/api/v1/translate", bytes.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	w := httptest.NewRecorder()
	h.ServeHTTP(w, req)
	if w.Code != http.StatusUnauthorized {
		t.Fatalf("expected 401, got %d", w.Code)
	}

	req = httptest.NewRequest(http.MethodPost, "/api/v1/translate", bytes.NewReader(body))
	req.Header.Set("Authorization", "Bearer secret")
	req.Header.Set("Content-Type", "application/json")
	w = httptest.NewRecorder()
	h.ServeHTTP(w, req)
	if w.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d: %s", w.Code, w.Body.String())
	}
	var out core.Response
	if err := json.Unmarshal(w.Body.Bytes(), &out); err != nil || out.Text != "中文:Hello" {
		t.Fatalf("unexpected response: %+v %v", out, err)
	}
}
