package gateway

import (
	"context"
	"time"
)

var contextDeadlineExceeded = func() error { return context.DeadlineExceeded }

func contextWithTimeout(parent context.Context, d time.Duration) (context.Context, context.CancelFunc) {
	return context.WithTimeout(parent, d)
}
