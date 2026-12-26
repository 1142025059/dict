#!/usr/bin/env python3
"""CTranslate2 CPU inference service. Only standard HTTP + CTranslate2 + SentencePiece.

Run standalone (Docker / multi-worker deployment):
  python worker.py --host 0.0.0.0 --port 8001 --models-root /models --token $TOKEN
"""
from __future__ import annotations

import argparse
import concurrent.futures
import gc
import hmac
import json
import os
import queue
import re
import signal
import threading
import time
from dataclasses import dataclass, field
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

MAX_BODY_BYTES = 4 * 1024 * 1024


def clean_chinese(text: str) -> str:
    text = text.strip()
    # The en model often emits half-width commas and extra spaces around punctuation.
    text = re.sub(r"(?<=[\u4e00-\u9fff]),\s*", "，", text)
    text = re.sub(r",(?=[\u4e00-\u9fff])", "，", text)
    text = re.sub(r"\s+([，。！？、；：])", r"\1", text)
    text = re.sub(r"([，。！？、；：])\s+", r"\1", text)
    text = re.sub(r"([\u4e00-\u9fff])\s+([\u4e00-\u9fff])", r"\1\2", text)
    return text.strip()


class ModelNotInstalled(RuntimeError):
    pass


class Overloaded(RuntimeError):
    pass


@dataclass
class ModelSpec:
    direction: str
    model_dir: str
    target_token: str | None
    max_source_tokens: int = 384

    @property
    def installed(self) -> bool:
        root = Path(self.model_dir)
        return (root / "model.bin").is_file() and (root / "source.spm").is_file() and (root / "target.spm").is_file()


@dataclass
class Job:
    text: str
    op: str = "translate"
    enqueued_at: float = field(default_factory=time.perf_counter)
    future: concurrent.futures.Future = field(default_factory=concurrent.futures.Future)


class ModelWorker:
    def __init__(self, spec: ModelSpec, beam_size: int = 4, intra_threads: int = 2, batch_size: int = 8, batch_wait_ms: int = 20) -> None:
        self.spec = spec
        self.beam_size = beam_size
        self.intra_threads = intra_threads
        self.batch_size = batch_size
        self.batch_wait = max(0.0, batch_wait_ms / 1000.0)
        self.jobs: queue.Queue[Job] = queue.Queue(maxsize=512)
        self.lock = threading.RLock()
        self.translator: Any = None
        self.src: Any = None
        self.tgt: Any = None
        self.vocab: set[str] | None = None
        self.last_load_ms = 0.0
        self.total_batches = 0
        self._stop = False
        self._thread = threading.Thread(target=self._run, name=f"mt-{spec.direction}", daemon=True)
        self._thread.start()

    def is_loaded(self) -> bool:
        if self.lock.acquire(timeout=0.05):
            try:
                return self.translator is not None
            finally:
                self.lock.release()
        return True  # Worker is currently executing a batch.

    def _ensure_loaded(self) -> None:
        if self.translator is not None:
            return
        if not self.spec.installed:
            raise ModelNotInstalled(f"模型未安装: {self.spec.direction} ({self.spec.model_dir})")
        import ctranslate2
        import sentencepiece as spm

        started = time.perf_counter()
        self.translator = ctranslate2.Translator(
            self.spec.model_dir,
            device="cpu",
            compute_type="int8",
            inter_threads=1,
            intra_threads=self.intra_threads,
        )
        self.src = spm.SentencePieceProcessor(model_file=str(Path(self.spec.model_dir) / "source.spm"))
        self.tgt = spm.SentencePieceProcessor(model_file=str(Path(self.spec.model_dir) / "target.spm"))
        vocab_path = Path(self.spec.model_dir) / "vocab.json"
        self.vocab = set(json.loads(vocab_path.read_text(encoding="utf-8")).keys()) if vocab_path.is_file() else None
        self.last_load_ms = (time.perf_counter() - started) * 1000.0

    def _encode(self, text: str) -> list[str]:
        tokens = ([self.spec.target_token] if self.spec.target_token else []) + self.src.encode(text, out_type=str) + ["</s>"]
        if len(tokens) > self.spec.max_source_tokens:
            tokens = tokens[: self.spec.max_source_tokens - 1] + ["</s>"]
        return tokens

    def _decode(self, pieces: list[str]) -> str:
        clean = [p for p in pieces if p not in ("</s>", "<pad>")]
        if self.vocab is not None:
            clean = [p if (p in self.vocab or p == "<unk>") else "<unk>" for p in clean]
        return clean_chinese(self.tgt.decode_pieces(clean))

    def _translate_batch(self, batch: list[Job]) -> None:
        started = time.perf_counter()
        enqueued_end = started
        with self.lock:
            try:
                self._ensure_loaded()
                tokenized = [self._encode(j.text) for j in batch]
                results = self.translator.translate_batch(tokenized, beam_size=self.beam_size)
                inference_ms = (time.perf_counter() - started) * 1000.0
                per_job_ms = inference_ms / max(1, len(batch))
                self.total_batches += 1
                for job, res in zip(batch, results):
                    text = self._decode(res.hypotheses[0])
                    queue_ms = max(0.0, (enqueued_end - job.enqueued_at) * 1000.0)
                    job.future.set_result({
                        "text": text,
                        "model": f"{self.spec.direction}-ct2-int8",
                        "queue_ms": round(queue_ms),
                        "inference_ms": round(per_job_ms),
                        "batch_size": len(batch),
                    })
            except Exception as batch_err:
                # Isolate a malformed example rather than failing all queued examples on the next pass.
                if len(batch) > 1:
                    for job in batch:
                        try:
                            with self.lock:
                                self._ensure_loaded()
                                r = self.translator.translate_batch([self._encode(job.text)], beam_size=self.beam_size)
                            job.future.set_result({
                                "text": self._decode(r[0].hypotheses[0]),
                                "model": f"{self.spec.direction}-ct2-int8",
                                "queue_ms": max(0.0, (enqueued_end - job.enqueued_at) * 1000.0),
                                "inference_ms": round((time.perf_counter() - enqueued_end) * 1000.0),
                                "batch_size": 1,
                            })
                        except Exception as item_err:
                            job.future.set_exception(item_err)
                else:
                    batch[0].future.set_exception(batch_err)

    def _run(self) -> None:
        while not self._stop:
            try:
                first = self.jobs.get(timeout=0.2)
            except queue.Empty:
                continue
            if first.op == "unload":
                self.unload_now()
                first.future.set_result(True)
                continue
            batch = [first]
            deadline = time.perf_counter() + self.batch_wait
            while len(batch) < self.batch_size:
                remaining = deadline - time.perf_counter()
                if remaining <= 0:
                    break
                try:
                    nxt = self.jobs.get_nowait() if remaining <= 0.0001 else self.jobs.get(timeout=min(remaining, 0.005))
                except queue.Empty:
                    break
                if nxt.op == "translate":
                    batch.append(nxt)
                else:
                    nxt.future.set_result(True)
            self._translate_batch(batch)

    def submit(self, text: str, queue_limit: int) -> concurrent.futures.Future:
        # Separate public queue bound from internal queue capacity so overload returns quickly.
        if self.jobs.qsize() >= queue_limit:
            raise Overloaded(f"{self.spec.direction} 推理队列已满")
        job = Job(text=text)
        try:
            self.jobs.put_nowait(job)
        except queue.Full as exc:
            raise Overloaded(f"{self.spec.direction} 推理队列已满") from exc
        return job.future

    def preload(self) -> float:
        with self.lock:
            self._ensure_loaded()
            return self.last_load_ms

    def unload_now(self) -> None:
        with self.lock:
            self.translator = None
            self.src = None
            self.tgt = None
            self.vocab = None
        gc.collect()

    def unload(self) -> None:
        f = Job(text="", op="unload")
        self.jobs.put(f, timeout=5)
        f.future.result(timeout=30)

    def close(self) -> None:
        self._stop = True
        self._thread.join(timeout=2)
        self.unload_now()


class ModelPool:
    def __init__(self, specs: dict[str, ModelSpec], args: argparse.Namespace) -> None:
        self.args = args
        self.workers = {
            key: ModelWorker(spec, args.beam_size, args.intra_threads, args.batch_size, args.batch_wait_ms)
            for key, spec in specs.items()
        }
        self.lock = threading.Lock()

    def translate(self, text: str, direction: str) -> dict[str, Any]:
        worker = self.workers.get(direction)
        if worker is None:
            raise ValueError("direction 仅支持 en-zh 或 ja-zh")
        future = worker.submit(text, self.args.queue_size)
        result = future.result(timeout=self.args.request_timeout)
        if self.args.low_memory:
            for key, other in self.workers.items():
                if key != direction and other.jobs.qsize() == 0:
                    other.unload()
        return result

    def preload(self, direction: str) -> dict[str, Any]:
        worker = self.workers.get(direction)
        if worker is None:
            raise ValueError("direction 仅支持 en-zh 或 ja-zh")
        return {"load_ms": round(worker.preload(), 1), "model": direction}

    def unload(self) -> None:
        for worker in self.workers.values():
            try:
                worker.unload()
            except Exception:
                pass

    def status(self) -> dict[str, Any]:
        rss_mb = 0.0
        try:
            import psutil
            rss_mb = round(psutil.Process(os.getpid()).memory_info().rss / 1048576, 1)
        except Exception:
            pass
        models = {}
        for key, worker in self.workers.items():
            models[key] = {
                "installed": worker.spec.installed,
                "loaded": worker.is_loaded(),
                "path": worker.spec.model_dir,
                "queue_size": worker.jobs.qsize(),
                "total_batches": worker.total_batches,
            }
        loaded = [key for key, info in models.items() if info["loaded"]]
        return {"models": models, "loaded_models": loaded, "worker_rss_mb": rss_mb, "pid": os.getpid()}

    def close(self) -> None:
        for worker in self.workers.values():
            worker.close()


class Server(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, address: tuple[str, int], pool: ModelPool, token: str, max_in_flight: int) -> None:
        super().__init__(address, Handler)
        self.pool = pool
        self.token = token
        self.slots = threading.BoundedSemaphore(max_in_flight)


class Handler(BaseHTTPRequestHandler):
    server_version = "DictWorker/1.0"

    def log_message(self, fmt: str, *args: Any) -> None:
        print(f"[worker-http] {self.address_string()} {fmt % args}", flush=True)

    def _json(self, code: int, payload: dict[str, Any]) -> None:
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _authorized(self) -> bool:
        token = self.server.token  # type: ignore[attr-defined]
        if not token:
            return True
        header = self.headers.get("Authorization", "")
        return hmac.compare_digest(header, f"Bearer {token}")

    def _read_json(self) -> dict[str, Any] | None:
        try:
            size = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            self._json(400, {"error": "无效的 Content-Length"})
            return None
        if size <= 0 or size > MAX_BODY_BYTES:
            self._json(413, {"error": "请求体为空或超过大小限制"})
            return None
        try:
            data = json.loads(self.rfile.read(size).decode("utf-8"))
            return data if isinstance(data, dict) else None
        except Exception:
            self._json(400, {"error": "JSON 格式无效"})
            return None

    def do_GET(self) -> None:
        if self.path == "/health":
            self._json(200, {"status": "ok", "service": "ctranslate2-worker"})
            return
        if not self._authorized():
            self._json(401, {"error": "未授权"})
            return
        if self.path == "/v1/status":
            self._json(200, self.server.pool.status())  # type: ignore[attr-defined]
            return
        self._json(404, {"error": "路径不存在"})

    def do_POST(self) -> None:
        if not self._authorized():
            self._json(401, {"error": "未授权"})
            return
        if self.path == "/v1/shutdown":
            self._json(200, {"status": "shutting_down"})
            threading.Thread(target=self.server.shutdown, daemon=True).start()  # type: ignore[attr-defined]
            return
        data = self._read_json()
        if data is None:
            return
        if self.path == "/v1/preload":
            direction = str(data.get("direction", "en-zh"))
            try:
                self._json(200, self.server.pool.preload(direction))  # type: ignore[attr-defined]
            except ValueError as exc:
                self._json(400, {"error": str(exc)})
            except Exception as exc:
                self._json(424, {"error": str(exc)})
            return
        if self.path == "/v1/unload":
            self.server.pool.unload()  # type: ignore[attr-defined]
            self._json(200, {"status": "unloaded"})
            return
        if self.path != "/v1/translate":
            self._json(404, {"error": "路径不存在"})
            return

        text = data.get("text")
        direction = data.get("direction")
        if not isinstance(text, str) or not text.strip() or direction not in ("en-zh", "ja-zh"):
            self._json(400, {"error": "text 必须非空，direction 必须是 en-zh 或 ja-zh"})
            return
        if not self.server.slots.acquire(timeout=5):  # type: ignore[attr-defined]
            self._json(503, {"error": "推理服务过载，请稍后重试"})
            return
        try:
            result = self.server.pool.translate(text.strip(), direction)  # type: ignore[attr-defined]
            self._json(200, result)
        except Overloaded as exc:
            self._json(429, {"error": str(exc), "code": "queue_full"})
        except ModelNotInstalled as exc:
            self._json(424, {"error": str(exc), "code": "model_not_installed"})
        except concurrent.futures.TimeoutError:
            self._json(504, {"error": "模型推理超时", "code": "timeout"})
        except Exception as exc:
            self._json(500, {"error": f"推理失败: {type(exc).__name__}: {exc}"})
        finally:
            self.server.slots.release()  # type: ignore[attr-defined]


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Dict CTranslate2 worker")
    p.add_argument("--host", default=os.getenv("DICT_WORKER_HOST", "127.0.0.1"))
    p.add_argument("--port", type=int, default=int(os.getenv("DICT_WORKER_PORT", "8765")))
    p.add_argument("--token", default=os.getenv("DICT_WORKER_TOKEN", ""))
    p.add_argument("--models-root", default=os.getenv("DICT_MODELS_DIR", "models"))
    p.add_argument("--en-zh-dir", default=os.getenv("DICT_MODEL_EN_ZH", ""))
    p.add_argument("--ja-zh-dir", default=os.getenv("DICT_MODEL_JA_ZH", ""))
    p.add_argument("--beam-size", type=int, default=int(os.getenv("DICT_BEAM_SIZE", "4")))
    p.add_argument("--intra-threads", type=int, default=int(os.getenv("DICT_INTRA_THREADS", "2")))
    p.add_argument("--batch-size", type=int, default=int(os.getenv("DICT_BATCH_SIZE", "8")))
    p.add_argument("--batch-wait-ms", type=int, default=int(os.getenv("DICT_BATCH_WAIT_MS", "20")))
    p.add_argument("--queue-size", type=int, default=int(os.getenv("DICT_QUEUE_SIZE", "256")))
    p.add_argument("--max-in-flight", type=int, default=int(os.getenv("DICT_MAX_IN_FLIGHT", "64")))
    p.add_argument("--request-timeout", type=float, default=float(os.getenv("DICT_WORKER_TIMEOUT", "120")))
    p.add_argument("--low-memory", action="store_true", default=os.getenv("DICT_LOW_MEMORY", "0") == "1")
    return p.parse_args()


def main() -> None:
    args = parse_args()
    root = Path(args.models_root).resolve()
    en_dir = args.en_zh_dir or str(root / "en-zh")
    ja_dir = args.ja_zh_dir or str(root / "ja-zh")
    specs = {
        "en-zh": ModelSpec("en-zh", en_dir, ">>cmn_Hans<<"),
        "ja-zh": ModelSpec("ja-zh", ja_dir, None),
    }
    pool = ModelPool(specs, args)
    server = Server((args.host, args.port), pool, args.token, max(8, args.max_in_flight))

    def stop(_signum: int, _frame: Any) -> None:
        threading.Thread(target=server.shutdown, daemon=True).start()

    signal.signal(signal.SIGINT, stop)
    signal.signal(signal.SIGTERM, stop)
    print(json.dumps({"event": "ready", "host": args.host, "port": server.server_address[1]}, ensure_ascii=False), flush=True)
    try:
        server.serve_forever(poll_interval=0.2)
    finally:
        pool.close()
        server.server_close()


if __name__ == "__main__":
    main()
