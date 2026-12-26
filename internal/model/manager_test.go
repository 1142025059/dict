package model

import (
	"crypto/sha256"
	"encoding/hex"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"

	"dict/internal/core"
)

func TestManagerDownloadAndVerify(t *testing.T) {
	content := []byte("model content for test")
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write(content)
	}))
	defer server.Close()

	m := NewManager(t.TempDir(), []string{server.URL})
	small := Spec{Direction: core.DirectionENZH, Repo: "fake/repo", Revision: "v1", Files: map[string]FileSpec{
		"model.bin": {Size: int64(len(content)), SHA256: sha256String(content)},
	}}
	m.catalog[core.DirectionENZH] = small

	if err := m.EnsureInstalled(t.Context(), core.DirectionENZH); err != nil {
		t.Fatal(err)
	}
	b, err := os.ReadFile(filepath.Join(m.ModelDir(core.DirectionENZH), "model.bin"))
	if err != nil || string(b) != string(content) {
		t.Fatalf("unexpected model file: %q %v", b, err)
	}
	if _, err := os.Stat(filepath.Join(m.ModelDir(core.DirectionENZH), ".complete.json")); err != nil {
		t.Fatal(err)
	}
}

func sha256String(b []byte) string {
	sum := sha256.Sum256(b)
	return hex.EncodeToString(sum[:])
}
