"""Emit data/wire-schema.json: the observed key set of every Limto response object,
keyed by (endpoint, dotted path). Array indices are dropped, so an array's element shape
lands on the array's own path.

Used by tests/WireSchemaConformanceTests: our serialized responses may never contain an
object key the real server never sent at that path.
"""
from __future__ import annotations

import argparse
import json
import os
from collections import defaultdict

ROOT = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"


def iter_events(path):
    with open(path, "rb") as fh:
        for raw in fh:
            if b"LimtoChess" not in raw:
                continue
            try:
                yield json.loads(raw.decode("utf-8", "replace"))
            except json.JSONDecodeError:
                continue


def walk(node, path, out, seen, depth=0):
    if depth > 5:
        return
    if isinstance(node, dict):
        out[path].update(node.keys())
        seen[path] += 1
        for key, value in node.items():
            child = f"{path}.{key}" if path else key
            walk(value, child, out, seen, depth + 1)
    elif isinstance(node, list):
        # Arrays are transparent: their elements live at the array's own path and do not
        # consume depth, otherwise a shape nested two arrays deep falls off the limit.
        for item in node[:8]:
            walk(item, path, out, seen, depth)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="data/wire-schema.json")
    args = ap.parse_args()

    endpoints: dict[str, dict[str, set]] = defaultdict(lambda: defaultdict(set))
    counts: dict[str, dict[str, int]] = defaultdict(lambda: defaultdict(int))
    samples: dict[str, int] = defaultdict(int)

    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    for run in runs:
        p = os.path.join(ROOT, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        for ev in iter_events(p):
            if ev.get("kind") != "response":
                continue
            path = (ev.get("path") or "").replace("/api/", "")
            if not path.startswith(("GetLimtoChess", "RollLimtoChess", "StartLimtoChess",
                                    "MoveLimtoChess", "EndLimtoChess", "SelectLimtoChess",
                                    "UseLimtoChess", "RerollLimtoChess", "GiveUpLimtoChess",
                                    "AcquireLimtoChess")):
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            result = body.get("result")
            if not isinstance(result, dict):
                continue
            samples[path] += 1
            walk(result, "", endpoints[path], counts[path])

    doc = {"source": "capture corpus (LimtoChess responses)", "endpoints": {}}
    for path in sorted(endpoints):
        doc["endpoints"][path] = {
            "samples": samples[path],
            "objects": {
                p: {"keys": sorted(k for k in keys if k), "seen": counts[path][p]}
                for p, keys in sorted(endpoints[path].items())
            },
        }

    os.makedirs(os.path.dirname(args.out) or ".", exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, ensure_ascii=False, indent=1, sort_keys=True)
        fh.write("\n")
    total = sum(len(v["objects"]) for v in doc["endpoints"].values())
    print(f"wrote {args.out}: {len(doc['endpoints'])} endpoints, {total} object shapes")


if __name__ == "__main__":
    main()
