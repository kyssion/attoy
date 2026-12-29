package rdp

import "log/slog"

var discardLogger = slog.New(slog.DiscardHandler)
