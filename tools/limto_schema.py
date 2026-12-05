"""Mine the wire schema of every LimtoChess response from the capture corpus.

Output: for each endpoint, the merged field tree (path -> types seen, presence
count / total). Arrays are summarized by element type with at most 3 sample
elements' field sets.

This is the authority for the DTOs: a field that never appears is not sent, and
a field that appears in every sample is required.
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


class Node:
    __slots__ = ("types", "count", "children", "samples")

    def __init__(self):
        self.types = Counter()
        self.count = 0
        self.children = {}  # key -> Node
        self.samples = []

    def add(self, value):
        self.count += 1
        t = "null" if value is None else type(value).__name__
        if isinstance(value, bool):
            t = "bool"
        elif isinstance(value, int):
            t = "int"
        elif isinstance(value, float):
            t = "float"
        self.types[t] += 1
        if isinstance(value, dict):
            for k, v in value.items():
                self.children.setdefault(k, Node()).add(v)
        elif isinstance(value, list):
            elem = self.children.setdefault("[]", Node())
            for v in value[:5]:
                elem.add(v)
            if len(value) > 5:
                for v in value[5:]:
                    elem.count += 1
                    elem.types["null" if v is None else "int" if isinstance(v, int) else type(v).__name__] += 1
        else:
            if len(self.samples) < 4 and json.dumps(value) not in self.samples:
                self.samples.append(json.dumps(value, ensure_ascii=False))


def render(node: Node, name: str, depth: int, out: list, total: int, ndepth: int = 3):
    tmap = ",".join("%s:%d" % (t, c) for t, c in node.types.most_common())
    extra = ""
    if node.samples and depth <= ndepth:
        extra = " e.g. " + " | ".join(node.samples[:3])
    out.append("%s%s  [%s] n=%d%s" % ("  " * depth, name, tmap, node.count, extra))
    if depth >= ndepth + 2:
        return
    kids = sorted(node.children.items(), key=lambda kv: (kv[0] == "[]", kv[0]))
    for k, child in kids:
        render(child, k, depth + 1, out, total)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=ROOT)
    ap.add_argument("--out")
    ap.add_argument("--depth", type=int, default=4)
    args = ap.parse_args()

    # endpoint -> Node over the whole result object
    res = defaultdict(Node)
    # pending.kind -> Node over the pending object
    pend = defaultdict(Node)
    n = 0

    runs = sorted(d for d in os.listdir(args.root) if os.path.isdir(os.path.join(args.root, d)))
    for run in runs:
        p = os.path.join(args.root, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        for ev in iter_events(p):
            if ev.get("kind") != "response":
                continue
            path = (ev.get("path") or "").replace("/api/", "")
            if not path.startswith("Limto") and "LimtoChess" not in path:
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            result = body.get("result")
            if result is None:
                continue
            n += 1
            res[path].add(result)
            if isinstance(result, dict):
                st = result.get("state")
                if isinstance(st, dict):
                    p2 = st.get("pending")
                    if isinstance(p2, dict) and p2.get("kind"):
                        pend[p2["kind"]].add(p2)

    lines = ["responses parsed: %d" % n, ""]
    for path in sorted(res):
        lines.append("\n########## %s" % path)
        render(res[path], "result", 0, lines, res[path].count, args.depth)
    for kind in sorted(pend):
        lines.append("\n########## pending.kind = %s" % kind)
        render(pend[kind], "pending", 0, lines, pend[kind].count, args.depth)

    text = "\n".join(lines)
    if args.out:
        open(args.out, "w", encoding="utf-8").write(text)
        print("wrote", args.out)
    else:
        print(text)


if __name__ == "__main__":
    main()
