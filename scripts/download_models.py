#!/usr/bin/env python3
"""Verified model downloader (standard library only). Used by Windows setup and Docker."""
from __future__ import annotations

import argparse
import concurrent.futures
import hashlib
import json
import os
import sys
import threading
import urllib.request
from pathlib import Path

MODELS = {
    "en-zh": {
        "repo": "Zoowr/opus-mt-en-zh-ct2-int8",
        "revision": "ab1bacf09e2b2666025328d0dbf109503df2cf95",
        "files": {
            "config.json": (233, "72901fbd8abd89fb5cf4a388f26fc681f5c4c58a1e1a88b30b879f107270e7ee"),
            "model.bin": (79567635, "327584c20bb83c7e89d595bcfa30b6ef3771c10816f707e892c4bbb1f808a8fb"),
            "shared_vocabulary.json": (1368888, "4821251fdc0a6c9e889837b42427a90cb3240f71aef89681a5a6de525182a634"),
            "source.spm": (806435, "5775ddc9e3ff2fae91554da56468ad35ff56edaba870fea74447bc7234bfdaa8"),
            "target.spm": (804600, "81dc94efa84e4025ef38d25d5d07429fe41e3eb29d44003f1db6fe98487b0052"),
            "vocab.json": (1617791, "f1832ca38f7aa158b9a944ff583e4901e6b37d9d4ad9241f03838e636e9cfb03"),
            "LICENSE": (11358, "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
        },
    },
    "ja-zh": {
        "repo": "guxiangzhuier/opus-mt-ja-zh-ct2-int8",
        "revision": "095091cc2a8642db847f8d20359a68ead0723cf6",
        "files": {
            "config.json": (234, "93022870e65ce5864615f9bc688c8004a745d9cde30d2e991d2dd4513d6ade42"),
            "model.bin": (79568155, "7ab464d2b671fa1f1245e5565bf1fca90bbeefdcfb8b2fc88e80839bd31f746e"),
            "shared_vocabulary.json": (1427317, "7070c03f37d0671cdf4400ca77504ea6ffbc5084aeb2e6d0e89e0001fb5edd51"),
            "source.spm": (1312134, "25103859c8bbbe317e69b07551c55c53dc7943eebf078c56fbf5bc7f96d63289"),
            "target.spm": (1312134, "fe81460cde65383464718c26789ff8c5d818719c3f2c2c3cd36f42532579c56e"),
        },
    },
}


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1024 * 256), b""):
            h.update(block)
    return h.hexdigest()


def file_ok(path: Path, size: int, digest: str) -> bool:
    return path.is_file() and path.stat().st_size == size and sha256_file(path).lower() == digest.lower()


def fetch_one(dest: Path, spec: dict, name: str, size: int, digest: str, endpoints: list[str]) -> str:
    if file_ok(dest, size, digest):
        return f"cached {dest}"
    dest.parent.mkdir(parents=True, exist_ok=True)
    last_err: Exception | None = None
    for endpoint in endpoints:
        url = f"{endpoint.rstrip('/')}/{spec['repo']}/resolve/{spec['revision']}/{name}"
        tmp = dest.with_name(f"{dest.name}.{os.getpid()}.{threading.get_ident()}.part")
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "dict-offline-mt/1.0"})
            h = hashlib.sha256()
            written = 0
            with urllib.request.urlopen(req, timeout=300) as resp, tmp.open("wb") as out:
                while True:
                    block = resp.read(1024 * 256)
                    if not block:
                        break
                    out.write(block)
                    h.update(block)
                    written += len(block)
            if written != size or h.hexdigest().lower() != digest.lower():
                raise RuntimeError(f"校验失败 size={written} sha256={h.hexdigest()}")
            try:
                tmp.replace(dest)
            except OSError:
                if not file_ok(dest, size, digest):
                    raise
            return f"downloaded {dest} ({size / 1048576:.1f} MB)"
        except Exception as exc:
            last_err = exc
            tmp.unlink(missing_ok=True)
    raise RuntimeError(f"下载失败 {name}: {last_err}")


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("--root", default=".", help="project root containing models/")
    p.add_argument("--models-dir", default="", help="explicit models directory")
    p.add_argument("--directions", nargs="+", default=list(MODELS.keys()), choices=list(MODELS.keys()))
    p.add_argument("--endpoints", nargs="+", default=None)
    args = p.parse_args()
    models_dir = Path(args.models_dir) if args.models_dir else Path(args.root) / "models"
    env_eps = [e.strip() for e in os.getenv("DICT_HF_ENDPOINTS", "").split(",") if e.strip()]
    endpoints = args.endpoints or env_eps or ["https://hf-mirror.com", "https://huggingface.co"]
    jobs = []
    for d in args.directions:
        spec = MODELS[d]
        for name, (size, digest) in spec["files"].items():
            jobs.append((models_dir / d / name, spec, name, size, digest))
    with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
        futures = [pool.submit(fetch_one, *job, endpoints) for job in jobs]
        for f in concurrent.futures.as_completed(futures):
            print(f.result(), flush=True)
    for d in args.directions:
        (models_dir / d / ".complete.json").write_text(json.dumps({"revision": MODELS[d]["revision"]}, indent=2), encoding="utf-8")
    print("All requested models are verified.", flush=True)


if __name__ == "__main__":
    main()
