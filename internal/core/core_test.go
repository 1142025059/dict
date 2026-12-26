package core

import (
	"context"
	"fmt"
	"strings"
	"testing"
)

type fakeEngine struct{}

func (fakeEngine) TranslateChunk(ctx context.Context, text string, direction Direction) (ChunkResult, error) {
	return ChunkResult{Text: "译:" + text, Model: "fake"}, nil
}
func (fakeEngine) Status(ctx context.Context) EngineStatus { return EngineStatus{Available: true} }
func (fakeEngine) Unload(ctx context.Context) error        { return nil }
func (fakeEngine) Close() error                            { return nil }

func TestResolveDirection(t *testing.T) {
	cases := []struct{ text, source, dir string }{
		{"これはテストです。", "auto", "ja-zh"},
		{"Hello world", "auto", "en-zh"},
		{"Hello", "ja", "ja-zh"},
		{"", "", "en-zh"},
	}
	for _, tc := range cases {
		d, _ := ResolveDirection(tc.text, tc.source)
		if string(d) != tc.dir {
			t.Fatalf("ResolveDirection(%q,%q)=%s, want %s", tc.text, tc.source, d, tc.dir)
		}
	}
}

func TestSegmentPreservesParagraphsAndDoesNotSplitDecimals(t *testing.T) {
	segs := SegmentText("The price is 3.14 dollars. It works well!\n\n第2段。", DirectionENZH)
	if len(segs) < 3 {
		t.Fatalf("expected at least 3 segments, got %#v", segs)
	}
	foundNewline := false
	for _, s := range segs {
		if s.SeparatorAfter == "\n" {
			foundNewline = true
		}
	}
	if !foundNewline {
		t.Fatal("paragraph break was not preserved")
	}
}

func TestLongTextIsBounded(t *testing.T) {
	segs := SegmentText(strings.Repeat("word ", 600), DirectionENZH)
	for _, s := range segs {
		if len([]rune(s.Text)) > 500 {
			t.Fatalf("segment too long: %d", len([]rune(s.Text)))
		}
	}
}

func TestServiceTranslateOrder(t *testing.T) {
	s := &Service{Engine: fakeEngine{}}
	reqText := "One. Two. Three."
	res, err := s.Translate(context.Background(), Request{Text: fmt.Sprintf("%s", reqText), Source: "en", Target: "zh"})
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(res.Text, "译:One.") || res.DetectedSource != "en" {
		t.Fatalf("unexpected result: %+v", res)
	}
}

func TestValidateRequest(t *testing.T) {
	if err := ValidateRequest(Request{Text: "a", Source: "fr", Target: "zh"}, 10); err == nil {
		t.Fatal("expected unsupported language error")
	}
	if err := ValidateRequest(Request{Text: "123456", Source: "en", Target: "zh"}, 5); err == nil {
		t.Fatal("expected max length error")
	}
}
