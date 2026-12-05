"""Answer the open behavioural questions from the corpus in one pass.

Sections:
  R  rewardList by (reachedSection, status) and passExp by reachedSection
  T  pending-kind transition graph (what follows what, after which op)
  E  elite room: EndBattle(win) -> first pending
  B  section boss: after SECTION_BOSS_REWARD selection -> status/section delta
  P  rollPenalty append rule (rollCountInSection / reserveRoll at append time)
  X  temptation rollCost by section (vs costWeightList)
  V  event pick kinds by eventId, and option counts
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


def main():
    reward = Counter()
    passexp = defaultdict(Counter)
    trans = Counter()
    elite_first = Counter()
    boss_after = Counter()
    penalty_rule = Counter()
    tempt_cost = Counter()
    event_pick = Counter()
    event_opts = Counter()
    prev_pending = None
    prev_op = None

    runs = sorted(d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d)))
    for run in runs:
        p = os.path.join(ROOT, run, "events.jsonl")
        if not os.path.isfile(p):
            continue
        prev_state = None
        prev_op = None
        prev_pending = None
        for ev in iter_events(p):
            path = (ev.get("path") or "").replace("/api/", "")
            if ev.get("kind") == "request":
                prev_op = path
                continue
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            r = body.get("result")
            if not isinstance(r, dict):
                continue

            if path == "AcquireLimtoChessReward":
                rl = r.get("rewardList") or []
                key = (r.get("reachedSection"), r.get("status"),
                       tuple((x.get("type"), x.get("id"), x.get("num")) for x in rl))
                reward[key] += 1
                pe = r.get("passExp") or {}
                passexp[r.get("reachedSection")][
                    (pe.get("battleExp"), pe.get("bonusExp"))] += 1

            st = r.get("state")
            if isinstance(st, dict):
                pend = st.get("pending") or {}
                kind = pend.get("kind") or "-"
                if prev_state is not None:
                    trans[(prev_op, prev_pending, kind, st.get("status"))] += 1
                    # roll penalty append rule
                    old = len(prev_state.get("rollPenalties") or [])
                    new = len(st.get("rollPenalties") or [])
                    if new > old and path == "RollLimtoChessDice":
                        penalty_rule[
                            (prev_state.get("rollCountInSection"),
                             prev_state.get("reserveRoll"),
                             prev_state.get("reserveRollUsedInSection"),
                             st.get("rollCountInSection"))
                        ] += 1
                prev_pending = None if kind == "-" else kind
                prev_state = st

                if kind == "ELITE_REWARD" and path == "EndLimtoChessBattle":
                    elite_first[(len(pend.get("rewardOptions") or []),
                                 tuple(o.get("type") for o in pend.get("rewardOptions") or []))] += 1
                if path == "SelectLimtoChessSectionBossReward":
                    boss_after[(st.get("status"), st.get("section"), st.get("rollCountInSection"))] += 1
                if path == "MoveLimtoChessRoom" and st.get("temptation"):
                    t = st["temptation"]
                    for slot in t.get("slots") or []:
                        tempt_cost[(st.get("section"), slot.get("kind"), slot.get("rollCost"))] += 1
                if kind == "EVENT":
                    event_pick[kind] += 1
                    pick = pend.get("eventPick") or {}
                    if pick:
                        event_pick[pick.get("kind")] += 1
                    event_opts[(pend.get("eventId"), len(pend.get("eventOptions") or []))] += 1
            prev_op = path

    print("== R rewardList by (reachedSection, status, items)")
    for k, v in sorted(reward.items(), key=lambda kv: (kv[0][0] or 0, -kv[1])):
        print("   reached=%s status=%s %s : %d" % (k[0], k[1], k[2], v))
    print("\n== R2 passExp (battle,bonus) by reachedSection")
    for sec in sorted(passexp):
        print("   sec=%s %s" % (sec, dict(passexp[sec].most_common(6))))

    print("\n== T pending transitions (prev_op, prev_pending -> kind, status): top 40")
    for k, v in trans.most_common(40):
        print("   %-34s %-22s -> %-22s st=%s : %d" % (k[0], k[1], k[2], k[3], v))

    print("\n== E elite EndBattle(win) reward options (count, types)")
    for k, v in elite_first.most_common(10):
        print("   n=%s %s : %d" % (k[0], k[1], v))

    print("\n== B after section boss reward: (status, section, rollCountInSection)")
    for k, v in boss_after.most_common(10):
        print("   %s : %d" % (k, v))

    print("\n== P rollPenalty append at (rollsBefore, reserveBefore, usedBefore, rollsAfter)")
    for k, v in sorted(penalty_rule.items(), key=lambda kv: -kv[1])[:20]:
        print("   %s : %d" % (k, v))

    print("\n== X temptation rollCost by (section, kind)")
    for k, v in sorted(tempt_cost.items(), key=lambda kv: -kv[1])[:24]:
        print("   %s : %d" % (k, v))

    print("\n== V event (eventId, optionCount) top 24")
    for k, v in event_opts.most_common(24):
        print("   %s : %d" % (k, v))
    print("   pick kinds:", {k: v for k, v in event_pick.items() if isinstance(k, str)})


if __name__ == "__main__":
    main()
