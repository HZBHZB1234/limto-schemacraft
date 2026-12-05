"""D-1 targeted: roll histogram by the state variables that could plausibly
condition it, printed as an explicit table with per-bucket n and a mixture test.

Buckets: section, reachableRoomIds length, visited count, rollsThisSection,
reserveRoll, rerollChance, isAutoSelect, currentRoomType, room section vs
run section, bossStageUnlocked, hardships count, gifts count.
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


KEYS = [
    "section",
    "lastRoll.reachableRoomIds",
    "visitedRoomIds",
    "stats.rollCount",
    "reserveRoll",
    "reserveRollUsedInSection",
    "rollCountInSection",
    "rerollChance",
    "isAutoSelect",
    "bossStageUnlocked",
    "bossDeclined",
    "hardships",
    "gifts",
    "universalShard",
]


def bucket(v):
    if isinstance(v, (list, tuple)):
        return f"len={len(v)}"
    return repr(v)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=ROOT)
    args = ap.parse_args()

    tabs = {k: defaultdict(Counter) for k in KEYS}
    roomtype = defaultdict(Counter)
    total = Counter()

    runs = sorted(d for d in os.listdir(args.root) if os.path.isdir(os.path.join(args.root, d)))
    for run in runs:
        p = os.path.join(args.root, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        state = {}
        for ev in iter_events(p):
            if ev.get("kind") != "response":
                continue
            path = ev.get("path") or ""
            if "LimtoChess" not in path:
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            result = body.get("result") or {}
            st = result.get("state") or {}
            if not st:
                continue
            if "RollLimtoChessDice" not in path:
                state = st
                continue
            lr = st.get("lastRoll") or {}
            v = lr.get("value")
            if not isinstance(v, int):
                state = st
                continue
            total[v] += 1
            # condition on the PREVIOUS state where sensible
            for k in KEYS:
                cur = st
                prev = state or st
                src = prev if k in ("rollCountInSection", "reserveRoll") else st
                for part in k.split("."):
                    src = (src or {}).get(part) if isinstance(src, dict) else None
                tabs[k][bucket(src)][v] += 1
            room = None
            for r in (st.get("map") or {}).get("rooms") or []:
                if r.get("id") == st.get("currentRoomId"):
                    room = r
                    break
            if room:
                roomtype[room.get("type")][v] += 1
            state = st

    n = sum(total.values())
    print(f"total roll events = {n}  {dict(sorted(total.items()))}")
    base = {v: c / n for v, c in total.items()}
    print("base:", {v: round(p, 4) for v, p in sorted(base.items())})

    for k in KEYS:
        buckets = tabs[k]
        print(f"\n== by {k}  ({len(buckets)} buckets)")
        rows = []
        for b, c in buckets.items():
            bn = sum(c.values())
            if bn < 60:
                continue
            rows.append((bn, b, {v: round(c[v] / bn, 3) for v in (1, 2, 3)}))
        for bn, b, dist in sorted(rows, reverse=True)[:14]:
            print(f"   {b:<26s} n={bn:5d}  p1={dist[1]:.3f} p2={dist[2]:.3f} p3={dist[3]:.3f}")
        kept = sum(r[0] for r in rows)
        print(f"   (buckets shown cover {kept}/{n})")

    print("\n== by current room type")
    for t, c in sorted(roomtype.items(), key=lambda kv: -sum(kv[1].values())):
        bn = sum(c.values())
        print(f"   type={t:<14} n={bn:5d}  p1={c[1]/bn:.3f} p2={c[2]/bn:.3f} p3={c[3]/bn:.3f}")


if __name__ == "__main__":
    main()
