package core

import (
	"strings"
	"unicode"
)

// DetectSource returns "ja" when kana is present and "en" otherwise.
// Kanji-only text is inherently ambiguous; callers should expose an explicit direction override.
func DetectSource(text string) string {
	for _, r := range text {
		if isKana(r) {
			return "ja"
		}
	}
	for _, r := range text {
		if unicode.IsLetter(r) && r < unicode.MaxASCII {
			return "en"
		}
	}
	for _, r := range text {
		if unicode.IsLetter(r) {
			// Non-Latin non-kana scripts are handled by the English token path as a conservative fallback.
			return "en"
		}
	}
	return "en"
}

func ResolveDirection(text, source string) (Direction, string) {
	src := strings.ToLower(strings.TrimSpace(source))
	if src == "" || src == "auto" {
		src = DetectSource(text)
	}
	if src == "ja" {
		return DirectionJAZH, "ja"
	}
	return DirectionENZH, "en"
}

func isKana(r rune) bool {
	return (r >= 0x3040 && r <= 0x30FF) || (r >= 0x31F0 && r <= 0x31FF) || (r >= 0xFF66 && r <= 0xFF9F)
}
