#!/usr/bin/env python3
"""End-to-end HTTP smoke test against a running Dict Go gateway (stdlib only)."""
from __future__ import annotations

import argparse
import concurrent.futures
import json
import re
import time
import urllib.error
import urllib.request

CJK_RE = re.compile(r"[\u4e00-\u9fff]")


def req(base: str, path: str, payload: dict | None = None, timeout: float = 120) -> tuple[bytes, float]:
    data = json.dumps(payload, ensure_ascii=False).encode("utf-8") if payload is not None else None
    headers = {"Content-Type": "application/json"} if data is not None else {}
    started = time.perf_counter()
    r = urllib.request.Request(base.rstrip("/") + path, data=data, headers=headers)
    with urllib.request.urlopen(r, timeout=timeout) as resp:
        body = resp.read()
    return body, (time.perf_counter() - started) * 1000


def post_translate(base: str, text: str, source: str = "auto") -> dict:
    body, _ = req(base, "/api/v1/translate", {"text": text, "source": source, "target": "zh"})
    obj = json.loads(body.decode("utf-8"))
    if not obj.get("text") or not CJK_RE.search(obj["text"]):
        raise AssertionError(f"Translation has no Chinese characters: {obj}")
    return obj


def main() -> None:
    p = argparse.ArgumentParser()
    p.add_argument("--base-url", default="http://127.0.0.1:18787")
    p.add_argument("--skip-load", action="store_true")
    p.add_argument("--shutdown", action="store_true", help="request local graceful shutdown after tests")
    args = p.parse_args()
    base = args.base_url

    html, _ = req(base, "/")
    assert "Dict".encode() in html, "index page missing Dict"
    js, _ = req(base, "/app.js")
    assert len(js) > 1000
    status, _ = req(base, "/api/v1/status")
    assert json.loads(status)  # worker process should be running

    deadline = time.time() + 45
    while time.time() < deadline:
        obj = json.loads(req(base, "/api/v1/status")[0])
        if obj["engine"].get("available"):
            break
        time.sleep(0.5)
    else:
        raise RuntimeError(f"Engine never became available: {obj}")

    samples = [
        ("en", "Good afternoon, I am replying to your letter."),
        ("en", "This lightweight tool translates Japanese and English into Chinese offline."),
        ("ja", "このツールは日本語と英語を中国語に翻訳します。"),
        ("ja", "高校生の時、毎週土曜日の午後は友達のリナと一緒に図書館で勉強していました。"),
    ]
    report = {"initial_worker_rss_mb": obj["engine"].get("worker_rss_mb"), "samples": [], "concurrency": {}}
    for expected_dir, text in samples:
        out = post_translate(base, text, "auto")
        assert out["direction"] == expected_dir + "-zh" and out["detected_source"] == expected_dir, out
        # Warm result (second run after model residency)
        out_warm = post_translate(base, text, expected_dir)
        row = {"input": text, "output": out["text"], "direction": out["direction"], "model": out["model"], "cold_or_first_total_ms": out["total_ms"], "warm_total_ms": out_warm["total_ms"], "warm_inference_ms": out_warm["inference_ms"]}
        report["samples"].append(row)
        print(json.dumps(row, ensure_ascii=False), flush=True)

    multi_text = (
        "Good morning, everyone.\n\n"
        "The meeting starts at ten o'clock. Please bring your notes. "
        "We will review the first project and discuss the budget. "
        "After lunch, I will send a summary to all team members. "
        "Thank you for your hard work."
    )
    multi = post_translate(base, multi_text, "en")
    assert multi["text"].count("。") >= 4 or "。" in multi["text"], multi
    report["multi_paragraph"] = {"input": multi_text, "output": multi["text"], "total_ms": multi["total_ms"]}

    if not args.skip_load:
        def one(i: int) -> float:
            s = time.perf_counter()
            post_translate(base, f"The team completed task number {i} this morning.", "en")
            return (time.perf_counter() - s) * 1000
        for batch in (1, 4):
            started = time.perf_counter()
            with concurrent.futures.ThreadPoolExecutor(max_workers=batch) as ex:
                times = list(ex.map(one, range(batch * 4)))
            wall = (time.perf_counter() - started) * 1000
            report["concurrency"][str(batch)] = {"requests": len(times), "avg_client_ms": round(sum(times) / len(times), 1), "max_client_ms": round(max(times), 1), "wall_ms": round(wall, 1)}
    final_status = json.loads(req(base, "/api/v1/status")[0])
    report["multi_has_blank_line"] = "\n\n" in multi["text"]
    assert report["multi_has_blank_line"], multi["text"]
    report["worker_rss_mb"] = final_status["engine"].get("worker_rss_mb")
    report["loaded_models"] = final_status["engine"].get("loaded_models")
    print("SUMMARY " + json.dumps(report, ensure_ascii=False), flush=True)
    if args.shutdown:
        req(base, "/api/v1/local/shutdown", {})


if __name__ == "__main__":
    main()
