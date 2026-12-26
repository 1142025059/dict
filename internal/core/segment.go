package core

import (
	"strings"
	"unicode"
	"unicode/utf8"
)

type Segment struct {
	Text           string
	SeparatorAfter string
	SentenceEnd    bool
}

// Segment splits text into model-friendly sentences while preserving paragraph breaks.
// Very long sentences are cut near whitespace (or a rune boundary for unspaced scripts).
func SegmentText(text string, direction Direction) []Segment {
	text = strings.ReplaceAll(text, "\r\n", "\n")
	text = strings.ReplaceAll(text, "\r", "\n")
	if strings.TrimSpace(text) == "" {
		return nil
	}
	maxRunes := 500
	if direction == DirectionJAZH {
		maxRunes = 220
	}

	paragraphs := strings.Split(text, "\n")
	var out []Segment
	for i, p := range paragraphs {
		pieces := splitSentences(p, direction)
		chunks := packChunks(pieces, maxRunes)
		if len(chunks) == 0 {
			if i < len(paragraphs)-1 {
				out = append(out, Segment{SeparatorAfter: "\n"})
			}
			continue
		}
		for j, chunk := range chunks {
			chunk = strings.TrimSpace(chunk)
			sep := ""
			if j == len(chunks)-1 && i < len(paragraphs)-1 {
				sep = "\n"
			}
			out = append(out, Segment{Text: chunk, SeparatorAfter: sep, SentenceEnd: hasSentenceEnd(chunk)})
		}
	}
	return out
}

func hasSentenceEnd(s string) bool {
	runes := []rune(strings.TrimSpace(s))
	for len(runes) > 0 && strings.ContainsRune("”’\"')）】》", runes[len(runes)-1]) {
		runes = runes[:len(runes)-1]
	}
	return len(runes) > 0 && strings.ContainsRune("。！？!?；;.", runes[len(runes)-1])
}

func splitSentences(s string, direction Direction) []string {
	runes := []rune(s)
	var parts []string
	start := 0
	for i := 0; i < len(runes); i++ {
		r := runes[i]
		boundary := false
		if direction == DirectionJAZH {
			boundary = strings.ContainsRune("。！？!?；;", r)
		} else if r == '!' || r == '?' {
			boundary = true
		} else if r == '.' {
			prevDigit := i > 0 && unicode.IsDigit(runes[i-1])
			nextDigit := i+1 < len(runes) && unicode.IsDigit(runes[i+1])
			nextSpace := i+1 == len(runes) || unicode.IsSpace(runes[i+1])
			boundary = nextSpace && !(prevDigit && nextDigit) && !singleLetterAbbrev(runes, i)
		}
		if boundary {
			// Include closing quotes/brackets immediately following punctuation.
			end := i + 1
			for end < len(runes) && strings.ContainsRune("”’\"')）】》", runes[end]) {
				end++
			}
			if end == len(runes) || unicode.IsSpace(runes[end]) {
				part := strings.TrimSpace(string(runes[start:end]))
				if part != "" {
					parts = append(parts, part)
				}
				start = end
				i = end - 1
			}
		}
	}
	if tail := strings.TrimSpace(string(runes[start:])); tail != "" {
		parts = append(parts, tail)
	}
	if len(parts) == 0 && strings.TrimSpace(s) != "" {
		return []string{strings.TrimSpace(s)}
	}
	return parts
}

func singleLetterAbbrev(runes []rune, dot int) bool {
	if dot == 0 || dot+1 >= len(runes) {
		return false
	}
	prev := runes[dot-1]
	next := runes[dot+1]
	// Common abbreviations like "e.g." / "U.S." are left within the same sentence chunk.
	return unicode.IsSpace(next) && (prev == 'e' || prev == 'i' || prev == 'a' || prev == 'U')
}

func packChunks(parts []string, maxRunes int) []string {
	var chunks []string
	for _, part := range parts {
		part = strings.TrimSpace(part)
		for utf8.RuneCountInString(part) > maxRunes {
			piece, rest := cutLongSentence(part, maxRunes)
			if piece != "" {
				chunks = append(chunks, piece)
			}
			part = strings.TrimSpace(rest)
		}
		if part != "" {
			chunks = append(chunks, part)
		}
	}
	return chunks
}

func cutLongSentence(s string, maxRunes int) (string, string) {
	runes := []rune(s)
	if len(runes) <= maxRunes {
		return s, ""
	}
	cut := maxRunes
	lowerBound := maxRunes / 2
	for i := maxRunes; i >= lowerBound; i-- {
		if unicode.IsSpace(runes[i-1]) {
			cut = i - 1
			break
		}
	}
	return strings.TrimSpace(string(runes[:cut])), strings.TrimSpace(string(runes[cut:]))
}
