#!/bin/sh
set -eu
if [ "${DICT_SKIP_AUTO_DOWNLOAD:-0}" != "1" ]; then
  python /app/download_models.py --models-dir "${DICT_MODELS_DIR:-/models}"
fi
exec python /app/worker.py --host "${DICT_WORKER_HOST:-0.0.0.0}" --port "${DICT_WORKER_PORT:-8765}" "$@"
