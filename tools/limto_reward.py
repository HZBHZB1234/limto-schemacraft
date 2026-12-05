"""D-10: what determines AcquireLimtoChessReward.rewardList?

Reward is always a single ITEM 20051 whose num varies 2..377. Correlate num with the
last state seen before the acquire (win counts, visited rooms, section, roll count,
packStats) and with passExp.
"""
from __future__ import annotations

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


FIELDS = ["section", "normalWinCount", "eliteWinCount", "bossWinCount", "universalShard",
          "rollCountInSection", "reserveRoll", "rerollChance", "status"]


def main():
    rows = []
    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    for run in runs:
        p = os.path.join(ROOT, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        last_state = None
        last_report = None
        for ev in iter_events(p):
            path = (ev.get("path") or "").replace("/api/", "")
            try:
                if ev.get("kind") == "request":
                    continue
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            r = body.get("result")
            if not isinstance(r, dict):
                continue
            if path == "GetLimtoChessReport":
                last_report = r
            st = r.get("state")
            if isinstance(st, dict):
                last_state = st
            if path != "AcquireLimtoChessReward":
                continue
            rl = r.get("rewardList") or []
            num = rl[0]["num"] if rl else 0
            pe = r.get("passExp") or {}
            rec = {"run": run, "reached": r.get("reachedSection"), "status": r.get("status"),
                   "num": num, "battleExp": pe.get("battleExp"), "bonusExp": pe.get("bonusExp")}
            if last_state:
                for f in FIELDS:
                    rec[f] = last_state.get(f)
                rec["visited"] = len(last_state.get("visitedRoomIds") or [])
                rec["rolls"] = (last_state.get("stats") or {}).get("rollCount")
                rec["wins"] = (last_state.get("normalWinCount") or 0) + \
                              (last_state.get("eliteWinCount") or 0) + \
                              (last_state.get("bossWinCount") or 0)
                rec["penalties"] = len(last_state.get("rollPenalties") or [])
            if last_report:
                ps = last_report.get("packStats") or {}
                rec["joinCount"] = ps.get("joinCount")
                rec["damage"] = sum(d.get("dealtDamage") or 0 for d in last_report.get("damageList") or [])
            rows.append(rec)

    print("rows:", len(rows))
    # candidate linear models on num
    cands = ["wins", "visited", "rolls", "battleExp", "reached", "section", "normalWinCount",
             "eliteWinCount", "bossWinCount", "joinCount", "penalties", "damage"]
    for c in cands:
        pairs = [(r[c], r["num"]) for r in rows if r.get(c) is not None and r["num"] > 0]
        if len(pairs) < 20:
            continue
        # ratio test for simple multiples
        ratios = Counter()
        for a, b in pairs:
            if a:
                ratios[round(b / a, 3)] += 1
        print("\n-- num vs %s  (n=%d)  top num/x ratios: %s" % (c, len(pairs), ratios.most_common(6)))
        print("   samples:", pairs[:10])

    print("\n== num distribution by reachedSection")
    by = defaultdict(list)
    for r in rows:
        by[r["reached"]].append(r["num"])
    for k in sorted(by, key=lambda x: (x is None, x)):
        v = sorted(by[k])
        print("   sec=%s n=%d min=%d p25=%d med=%d p75=%d max=%d" % (
            k, len(v), v[0], v[len(v) // 4], v[len(v) // 2], v[3 * len(v) // 4], v[-1]))

    print("\n== exact matches for num = a*wins + b*visited + c*reached + d (brute force small ints)")
    best = []
    for r in rows[:0]:
        pass
    import itertools
    for a in range(0, 5):
        for b in range(0, 5):
            for c in range(0, 20):
                for d in (-3, -2, -1, 0, 1, 2, 3):
                    hit = 0
                    tot = 0
                    for r in rows:
                        if r["num"] == 0 or r.get("wins") is None:
                            continue
                        tot += 1
                        if a * r["wins"] + b * r.get("visited", 0) + c * (r.get("reached") or 0) + d == r["num"]:
                            hit += 1
                    if tot and hit / tot > 0.5:
                        best.append((hit / tot, a, b, c, d))
    for s in sorted(best, reverse=True)[:8]:
        print("   %.3f  num = %d*wins + %d*visited + %d*reached %+d" % s)

    zero = sum(1 for r in rows if r["num"] == 0)
    print("\nzero-reward acquires: %d / %d" % (zero, len(rows)))
    print("zero num by status:", Counter((r["status"], r["num"] == 0) for r in rows).most_common(10))


if __name__ == "__main__":
    main()
