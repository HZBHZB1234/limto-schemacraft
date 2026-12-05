"""D-1 forensic probe: dump the full request+response shape of every
RollLimtoChessDice exchange, plus the state fields that could condition the roll.

Read-only over the capture corpus. Prints, for the first N exchanges:
  * request parameters (whole object)
  * every scalar field of the response state that is plausibly roll-relevant
Then a correlation pass: for each candidate conditioning key, the roll histogram
by bucket, with a chi-square-ish surprise score.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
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


def scopes(obj, prefix="", out=None, depth=0):
    """Flatten a JSON object into path -> scalar, for key discovery."""
    if out is None:
        out = {}
    if depth > 3:
        return out
    if isinstance(obj, dict):
        for k, v in obj.items():
            scopes(v, f"{prefix}.{k}" if prefix else k, out, depth + 1)
    elif isinstance(obj, list):
        if len(obj) <= 8 and all(isinstance(x, (int, float, bool, str)) or x is None for x in obj):
            out[prefix] = tuple(obj)
        else:
            for i, v in enumerate(obj[:4]):
                scopes(v, f"{prefix}[{i}]", out, depth + 1)
    else:
        out[prefix] = obj
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=ROOT)
    ap.add_argument("--show", type=int, default=6, help="dump this many full exchanges")
    ap.add_argument("--max-runs", type=int, default=0)
    args = ap.parse_args()

    runs = sorted(d for d in os.listdir(args.root) if os.path.isdir(os.path.join(args.root, d)))
    if args.max_runs:
        runs = runs[: args.max_runs]

    shown = 0
    # key -> bucket -> Counter(value)
    corr: dict[str, dict[str, Counter]] = defaultdict(lambda: defaultdict(Counter))
    values = Counter()
    bigram = Counter()
    trigram = Counter()
    per_run_seq: list[list[int]] = []

    for run in runs:
        p = os.path.join(args.root, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        seq = []
        last_state = {}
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
            state = result.get("state") or {}
            if state:
                last_state = state
            if "RollLimtoChessDice" not in path:
                continue
            lr = state.get("lastRoll") or {}
            v = lr.get("value")
            if not isinstance(v, int):
                continue
            values[v] += 1
            seq.append(v)

            if shown < args.show:
                shown += 1
                print(f"\n===== exchange {shown}  run={run}")
                print("  lastRoll:", json.dumps(lr, ensure_ascii=False, sort_keys=True))
                print("  state flat:")
                flat = scopes(state)
                for k in sorted(flat):
                    if "map" in k or "vision" in k or "offer" in k:
                        continue
                    print(f"    {k} = {flat[k]!r}")

            # condition on every flat scalar of the pre-roll state
            flat = scopes(last_state)
            for k, val in flat.items():
                if "map" in k or "vision" in k:
                    continue
                b = f"{k}={val!r}"
                corr[k][b][v] += 1
        if len(seq) >= 2:
            per_run_seq.append(seq)
            for a, b in zip(seq, seq[1:]):
                bigram[(a, b)] += 1
            for a, b, c in zip(seq, seq[1:], seq[2:]):
                trigram[(a, b, c)] += 1

    tot = sum(values.values())
    print(f"\n\n===== totals: {tot} rolls  {dict(sorted(values.items()))}")
    if tot:
        print("  observed:", {k: round(v / tot, 4) for k, v in sorted(values.items())})
        print("  literal faces [1,1,2,2,2,3,3,3]:", {1: 0.375, 2: 0.375, 3: 0.25})

    print("\n===== consecutive pairs (a,b) -> n  [independence check]")
    for k, c in sorted(bigram.items(), key=lambda kv: -kv[1])[:20]:
        print(f"   {k}: {c}")

    print("\n===== consecutive triples")
    for k, c in sorted(trigram.items(), key=lambda kv: -kv[1])[:12]:
        print(f"   {k}: {c}")

    print("\n===== conditioning keys with >1 bucket, sorted by max-information")
    rows = []
    for k, buckets in corr.items():
        if len(buckets) < 2:
            continue
        # information gain of knowing the bucket
        n = sum(sum(c.values()) for c in buckets.values())
        if n < 200:
            continue
        import math

        base = {v: c / n for v, c in values.items()}
        ig = 0.0
        minbucket = 10**9
        for b, c in buckets.items():
            bn = sum(c.values())
            minbucket = min(minbucket, bn)
            for v, cv in c.items():
                if cv <= 0:
                    continue
                p = cv / bn
                ig += (bn / n) * p * math.log2(p / base.get(v, 1e-9))
        rows.append((ig, k, n, minbucket, len(buckets)))
    rows.sort(reverse=True)
    for ig, k, n, mb, nb in rows[:25]:
        print(f"   IG={ig*1000:7.2f} mbit  n={n:6d} buckets={nb:4d} min={mb:5d}  {k}")
        buckets = corr[k]
        for b, c in sorted(buckets.items(), key=lambda kv: -sum(kv[1].values()))[:8]:
            bn = sum(c.values())
            dist = {v: round(cv / bn, 3) for v, cv in sorted(c.items())}
            print(f"        {b:<52s} n={bn:6d} {dist}")


if __name__ == "__main__":
    main()
