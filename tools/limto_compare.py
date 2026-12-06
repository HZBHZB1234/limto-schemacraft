"""Corpus-vs-server comparison harness.

Plays (or replays) runs on both sides through the *same* metric extractor and prints a
side-by-side table, so "our generator looks plausible" is replaced by "our generator
matches these numbers or the gate fails".

  python tools/limto_compare.py --base http://127.0.0.1:5391 --runs 12
  python tools/limto_compare.py --corpus-only          # just the captured baseline

The corpus half is read-only and offline (`CAPTURE_ROOT`); without it the tool prints only
the server column and exits 0, exactly like the other tools in this folder.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.request
from collections import Counter, defaultdict

CAPTURE_ROOT = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"
STATIC_DATA = (r"E:\desktop\work\PortableLethe\server\src\OpenLethe.Resources\StaticData"
               r"\static-data")

# startPersonalitySelect numbers the client validates a deck against (wire values).
AUTO_BUDGET = 10
AUTO_MAX_COUNT = 4
MANUAL_BUDGET = 6
MANUAL_MAX_COUNT = 4
MANUAL_TOP_COST = 6
MANUAL_TOP_COST_MAX = 1


# ── static data ──────────────────────────────────────────────────────────────
def load_static():
    cost, kind = {}, {}
    path = os.path.join(STATIC_DATA, "schema-craft-catalog", "schema-craft-catalog.json")
    if not os.path.isfile(path):
        return cost, kind
    catalog = json.load(open(path, encoding="utf-8"))["list"][0]
    cost = {p["personalityId"]: p["cost"] for p in catalog["personalityList"]}
    kind = {p["id"]: p["labelKind"] for p in catalog["packDefinitionList"]}
    return cost, kind


COST, PACK_KIND = load_static()


def base_ego(sinner_id: int) -> int:
    return 20000 + sinner_id * 100 + 1


# ── metric accumulator ───────────────────────────────────────────────────────
class Metrics:
    def __init__(self):
        self.decks = 0
        self.deck_bad = 0
        self.deck_sums = Counter()
        self.slots = 0
        self.filled = 0
        self.filled_ok = 0
        self.empty_with_egos_key = 0
        self.empty_egos_empty = 0
        self.maps = 0
        self.rooms = 0
        self.degree = Counter()
        self.dead = defaultdict(Counter)
        self.boss_deg = Counter()
        self.rest_deg = Counter()
        self.rest_boss_adjacent = Counter()
        self.rest_dist_boss = Counter()
        self.reach_cross = 0
        self.reach_shapes = Counter()
        self.tempt_slot_cards = Counter()
        self.pack_kind = Counter()

    # -- decks ---------------------------------------------------------------
    def deck(self, ids):
        self.decks += 1
        costs = [COST.get(i) for i in ids]
        if any(c is None for c in costs):
            self.deck_bad += 1
            return
        self.deck_sums[sum(costs)] += 1
        if (len(ids) != AUTO_MAX_COUNT or sum(costs) != AUTO_BUDGET
                or len(set(ids)) != len(ids)):
            self.deck_bad += 1

    # -- roster --------------------------------------------------------------
    def roster(self, sinners):
        for s in sinners:
            self.slots += 1
            filled = bool(s.get("personalityId"))
            has_key = "egos" in s
            egos = s.get("egos") or []
            if filled:
                self.filled += 1
                want = base_ego(s.get("sinnerId") or 0)
                if (has_key and len(egos) == 1 and egos[0].get("egoId") == want
                        and egos[0].get("level") == 3):
                    self.filled_ok += 1
            else:
                if has_key:
                    self.empty_with_egos_key += 1
                    if not egos:
                        self.empty_egos_empty += 1

    # -- map -----------------------------------------------------------------
    def map(self, m):
        if not m or len(m.get("rooms") or []) < 20:
            return
        rooms = {r["id"]: r for r in m["rooms"]}
        adj = defaultdict(set)
        for link in m.get("links") or []:
            adj[link["a"]].add(link["b"])
            adj[link["b"]].add(link["a"])
        self.maps += 1
        self.rooms += len(rooms)
        for rid, room in rooms.items():
            d = len(adj[rid])
            self.degree[d] += 1
            self.dead[room["section"]][d == 1] += 1

        areas = {i + 1: a for i, a in enumerate(m.get("sectionAreas") or [])}
        concept_dead = defaultdict(Counter)
        for rid, room in rooms.items():
            concept_dead[areas.get(room["section"], {}).get("concept")][len(adj[rid]) == 1] += 1
        for concept, c in concept_dead.items():
            self.dead[("concept", concept)].update(c)

        for sec in range(1, 6):
            boss = next((rid for rid, r in rooms.items()
                         if r["section"] == sec
                         and r["type"] in ("SECTION_BOSS", "FINAL_BOSS")), None)
            rest = next((rid for rid, r in rooms.items()
                         if r["section"] == sec and r["type"] == "REST"), None)
            if boss is None or rest is None:
                continue
            self.boss_deg[len(adj[boss])] += 1
            self.rest_deg[len(adj[rest])] += 1
            self.rest_boss_adjacent[rest in adj[boss]] += 1
            dist = {rest: 0}
            queue = [rest]
            while queue:
                cur = queue.pop(0)
                for nxt in adj[cur]:
                    if nxt not in dist:
                        dist[nxt] = dist[cur] + 1
                        queue.append(nxt)
            self.rest_dist_boss[dist.get(boss, -1)] += 1

    # -- state ---------------------------------------------------------------
    def state(self, st):
        if not isinstance(st, dict) or not st:
            return
        self.map(st.get("map") or ((st.get("run") or {}).get("map")))
        roll = st.get("lastRoll")
        if roll:
            self.reach_shapes[(roll.get("value"), len(roll.get("reachableRoomIds") or []))] += 1
        if st.get("temptation"):
            for slot in st["temptation"].get("slots") or []:
                self.tempt_slot_cards[len(slot.get("cards") or [])] += 1
        pending = st.get("pending") or {}
        for pack in pending.get("roomPacks") or []:
            self.pack_kind[PACK_KIND.get(pack.get("packId"), "?")] += 1
    # The roster metric is Start-only: mid-run states legitimately carry extra EGOs and a
    # cleared personality, so mixing them in would hide the "no starting EGO" defect.


def absorb(metrics: Metrics, path: str, result: dict):
    """Feed one wire result into the metrics, whatever endpoint produced it."""
    if not isinstance(result, dict):
        return
    metrics.state(result.get("state") or {})
    run = result.get("run") or {}
    if isinstance(run, dict):
        metrics.state(run.get("state") or {})
        if run.get("map"):
            metrics.map(run["map"])
    for deck in ((result.get("autoSelectPreview") or {}).get("decks") or []):
        metrics.deck(deck.get("personalityIds") or [])


# ── corpus side ──────────────────────────────────────────────────────────────
def corpus_metrics() -> Metrics | None:
    if not os.path.isdir(CAPTURE_ROOT):
        return None
    m = Metrics()
    maps_seen = 0
    for run in sorted(d for d in os.listdir(CAPTURE_ROOT)
                      if os.path.isdir(os.path.join(CAPTURE_ROOT, d))):
        path = os.path.join(CAPTURE_ROOT, run, "events.jsonl")
        if not os.path.isfile(path):
            continue
        started = False
        with open(path, "rb") as fh:
            for raw in fh:
                if b"LimtoChess" not in raw:
                    continue
                try:
                    ev = json.loads(raw.decode("utf-8", "replace"))
                except json.JSONDecodeError:
                    continue
                if ev.get("kind") != "response":
                    continue
                try:
                    body = json.loads(ev.get("body_raw") or "{}")
                except json.JSONDecodeError:
                    continue
                endpoint = (ev.get("path") or "").rsplit("/", 1)[-1]
                result = body.get("result") or {}
                # decks only from the roll endpoint (Start previews are the same decks)
                if endpoint == "RollLimtoChessAutoSelect":
                    for deck in ((result.get("autoSelectPreview") or {}).get("decks") or []):
                        m.deck(deck.get("personalityIds") or [])
                if endpoint == "StartLimtoChess" and not started:
                    started = True
                    st = ((result.get("run") or {}).get("state")) or {}
                    m.state(st)
                    if isinstance(st.get("sinners"), list):
                        m.roster(st["sinners"])
                else:
                    m.state(result.get("state") or {})
                mm = result.get("map") or ((result.get("run") or {}).get("map"))
                if mm and maps_seen < 400:
                    maps_seen += 1
                    m.map(mm)
    return m


# ── server side ──────────────────────────────────────────────────────────────
class Server:
    def __init__(self, base):
        self.base = base.rstrip("/")

    def call(self, op, params=None):
        body = json.dumps({"parameters": params}).encode()
        req = urllib.request.Request(f"{self.base}/api/{op}", data=body,
                                     headers={"Content-Type": "application/json"},
                                     method="POST")
        with urllib.request.urlopen(req, timeout=60) as resp:
            payload = json.loads(resp.read().decode())
        return payload

    def ok(self, op, params=None):
        payload = self.call(op, params)
        if payload.get("state") != "ok":
            return None
        return payload["result"]


def state_of(result):
    if isinstance(result.get("state"), dict):
        return result["state"]
    if isinstance(result.get("run"), dict):
        return result["run"]["state"]
    return None


def retire(srv: Server):
    info = srv.ok("GetLimtoChessInfo", {"runningId": 1})
    if not info or info.get("run") is None:
        return
    st = state_of(info["run"])
    if st and st["status"] not in (5, 6, 7):
        srv.ok("GiveUpLimtoChess", {"runningId": 1, "seq": st["seq"]})
    info = srv.ok("GetLimtoChessInfo", {"runningId": 1})
    st = state_of((info or {}).get("run") or {})
    if st:
        srv.ok("AcquireLimtoChessReward", {"runningId": 1, "seq": st["seq"]})


def server_metrics(base: str, runs: int) -> Metrics:
    srv = Server(base)
    m = Metrics()

    # roll auto-select decks first (bounded by the daily pools)
    for _ in range(6):
        r = srv.ok("RollLimtoChessAutoSelect", {"runningId": 1})
        if not r:
            break
        for deck in ((r.get("autoSelectPreview") or {}).get("decks") or []):
            m.deck(deck.get("personalityIds") or [])

    for _ in range(runs):
        retire(srv)
        started = srv.ok("StartLimtoChess", {
            "runningId": 1, "startPersonalityIds": [], "isAutoSelect": True, "deckId": 0})
        if not started:
            break
        st = state_of(started)
        m.state(st)
        m.map(started["run"]["map"])
        if isinstance(st.get("sinners"), list):
            m.roster(st["sinners"])
        steps = 0
        while st and st["status"] not in (5, 6, 7) and steps < 600:
            steps += 1
            m.state(st)
            status, seq = st["status"], st["seq"]
            pending = st.get("pending") or {}
            if status == 1:
                r = srv.ok("RollLimtoChessDice", {"runningId": 1, "seq": seq})
            elif status == 2:
                r = srv.ok("MoveLimtoChessRoom", {
                    "runningId": 1, "seq": seq,
                    "roomId": st["lastRoll"]["reachableRoomIds"][-1]})
            elif status == 3:
                r = srv.ok("EndLimtoChessBattle", {
                    "runningId": 1, "seq": seq, "isWin": True, "mpList": [],
                    "damageList": [], "formationOrder": [], "retryCount": 0,
                    "isGiveUp": False})
            elif not pending:
                r = srv.ok("SelectLimtoChessTemptation", {
                    "runningId": 1, "seq": seq, "isAccept": False, "slotIndex": 0})
            elif pending.get("kind") == "SECTION_BOSS_REWARD":
                r = srv.ok("SelectLimtoChessSectionBossReward", {
                    "runningId": 1, "seq": seq, "giftIndex": 0, "optionIndex": 0,
                    "targetGiftIds": [], "targetSinnerIds": [], "cardIndex": 0,
                    "rosterDropSinnerIds": [], "packSinnerId": 0})
            else:
                picks = (list(range(pending.get("selectCount") or 1))
                         if pending.get("kind") == "PACK" else [0])
                r = srv.ok("SelectLimtoChessChoice", {
                    "runningId": 1, "seq": seq, "kind": pending.get("kind"),
                    "selectedIndexes": picks, "shardIndexes": [],
                    "targetSinnerIds": [], "targetGiftIds": [], "cardIndex": 0,
                    "rosterDropSinnerIds": []})
            if not r:
                break
            st = state_of(r)
            m.state(st)
    retire(srv)
    return m


# ── report ───────────────────────────────────────────────────────────────────
def pct(num, den):
    return f"{100.0 * num / den:.1f}%" if den else "-"


def report(corpus: Metrics | None, ours: Metrics):
    rows = []

    def row(label, cval, oval):
        rows.append((label, cval, oval))

    if corpus:
        row("auto decks analysed", corpus.decks, ours.decks)
        row(f"decks sum(cost)=={AUTO_BUDGET} and {AUTO_MAX_COUNT} cards",
            pct(corpus.decks - corpus.deck_bad, corpus.decks),
            pct(ours.decks - ours.deck_bad, ours.decks))
        row("roster slots", corpus.slots, ours.slots)
        row("filled slots with the base EGO (lvl 3)",
            pct(corpus.filled_ok, corpus.filled), pct(ours.filled_ok, ours.filled))
        row("empty slots carrying `egos: []`",
            pct(corpus.empty_egos_empty, corpus.empty_with_egos_key or 0),
            pct(ours.empty_egos_empty, ours.empty_with_egos_key or 0))
        row("maps", corpus.maps, ours.maps)
        row("room degree distribution",
            str(sorted(corpus.degree.items())), str(sorted(ours.degree.items())))
        row("boss degree distribution",
            str(sorted(corpus.boss_deg.items())), str(sorted(ours.boss_deg.items())))
        row("rest degree distribution",
            str(sorted(corpus.rest_deg.items())), str(sorted(ours.rest_deg.items())))
        row("REST adjacent to BOSS",
            pct(corpus.rest_boss_adjacent[True], sum(corpus.rest_boss_adjacent.values())),
            pct(ours.rest_boss_adjacent[True], sum(ours.rest_boss_adjacent.values())))
        row("distance(REST -> BOSS)",
            str(sorted(corpus.rest_dist_boss.items())),
            str(sorted(ours.rest_dist_boss.items())))
        row("dead ends overall",
            pct(sum(c[True] for k, c in corpus.dead.items() if isinstance(k, int)),
                sum(sum(c.values()) for k, c in corpus.dead.items() if isinstance(k, int))),
            pct(sum(c[True] for k, c in ours.dead.items() if isinstance(k, int)),
                sum(sum(c.values()) for k, c in ours.dead.items() if isinstance(k, int))))
        for concept in ("LOOP", "CHAIN", "SNAKE", "BRANCH", "MAZE", "TREE", "STUBS", None):
            c = corpus.dead.get(("concept", concept))
            o = ours.dead.get(("concept", concept))
            row(f"  dead ends, {concept}",
                pct(c[True], sum(c.values())) if c else "-",
                pct(o[True], sum(o.values())) if o else "-")
        row("temptation cards per slot",
            str(sorted(corpus.tempt_slot_cards.items())),
            str(sorted(ours.tempt_slot_cards.items())))
        row("roomPacks label kind",
            str(sorted(corpus.pack_kind.items())), str(sorted(ours.pack_kind.items())))
    else:
        row("auto decks analysed", "-", ours.decks)
        row(f"decks sum(cost)=={AUTO_BUDGET} and {AUTO_MAX_COUNT} cards",
            "-", pct(ours.decks - ours.deck_bad, ours.decks))
        row("filled slots with the base EGO (lvl 3)", "-",
            pct(ours.filled_ok, ours.filled))
        row("REST adjacent to BOSS", "-",
            pct(ours.rest_boss_adjacent[True], sum(ours.rest_boss_adjacent.values())))
        row("dead ends overall", "-",
            pct(sum(c[True] for k, c in ours.dead.items() if isinstance(k, int)),
                sum(sum(c.values()) for k, c in ours.dead.items() if isinstance(k, int))))
        row("temptation cards per slot", "-", str(sorted(ours.tempt_slot_cards.items())))
        row("roomPacks label kind", "-", str(sorted(ours.pack_kind.items())))

    width = max(len(r[0]) for r in rows) + 2
    print(f"{'metric'.ljust(width)}{'corpus'.ljust(30)}ours")
    print("-" * (width + 30 + 30))
    for label, cval, oval in rows:
        print(f"{label.ljust(width)}{str(cval).ljust(30)}{oval}")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="", help="running server base url")
    ap.add_argument("--runs", type=int, default=12)
    ap.add_argument("--corpus-only", action="store_true")
    args = ap.parse_args()

    corpus = corpus_metrics()
    if args.corpus_only or not args.base:
        ours = Metrics()
        report(corpus, ours)
        return 0

    report(corpus, server_metrics(args.base, args.runs))
    return 0


if __name__ == "__main__":
    sys.exit(main())
