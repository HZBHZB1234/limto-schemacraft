"""D-12: solve passExp (battleExp, bonusExp) exactly from the corpus.

Tries integer linear forms over the last-known state before AcquireLimtoChessReward:
  battleExp ~ a*normalWin + b*eliteWin + c*bossWin + d*visited + e
  bonusExp  ~ f*section + g
"""
from __future__ import annotations

import itertools
import json
import os
from collections import Counter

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
    rows = []
    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    for run in runs:
        p = os.path.join(ROOT, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        last = None
        for ev in iter_events(p):
            path = (ev.get("path") or "").replace("/api/", "")
            if ev.get("kind") == "request":
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            r = body.get("result")
            if not isinstance(r, dict):
                continue
            st = r.get("state")
            if isinstance(st, dict):
                last = st
            if path == "AcquireLimtoChessReward" and last:
                pe = r.get("passExp") or {}
                rows.append({
                    "normal": last.get("normalWinCount") or 0,
                    "elite": last.get("eliteWinCount") or 0,
                    "boss": last.get("bossWinCount") or 0,
                    "visited": len(last.get("visitedRoomIds") or []),
                    "rolls": (last.get("stats") or {}).get("rollCount") or 0,
                    "section": last.get("section") or 0,
                    "reached": r.get("reachedSection") or 0,
                    "status": r.get("status"),
                    "battle": pe.get("battleExp"),
                    "bonus": pe.get("bonusExp"),
                    "acquired": pe.get("acquiredExp"),
                })

    print("rows:", len(rows))

    # is acquired == battle + bonus always?
    bad = [r for r in rows if r["acquired"] != (r["battle"] or 0) + (r["bonus"] or 0)]
    print("acquired != battle+bonus:", len(bad), bad[:3])

    # battleExp integer form search
    best = []
    for a, b, c, e in itertools.product(range(0, 6), range(0, 8), range(0, 12), range(0, 4)):
        hit = 0
        for r in rows:
            if a * r["normal"] + b * r["elite"] + c * r["boss"] + e == r["battle"]:
                hit += 1
        if hit / len(rows) > 0.98:
            best.append((hit / len(rows), a, b, c, e))
    print("\nbattleExp forms matching >98%:")
    for s in sorted(best, reverse=True)[:6]:
        print("   %.4f  %d*normal + %d*elite + %d*boss + %d" % s)

    # bonusExp forms
    best = []
    for a in range(0, 4):
        for b in range(0, 30):
            for c in (0, 1):
                hit = 0
                for r in rows:
                    v = a * r["section"] + b
                    if c and r["battle"]:
                        v = int(r["battle"] * 0.4)
                    if v == r["bonus"]:
                        hit += 1
                if hit / len(rows) > 0.5:
                    best.append((hit / len(rows), a, b, c))
    for s in sorted(best, reverse=True)[:6]:
        print("   %.4f  %d*section + %d (ratio-mode=%d)" % s)

    print("\nbonus/battle ratio by section:")
    for sec in range(1, 7):
        rat = Counter()
        for r in rows:
            if r["section"] == sec and r["battle"]:
                rat[round(r["bonus"] / r["battle"], 3)] += 1
        print("   sec=%d %s" % (sec, rat.most_common(6)))

    print("\nbattleExp per win count (normal=0,elite=0) sample:")
    tab = Counter()
    for r in rows:
        tab[(r["normal"], r["elite"], r["boss"], r["battle"])] += 1
    for k, v in sorted(tab.items())[:40]:
        print("   n=%d e=%d b=%d -> battle=%d : %d" % (k[0], k[1], k[2], k[3], v))


if __name__ == "__main__":
    main()
