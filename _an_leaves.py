"""Leaves per concept, with and without the section boss counted."""
import json
import os
from collections import Counter, defaultdict

ROOT = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"


def resp(path):
    for raw in open(path, "rb"):
        if b"LimtoChess" not in raw:
            continue
        try:
            ev = json.loads(raw.decode("utf-8", "replace"))
        except json.JSONDecodeError:
            continue
        if ev.get("kind") == "response":
            try:
                yield json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue


seen = set()
rooms_by_concept = defaultdict(list)
deg_by_concept = defaultdict(Counter)
leaves = defaultdict(Counter)
leaves_nb = defaultdict(Counter)
rest_deg = Counter()
for run in sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d))):
    p = os.path.join(ROOT, run, "events.jsonl")
    if not os.path.isfile(p):
        continue
    for b in resp(p):
        r = b.get("result") or {}
        m = r.get("map") or ((r.get("run") or {}).get("map"))
        if not m or len(m.get("rooms") or []) < 20 or run in seen:
            continue
        seen.add(run)
        rooms = {x["id"]: x for x in m["rooms"]}
        adj = defaultdict(set)
        for link in m.get("links") or []:
            adj[link["a"]].add(link["b"])
            adj[link["b"]].add(link["a"])
        boss = set(m.get("sectionBossRoomIds") or [])
        areas = {i + 1: a for i, a in enumerate(m.get("sectionAreas") or [])}
        for sec in range(1, 6):
            rs = [x for x in rooms.values() if x["section"] == sec]
            concept = (areas.get(sec) or {}).get("concept")
            rooms_by_concept[concept].append(len(rs))
            for x in rs:
                d = len(adj[x["id"]])
                leaves[concept][d == 1] += 1
                if x["id"] not in boss:
                    leaves_nb[concept][d == 1] += 1
                if x["type"] == "REST":
                    rest_deg[d] += 1
                deg_by_concept[concept][d] += 1

print("avg rooms per concept:",
      {str(k): round(sum(v) / len(v), 1) for k, v in rooms_by_concept.items()})
print()
hdr = f"{'concept':10}{'n_sec':>7}{'rooms':>7}{'leaf/room':>11}{'leaves-boss':>13}{'lb/room':>9}{'lb/sec':>7}"
print(hdr)
for c in sorted(rooms_by_concept, key=lambda x: str(x)):
    n = len(rooms_by_concept[c])
    tot = sum(rooms_by_concept[c])
    lf = leaves[c][True]
    lfn = leaves_nb[c][True]
    print(f"{str(c):10}{n:>7}{tot:>7}{100.0 * lf / tot:>10.1f}%{lfn:>13}"
          f"{100.0 * lfn / tot:>8.1f}%{lfn / n:>7.1f}")
print()
print("REST degree:", sorted(rest_deg.items()))
print()
print("degree distribution per concept:")
for c in sorted(deg_by_concept, key=lambda x: str(x)):
    tot = sum(deg_by_concept[c].values())
    print(f"  {str(c):8}", {d: round(100.0 * n / tot, 1) for d, n in sorted(deg_by_concept[c].items())})
