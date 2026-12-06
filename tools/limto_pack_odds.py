"""Pack odds: what a card pack promises, statically, and what the corpus deals.

The game states the contract in its own text (`TutoSchemacraft_P11_D2`): every pack shows
the affiliation/keyword it *guarantees* plus the appearance odds of personalities by cost
(`limtochess_packtip_chance_head` "probability", `limtochess_packtip_guarantee_head`
"at least {0} x {1} cards", `limtochess_packselect_odds_cost` "personality COST",
`limtochess_packselect_odds_ego` "E.G.O grade").  The client computes those numbers from
the static dials, so they are readable exactly rather than estimated:

  cost line for tier t = ValueByGrade[grade-1][t] * CostAppearanceMultiplier[t], normalised
                         (`LimtoPackLogic.ValueWeights`; tier = clamp(cost,1,TopCost),
                          and tier 1 holds both COST 0 and COST 1 — "COST 0~1")
  E.G.O line           = the same tier weights folded through EgoGradeByCostColumn
                         (`LimtoPackLogic.EgoGradeWeights`); the draw then scales each EGO
                         tier by EgoGradeAppearanceMultiplier and an empty row of
                         EgoGradeOverrideByGrade means "use the fold"
  guarantee            = the pack catalogue's own `gradeList[].labelGuaranteeCount`
                         (3 keyword / 1 affiliation / 0 sinner) — and that same gradeList is
                         the whitelist of grades the pack may be offered at
  cards per pack       = LimtoPackDials.MixNormal / MixElite rows, chosen by the segment row
                         of MixWeights*BySegment
  pack grade           = per PACK (not per room): GradeWeightsNormalBySegment /
                         GradeWeightsBySegment, section-indexed
  pack type            = KEYWORD / ASSOCIATION / SINNER by AffiliationPackChance 0.2 and
                         SinnerPackChance 0.05

  python tools/limto_pack_odds.py            # the static contract only
  python tools/limto_pack_odds.py --corpus   # + what 10 894 captured pack openings dealt

Every corpus number is printed next to its static prediction, so a drift is visible instead
of argued about.  The corpus half is read-only and offline.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
from collections import Counter, defaultdict

STATIC_DATA = (r"E:\desktop\work\PortableLethe\server\src\OpenLethe.Resources\StaticData"
               r"\static-data")
CAPTURE_ROOT = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"

GRADES = (1, 2, 3, 4, 5, 6)
EGO_NAMES = ("ZAYIN", "TETH", "HE", "WAW", "ALEPH")
# LimtoCatalog.TopCost = max(CostBySeasonRank3); the displayed cost lines run 0~1..6.
TOP_COST = 6


def _rows(path):
    data = json.load(open(path, encoding="utf-8"))
    return data["list"] if isinstance(data, dict) else data


def load_tables():
    root = STATIC_DATA
    dials = _rows(os.path.join(root, "schema-craft-dials", "schema-craft-dials.json"))[0]
    scenario = _rows(os.path.join(root, "schema-craft", "schema-craft.json"))[0]
    catalog = _rows(os.path.join(root, "schema-craft-catalog",
                                 "schema-craft-catalog.json"))[0]
    ego_type = {}
    ego_dir = os.path.join(root, "ego")
    if os.path.isdir(ego_dir):
        for name in os.listdir(ego_dir):
            if name.endswith(".json"):
                for row in _rows(os.path.join(ego_dir, name)):
                    ego_type[row["id"]] = row.get("egoType")
    return {
        "pack": dials["LimtoPackDials"],
        "map": dials["LimtoMapDials"],
        "scenario": dials["LimtoScenarioDials"],
        "catalog": catalog,
        "ego_type": ego_type,
    }


class Static:
    def __init__(self, tables):
        self.pack = tables["pack"]
        self.map = tables["map"]
        self.personalities = {p["personalityId"]: p for p in tables["catalog"]["personalityList"]}
        self.packs = {p["id"]: p for p in tables["catalog"]["packDefinitionList"]}
        self.ego_type = tables["ego_type"]
        self.value_by_grade = self.pack["ValueByGrade"]
        self.cost_mult = self.pack["CostAppearanceMultiplier"]

    # -- the odds the client prints -----------------------------------------
    def tier_weights(self, grade):
        """LimtoPackLogic.ValueWeights — 6 normalised tier weights (tier 1 = COST 0~1)."""
        row = self.value_by_grade[grade - 1]
        raw = [max(0.0, row[i] if i < len(row) else 0.0)
               * (self.cost_mult[min(i, len(self.cost_mult) - 1)]) for i in range(TOP_COST)]
        total = sum(raw)
        if total <= 0:
            return [1.0] + [0.0] * (TOP_COST - 1)
        return [w / total for w in raw]

    def ego_weights(self, grade):
        """LimtoPackLogic.EgoGradeWeights — tier weights folded through EgoGradeByCostColumn.

        An empty EgoGradeOverrideByGrade row falls back to this fold; a non-empty one is the
        server's own per-grade EGO tier table (grade 2 ships one: [21.5, 76.5, 2.0, 0.0]).
        """
        column = self.pack["EgoGradeByCostColumn"]
        weights = self.tier_weights(grade)
        out = [0.0] * len(EGO_NAMES)
        for i, w in enumerate(weights):
            if i < len(column) and 0 <= column[i] < len(out):
                out[column[i]] += w
        total = sum(out)
        return [w / total for w in out] if total else out

    def ego_override(self, grade):
        rows = self.pack["EgoGradeOverrideByGrade"]
        return rows[grade - 1] if grade - 1 < len(rows) and rows[grade - 1] else None

    def guarantee(self, pack_id, grade):
        for row in self.packs[pack_id].get("gradeList") or []:
            if row["grade"] == grade:
                return row.get("labelGuaranteeCount", 0)
        return None

    def grades_of(self, pack_id):
        return sorted(row["grade"] for row in self.packs[pack_id].get("gradeList") or [])

    def pool_cost_share(self, pack_id, grade):
        """Card-level cost distribution predicted from the pack's own pool."""
        pool = [i for i in (self.packs[pack_id].get("personalityIds") or [])
                if i in self.personalities]
        weights = self.tier_weights(grade)
        total = sum(weights[self.tier(self.personalities[i]["cost"]) - 1] for i in pool)
        out = Counter()
        if total <= 0:
            return out
        for i in pool:
            out[self.personalities[i]["cost"]] += \
                weights[self.tier(self.personalities[i]["cost"]) - 1] / total
        return out

    def catalogue_share(self, pack_id, grade):
        """Share of a whole-catalogue tier-weighted draw that lands on this pack's label."""
        defn = self.packs[pack_id]
        kind, code = defn["labelKind"], defn.get("labelCode")
        weights = self.tier_weights(grade)

        def is_label(i):
            row = self.personalities[i]
            if kind == "KEYWORD":
                return code in (row.get("keywords") or [])
            if kind == "ASSOCIATION":
                return code in (row.get("associations") or [])
            return True

        allm = sum(weights[self.tier(p["cost"]) - 1] for p in self.personalities.values())
        labm = sum(weights[self.tier(p["cost"]) - 1]
                   for i, p in self.personalities.items() if is_label(i))
        return labm / allm if allm else 0.0

    def tier(self, cost):
        return max(1, min(cost, TOP_COST))

    # -- layout dials --------------------------------------------------------
    def mix_row(self, segment, elite, pick=None):
        table = self.pack["MixElite"] if elite else self.pack["MixNormal"]
        weights = (self.pack["MixWeightsEliteBySegment"] if elite
                   else self.pack["MixWeightsNormalBySegment"])[segment - 1]
        rows = [(row, w) for row, w in zip(table, weights) if w > 0]
        if not rows:
            return table[0]
        if pick is None:
            return rows
        total = sum(w for _, w in rows)
        x = pick * total
        for row, w in rows:
            x -= w
            if x <= 0:
                return row
        return rows[-1][0]

    def grade_weights(self, segment, elite=False):
        table = (self.map["GradeWeightsBySegment"] if elite
                 else self.map["GradeWeightsNormalBySegment"])[segment - 1]
        total = sum(table)
        return {g: w / total for g, w in zip(GRADES, table) if w > 0} if total else {}

    def type_shares(self):
        aff, sinner = self.map["AffiliationPackChance"], self.map["SinnerPackChance"]
        return {"KEYWORD": 1.0 - aff - sinner, "ASSOCIATION": aff, "SINNER": sinner}


def pct(x):
    return f"{100.0 * x:.2f}%"


def print_static(s: Static):
    print("== the odds the client prints ==")
    print()
    print("personality COST lines per pack grade   (tier 1 merges COST 0~1)")
    print(f"{'grade':>5} " + "".join(f"{('COST 0~1' if t == 1 else 'COST ' + str(t)):>9}"
                                    for t in range(1, 7))
          + f"{'packs@grade':>13}{'guarantee':>10}")
    for g in GRADES:
        cells = "".join(f"{pct(x):>9}" for x in s.tier_weights(g))
        packs = sum(1 for pid in s.packs if g in s.grades_of(pid))
        kw = next((s.guarantee(pid, g) for pid in s.packs
                   if s.packs[pid]["labelKind"] == "KEYWORD" and g in s.grades_of(pid)), None)
        print(f"{g:>5} {cells}{packs:>13}{str(kw):>10}")

    print()
    print("E.G.O grade lines per pack grade (tier fold; an override row wins)")
    print(f"{'grade':>5} " + "".join(f"{n[:5]:>8}" for n in EGO_NAMES[:4])
          + f"{'source':>12}")
    for g in GRADES:
        override = s.ego_override(g)
        # The shipped override row is in percent (21.5 = 21.5%), the fold is a share.
        weights = [w / 100.0 for w in override] if override else s.ego_weights(g)
        pad = list(weights) + [0.0] * (len(EGO_NAMES) - len(weights))
        cells = "".join(f"{pct(x):>8}" for x in pad[:4])
        print(f"{g:>5} {cells}{'override' if override else 'fold':>12}")
    print(f"  EgoGradeByCostColumn={s.pack['EgoGradeByCostColumn']} "
          f"appearance x{s.pack['EgoGradeAppearanceMultiplier']} MaxEgoTier={s.pack['MaxEgoTier']}")

    print()
    print("guaranteed label cards, from the catalogue's gradeList (also the grade whitelist)")
    for kind in ("KEYWORD", "ASSOCIATION", "SINNER"):
        ids = [pid for pid in s.packs if s.packs[pid]["labelKind"] == kind]
        per_grade = defaultdict(set)
        for pid in ids:
            for g in s.grades_of(pid):
                per_grade[g].add(s.guarantee(pid, g))
        cells = " ".join(f"g{g}:{sorted(v)}" for g, v in sorted(per_grade.items()))
        print(f"  {kind:12s} {len(ids):2d} packs  {cells}")
    print(f"  dials: LabelGuarantee={s.pack['LabelGuarantee']} "
          f"AffiliationLabelGuaranteeByGrade={s.pack['AffiliationLabelGuaranteeByGrade']}")
    print("  a pack is only offered at a grade its gradeList lists, and the guarantee is")
    print("  capped by the personality-card count (2-card packs promise 2, not 3)")

    print()
    print("cards per pack (MixNormal / MixElite by segment weight)")
    for elite in (False, True):
        for seg in range(1, 6):
            rows = s.mix_row(seg, elite)
            body = ", ".join(f"{r[0]}p/{r[1]}keep+{r[2]}e/{r[3]}keep @{w:g}%"
                             for r, w in rows)
            print(f"  {'elite ' if elite else 'normal'} s{seg}: {body}")

    print()
    print("per-PACK grade share (every pack rolls its own grade)")
    for elite in (False, True):
        for seg in range(1, 6):
            gw = s.grade_weights(seg, elite)
            print(f"  {'elite ' if elite else 'normal'} s{seg}: "
                  + "  ".join(f"g{g} {pct(w)}" for g, w in gw.items()))
    print("  pack type: " + "  ".join(f"{k} {pct(v)}" for k, v in s.type_shares().items()))

    print()
    print(f"label dials: LabelShare={s.pack['LabelShare']} LabelShareRest={s.pack['LabelShareRest']} "
          f"LabelFitShare={s.pack['LabelFitShare']} "
          f"LabelShareRerollMin={s.pack['LabelShareRerollMin']} "
          f"DeckKeywordChance={s.map['DeckKeywordChance']}")
    print(f"             AffiliationSlotChanceBySegment={s.pack['AffiliationSlotChanceBySegment'][0]} "
          f"PackDuplicateRetries={s.map['PackDuplicateRetries']}")


# ── corpus ───────────────────────────────────────────────────────────────────
class Corpus:
    def __init__(self):
        self.openings = 0
        self.rooms = 0
        self.grades_per_room = Counter()
        self.packs_per_room = Counter()
        self.pack_grade = defaultdict(Counter)     # section -> grade
        self.pack_kind = defaultdict(Counter)      # section -> label kind
        self.cost = defaultdict(Counter)           # grade -> cost
        self.cost_n = Counter()
        self.pred_cost = defaultdict(Counter)      # grade -> cost, pool-weighted
        self.ego = defaultdict(Counter)            # grade -> ego type
        self.slot_label = defaultdict(Counter)     # (kind, n cards) -> #LABEL slots
        self.slot_hit = defaultdict(Counter)       # (kind, slot kind) -> matched
        self.guarantee_hit = defaultdict(Counter)  # kind -> #label cards per pack
        self.rest_hit = defaultdict(Counter)       # pack id -> matched
        self.dups = Counter()
        self.draw_mix = Counter()

    # -- a pack opening ------------------------------------------------------
    def opening(self, pending, static: Static):
        label = pending.get("packLabel") or {}
        pack_id, grade = label.get("packId"), label.get("grade")
        if pack_id not in static.packs or grade is None:
            return
        defn = static.packs[pack_id]
        kind, code = defn["labelKind"], defn.get("labelCode")
        self.openings += 1
        draw = pending.get("packDraw") or {}
        if draw:
            self.draw_mix[(draw.get("personalityCards"), draw.get("personalityKeep"),
                           draw.get("egoCards"), draw.get("egoKeep"))] += 1

        cards = pending.get("cards") or []
        slots = pending.get("cardSlots") or []
        pred = static.pool_cost_share(pack_id, grade)
        ids, labels, n, nlab, nlabel_slots = [], 0, 0, 0, 0
        for i, card in enumerate(cards):
            slot_kind = (slots[i].get("kind") if i < len(slots) else None) or "?"
            ctype = card.get("cardType")
            if ctype == "EGO":
                self.ego[grade][static.ego_type.get(card.get("id"))] += 1
                continue
            if ctype != "PERSONALITY":
                continue
            row = static.personalities.get(card.get("id"))
            if row is None:
                continue
            n += 1
            ids.append(card.get("id"))
            if slot_kind == "LABEL":
                nlabel_slots += 1
            self.cost[grade][row["cost"]] += 1
            self.cost_n[grade] += 1
            for c, share in pred.items():
                self.pred_cost[grade][c] += share
            if kind == "KEYWORD":
                ok = code in (row.get("keywords") or [])
            elif kind == "ASSOCIATION":
                ok = code in (row.get("associations") or [])
            else:
                ok = str(card.get("sinnerId")) == str(code)
            nlab += 1 if ok else 0
            self.slot_hit[(kind, slot_kind)][ok] += 1
            if slot_kind == "REST":
                self.rest_hit[pack_id][ok] += 1
        if n:
            self.slot_label[(kind, n)][nlabel_slots] += 1
            self.guarantee_hit[kind][nlab] += 1
        self.dups[len(ids) - len(set(ids))] += 1

    # -- a room's pack list --------------------------------------------------
    def room(self, pending, static: Static, section):
        packs = pending.get("roomPacks") or []
        if not packs:
            return
        self.rooms += 1
        self.packs_per_room[len(packs)] += 1
        grades = [p.get("grade") for p in packs]
        self.grades_per_room[len(set(grades))] += 1
        for p in packs:
            pid = p.get("packId")
            self.pack_grade[section][p.get("grade")] += 1
            if pid in static.packs:
                self.pack_kind[section][static.packs[pid]["labelKind"]] += 1


def scan_corpus():
    if not os.path.isdir(CAPTURE_ROOT):
        return None
    static = Static(load_tables())
    corpus = Corpus()
    for run in sorted(d for d in os.listdir(CAPTURE_ROOT)
                      if os.path.isdir(os.path.join(CAPTURE_ROOT, d))):
        path = os.path.join(CAPTURE_ROOT, run, "events.jsonl")
        if not os.path.isfile(path):
            continue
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
                result = body.get("result") or {}
                state = result.get("state") or ((result.get("run") or {}).get("state")) or {}
                pending = state.get("pending") or {}
                kind = pending.get("kind")
                if kind == "PACK":
                    corpus.opening(pending, static)
                elif kind == "PACK_OFFER":
                    rooms = {r["id"]: r for r in ((state.get("map") or {}).get("rooms") or [])}
                    section = (rooms.get(pending.get("roomId")) or {}).get("section") \
                        or state.get("section") or 0
                    if section:
                        corpus.room(pending, static, section)
    return static, corpus


# ── live server side (same extractor, so the tables are comparable) ─────────
def scan_server(base, runs):
    """Plays real runs on a running server and feeds the same Corpus accumulator."""
    import urllib.request

    static = Static(load_tables())
    corpus = Corpus()

    def call(op, params=None):
        body = json.dumps({"parameters": params}).encode()
        req = urllib.request.Request(f"{base.rstrip('/')}/api/{op}", data=body,
                                     headers={"Content-Type": "application/json"},
                                     method="POST")
        with urllib.request.urlopen(req, timeout=60) as resp:
            return json.loads(resp.read().decode())

    def ok(op, params=None):
        payload = call(op, params)
        return payload.get("result") if payload.get("state") == "ok" else None

    def state_of(result):
        if isinstance(result, dict) and isinstance(result.get("state"), dict):
            return result["state"]
        run = (result or {}).get("run") if isinstance(result, dict) else None
        return (run or {}).get("state")

    def retire():
        info = ok("GetLimtoChessInfo", {"runningId": 1})
        st = state_of(info) if info else None
        if not st:
            return
        if st.get("status") not in (5, 6, 7):
            ok("GiveUpLimtoChess", {"runningId": 1, "seq": st["seq"]})
        info = ok("GetLimtoChessInfo", {"runningId": 1})
        st = state_of(info) if info else None
        if st:
            ok("AcquireLimtoChessReward", {"runningId": 1, "seq": st["seq"]})

    for _ in range(runs):
        retire()
        started = ok("StartLimtoChess", {"runningId": 1, "startPersonalityIds": [],
                                         "isAutoSelect": True, "deckId": 0})
        st = state_of(started)
        if not st:
            break
        steps = 0
        while st and st.get("status") not in (5, 6, 7) and steps < 700:
            steps += 1
            pending = st.get("pending") or {}
            if pending.get("kind") == "PACK":
                corpus.opening(pending, static)
            elif pending.get("kind") == "PACK_OFFER":
                section = st.get("section") or 0
                if section:
                    corpus.room(pending, static, section)
            status, seq = st["status"], st["seq"]
            if status == 1:
                r = ok("RollLimtoChessDice", {"runningId": 1, "seq": seq})
            elif status == 2:
                r = ok("MoveLimtoChessRoom", {
                    "runningId": 1, "seq": seq,
                    "roomId": st["lastRoll"]["reachableRoomIds"][-1]})
            elif status == 3:
                r = ok("EndLimtoChessBattle", {
                    "runningId": 1, "seq": seq, "isWin": True, "mpList": [],
                    "damageList": [], "formationOrder": [], "retryCount": 0,
                    "isGiveUp": False})
            elif not pending:
                r = ok("SelectLimtoChessTemptation", {
                    "runningId": 1, "seq": seq, "isAccept": False, "slotIndex": 0})
            elif pending.get("kind") == "SECTION_BOSS_REWARD":
                r = ok("SelectLimtoChessSectionBossReward", {
                    "runningId": 1, "seq": seq, "giftIndex": 0, "optionIndex": 0,
                    "targetGiftIds": [], "targetSinnerIds": [], "cardIndex": 0,
                    "rosterDropSinnerIds": [], "packSinnerId": 0})
            else:
                picks = (list(range(pending.get("selectCount") or 1))
                         if pending.get("kind") == "PACK" else [0])
                r = ok("SelectLimtoChessChoice", {
                    "runningId": 1, "seq": seq, "kind": pending.get("kind"),
                    "selectedIndexes": picks, "shardIndexes": [],
                    "targetSinnerIds": [], "targetGiftIds": [], "cardIndex": 0,
                    "rosterDropSinnerIds": []})
            if not r:
                break
            st = state_of(r)
    retire()
    return static, corpus


def print_corpus(static: Static, c: Corpus):
    print()
    print(f"== what the corpus dealt ({c.openings} packed openings, {c.rooms} pack rooms) ==")

    print()
    print("packs per room / distinct grades per room")
    print(f"  packs:  {dict(sorted(c.packs_per_room.items()))}")
    tot = sum(c.grades_per_room.values())
    print("  grades: " + "  ".join(f"{k} of 6: {pct(v / tot)}"
                                  for k, v in sorted(c.grades_per_room.items())))

    print()
    print("per-PACK grade share by section: corpus vs GradeWeightsNormalBySegment")
    for sec in sorted(c.pack_grade):
        n = sum(c.pack_grade[sec].values())
        obs = "  ".join(f"g{g}:{pct(v / n)}" for g, v in sorted(c.pack_grade[sec].items()))
        pred = static.grade_weights(min(sec, 5))
        prd = "  ".join(f"g{g}:{pct(w)}" for g, w in pred.items())
        print(f"  s{sec} n={n:6d}  {obs}")
        print(f"  {'':>9} pred  {prd}")

    print()
    print("personality COST distribution per pack grade: corpus vs the pack's own pool")
    print(f"{'grade':>5}{'cards':>8} " + "".join(f"{'c' + str(k):>7}" for k in range(7)))
    for g in GRADES:
        n = c.cost_n[g]
        if not n:
            continue
        print(f"{g:>5}{n:>8} " + "".join(f"{pct(c.cost[g][k] / n):>7}" for k in range(7)))
        pn = sum(c.pred_cost[g].values())
        if pn:
            print(f"{'':>5}{'pred':>8} "
                  + "".join(f"{pct(c.pred_cost[g][k] / pn):>7}" for k in range(7)))

    print()
    print("E.G.O grade of the dealt cards, per pack grade (the dials ship only grade 2's row)")
    print(f"{'grade':>5}{'cards':>8} " + "".join(f"{n[:5]:>8}" for n in EGO_NAMES))
    for g in GRADES:
        n = sum(c.ego[g].values())
        if not n:
            continue
        print(f"{g:>5}{n:>8} " + "".join(f"{pct(c.ego[g][t] / n):>8}" for t in EGO_NAMES))
    print(f"{'':>5}{'dials':>8} " + "".join(
        f"{pct(x):>8}" for x in (static.ego_override(2) or static.ego_weights(2))[:5])
        + "   <- grade 2 override row")

    print()
    print("LABEL slots per pack: exactly the guarantee, at random positions")
    for (kind, n), counter in sorted(c.slot_label.items()):
        total = sum(counter.values())
        body = "  ".join(f"{k}label:{pct(v / total)}" for k, v in sorted(counter.items()))
        print(f"  {kind:12s} {n} cards ({total:5d} packs): {body}")

    print()
    print("label match rate by slot kind")
    for (kind, slot), counter in sorted(c.slot_hit.items()):
        n = sum(counter.values())
        print(f"  {kind:12s} {str(slot):6s} n={n:6d}  match {pct(counter[True] / n)}")

    print()
    print("free (REST) slot label hit rate per keyword pack "
          "— 0.3x label pool + 0.7x whole catalogue")
    for pid, counter in sorted(c.rest_hit.items()):
        if static.packs[pid]["labelKind"] != "KEYWORD":
            continue
        n = sum(counter.values())
        if n < 200:
            continue
        share = sum(static.catalogue_share(pid, g) for g in (1, 2, 3, 4, 5)) / 5
        print(f"  pack={pid} rest={n:5d} match {pct(counter[True] / n):>7}  "
              f"catalogue share {pct(share):>7}  predicted {pct(0.3 + 0.7 * share):>7}")
    print("  association packs draw free slots from the catalogue only:")
    for pid, counter in sorted(c.rest_hit.items()):
        kind = static.packs[pid]["labelKind"]
        if kind == "SINNER":
            continue
        n = sum(counter.values())
        if n < 200 or kind != "ASSOCIATION":
            continue
        share = sum(static.catalogue_share(pid, g) for g in (1, 2, 3, 4, 5)) / 5
        print(f"  pack={pid} rest={n:5d} match {pct(counter[True] / n):>7}  "
              f"catalogue share {pct(share):>7}")

    print()
    print("personality duplicates inside one pack: " + str(dict(sorted(c.dups.items()))))
    print("packDraw mixes seen: "
          + ", ".join(f"{mix}x{n}" for mix, n in c.draw_mix.most_common()))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--corpus", action="store_true",
                    help="also score the captured corpus")
    ap.add_argument("--base", default="",
                    help="also play runs on a live server and score it the same way")
    ap.add_argument("--runs", type=int, default=8)
    args = ap.parse_args()

    static = Static(load_tables())
    print_static(static)
    if args.corpus:
        result = scan_corpus()
        if result is None:
            print("\n(no corpus at CAPTURE_ROOT)", file=sys.stderr)
        else:
            print_corpus(*result)
    if args.base:
        print()
        print(f"########## our server ({args.base}, {args.runs} runs) ##########")
        print_corpus(*scan_server(args.base, args.runs))
    return 0


if __name__ == "__main__":
    sys.exit(main())
