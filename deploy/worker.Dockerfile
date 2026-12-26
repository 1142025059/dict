FROM python:3.12-slim

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    DICT_MODELS_DIR=/models \
    HF_HOME=/tmp/hf-cache

RUN pip install --no-cache-dir --disable-pip-version-check \
      "setuptools==80.9.0" \
      "ctranslate2==4.4.0" \
      "sentencepiece==0.2.3" \
      "psutil==7.2.2"

WORKDIR /app
COPY internal/sidecar/worker.py /app/worker.py
COPY scripts/download_models.py /app/download_models.py
COPY deploy/worker-entrypoint.sh /usr/local/bin/worker-entrypoint
RUN chmod +x /usr/local/bin/worker-entrypoint

EXPOSE 8765
VOLUME ["/models"]
HEALTHCHECK --interval=15s --timeout=4s --start-period=30s --retries=5 \
  CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8765/health', timeout=2)" || exit 1

ENTRYPOINT ["/usr/local/bin/worker-entrypoint"]
