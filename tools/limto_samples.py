"""Collect full JSON samples per wire shape from the capture corpus.

Usage: limto_samples.py <outfile> [--kind KIND] [--n 3]

For each pending.kind, for the section-boss reward / elite reward / event /
temptation / final boss / report / acquire shapes it prints whole, untruncated
JSON objects so the DTO field set can be read off directly.
"""
from __future__ import annotations

import argparse
import json
import os
from collections import Counter, defaultdict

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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--n", type=int, default=2)
    args = ap.parse_args()

    out = open(args.out, "w", encoding="utf-8")
    seen = defaultdict(set)  # label -> set of json shapes already printed
    counts = Counter()

    def emit(label, obj, keep=None):
        text = json.dumps(obj, ensure_ascii=False, sort_keys=True)
        key = text
        if keep is not None:
            key = json.dumps(sorted(obj.keys()) if isinstance(obj, dict) else type(obj).__name__)
        if key in seen[label] or len(seen[label]) >= args.n:
            return
        seen[label].add(key)
        out.write("\n===== %s\n%s\n" % (label, json.dumps(obj, ensure_ascii=False, indent=1)))

    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    for run in runs:
        p = os.path.join(ROOT, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        for ev in iter_events(p):
            path = (ev.get("path") or "").replace("/api/", "")
            if ev.get("kind") == "request":
                try:
                    prm = json.loads(ev.get("req_raw") or "{}").get("parameters")
                except json.JSONDecodeError:
                    continue
                if prm is None:
                    continue
                if "SectionBossReward" in path or "Choice" in path or "Reward" in path:
                    counts["req " + path] += 1
                    emit("REQ " + path, prm, keep=True)
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            result = body.get("result") or {}
            st = result.get("state") or {}
            pend = st.get("pending") or {}
            kind = pend.get("kind")
            if kind:
                counts["pending " + kind] += 1
                emit("PENDING " + kind, pend, keep=True)
            if path not in ("RollLimtoChessDice", "MoveLimtoChessRoom", "SelectLimtoChessChoice",
                            "EndLimtoChessBattle", "StartLimtoChess", "RerollLimtoChessPack",
                            "SelectLimtoChessSectionBossReward", "RollLimtoChessAutoSelect",
                            "RollLimtoChessReserve"):
                counts["res " + path] += 1
                emit("RESULT " + path, {k: v for k, v in result.items() if k != "state"}, keep=True)
            if result.get("rewardList"):
                emit("ACQUIRE rewardList", result.get("rewardList"))
            if result.get("revealedRooms"):
                emit("REVEALED room", result["revealedRooms"][0], keep=True)

    out.write("\n\n===== COUNTS\n")
    for k, v in sorted(counts.items()):
        out.write("  %-46s %d\n" % (k, v))
    out.close()
    print("wrote", args.out)


if __name__ == "__main__":
    main()
