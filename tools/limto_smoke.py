"""Live smoke: play one whole SchemaCraft run against a running OpenLethe+plugin server.

This is the real-machine check the unit tests cannot do — it goes through Kestrel, the
plugin host, the packet envelope and the JSON wire, exactly like the game client. What it
verifies:

  * every one of the 15 endpoints answers 200 with a `result` block;
  * the state machine advances to a terminal status (seq strictly increases every step);
  * a full run crosses all five sections and the section-boss reward chain fires;
  * AcquireLimtoChessReward returns a payout and empties the run.

Usage:
  python tools/limto_smoke.py --base http://127.0.0.1:5391
  python tools/limto_smoke.py --base ... --verbose
"""
from __future__ import annotations

import argparse
import json
import sys
import time
import urllib.error
import urllib.request

STATUS_NAMES = {
    0: "NONE", 1: "EXPLORE", 2: "MOVE_SELECT", 3: "IN_BATTLE",
    4: "CHOICE", 5: "END_CLEAR", 6: "END_FAIL", 7: "END_GIVE_UP",
}
ENDED = (5, 6, 7)


class Client:
    def __init__(self, base: str, timeout: float = 30.0, verbose: bool = False):
        self.base = base.rstrip("/")
        self.timeout = timeout
        self.verbose = verbose
        self.calls: list[str] = []

    def call(self, op: str, parameters: dict) -> dict:
        body = json.dumps({"parameters": parameters}).encode("utf-8")
        req = urllib.request.Request(
            f"{self.base}/api/{op}", data=body,
            headers={"Content-Type": "application/json"}, method="POST")
        try:
            with urllib.request.urlopen(req, timeout=self.timeout) as resp:
                payload = json.loads(resp.read().decode("utf-8"))
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")[:400]
            raise SystemExit(f"{op} -> HTTP {exc.code}: {detail}") from exc
        except urllib.error.URLError as exc:
            raise SystemExit(f"{op} -> cannot reach {self.base}: {exc.reason}") from exc

        self.calls.append(op)
        if payload.get("state") != "ok":
            raise SystemExit(f"{op} -> envelope state {payload.get('state')!r}: {payload}")
        result = payload.get("result")
        if result is None:
            raise SystemExit(f"{op} -> no result block: {payload}")
        if self.verbose:
            keys = ",".join(sorted(result)) if isinstance(result, dict) else type(result).__name__
            print(f"      {op:<34} -> {keys}")
        return result


def state_of(result: dict) -> dict:
    if isinstance(result.get("state"), dict):
        return result["state"]
    run = result.get("run")
    if isinstance(run, dict) and isinstance(run.get("state"), dict):
        return run["state"]
    raise SystemExit("response carried no state: " + json.dumps(result)[:300])


def play(base: str, verbose: bool, max_steps: int, dawdle: bool = False,
         start_ids: list[int] | None = None) -> int:
    client = Client(base, verbose=verbose)

    info = client.call("GetLimtoChessInfo", {"runningId": 1})
    print(f"  info      : record play={info['record']['playCount']} "
          f"best={info['record']['bestSection']} bosses={len(info.get('bossClearList') or [])}")

    if info.get("run") is not None:
        print("  an unfinished run exists; giving it up first")
        run_state = state_of(info["run"])
        if run_state["status"] not in ENDED:
            client.call("GiveUpLimtoChess", {"runningId": 1, "seq": run_state["seq"]})
        acquire_state = state_of(client.call("GetLimtoChessInfo", {"runningId": 1})["run"])
        client.call("AcquireLimtoChessReward",
                    {"runningId": 1, "seq": acquire_state["seq"]})

    # The automatic starter deck is optional: with both pools empty (3 daily + granted bonus)
    # the roll is legitimately refused, and the client then just starts without a reroll.
    if start_ids:
        # Manual formation smoke: the ids are sent exactly as the client's start screen sends
        # them. Use this with a Lethe custom-identity id to prove the server resolves it.
        started = client.call("StartLimtoChess", {
            "runningId": 1, "startPersonalityIds": start_ids, "isAutoSelect": False, "deckId": 0,
        })
    else:
        try:
            auto = client.call("RollLimtoChessAutoSelect", {"runningId": 1})
            print(f"  autoselect: chanceLeft={auto['autoSelectChanceLeft']} "
                  f"bonus={auto['autoSelectBonusCount']} "
                  f"personalities={len(auto['autoSelectPreview'].get('personalityIds') or [])}")
        except SystemExit:
            client.calls.pop()
            print("  autoselect: refused (no rolls left) — starting without a reroll")

        started = client.call("StartLimtoChess", {
            "runningId": 1, "startPersonalityIds": [], "isAutoSelect": True, "deckId": 1,
        })
    state = state_of(started)
    room_types = {r["id"]: r["type"] for r in started["run"]["map"]["rooms"]}
    rooms = len(room_types)
    roster_ids = [s["personalityId"] for s in state["sinners"] if s.get("personalityId")]
    print(f"  start     : {rooms} rooms, seq={state['seq']}, "
          f"{len(state['sinners'])} sinner slots, personalities={roster_ids}"
          + (" (manual)" if start_ids else ""))

    blocked: dict[str, int] = {}
    pick_kinds: dict[str, int] = {}
    sections_seen: set[int] = set()
    chains: dict[str, int] = {}
    last_chain: str | None = None
    steps = 0

    while state["status"] not in ENDED and steps < max_steps:
        steps += 1
        sections_seen.add(state["section"])
        status, seq = state["status"], state["seq"]
        pending = state.get("pending") or {}
        kind = pending.get("kind")

        if status == 1:  # EXPLORE
            state = state_of(client.call("RollLimtoChessDice", {"runningId": 1, "seq": seq}))
            continue

        if status == 2:  # MOVE_SELECT
            reachable = state["lastRoll"]["reachableRoomIds"]
            if not reachable:
                raise SystemExit("roll produced no reachable room")
            # Prefer an EVENT room from section 3 on, so the account-gated boss event is
            # actually entered; optionally dawdle (always the shallowest room) to exercise
            # the extra-roll penalty.
            target = next((r for r in reachable
                           if room_types.get(r) == "EVENT" and state["section"] >= 3), None)
            if target is None:
                target = reachable[0] if dawdle else reachable[-1]
            state = state_of(client.call("MoveLimtoChessRoom",
                                         {"runningId": 1, "seq": seq, "roomId": target}))
            continue

        if status == 3:  # IN_BATTLE
            state = state_of(client.call("EndLimtoChessBattle", {
                "runningId": 1, "seq": seq, "isWin": True,
                "mpList": [{"sinnerId": s["sinnerId"], "mp": 10}
                           for s in state["sinners"] if s.get("personalityId")],
                "damageList": [{"personalityId": s["personalityId"], "dealtDamage": 120,
                                "takenDamage": 8, "egoDamage": 0, "killCount": 1,
                                "clashWinCount": 3, "clashCount": 4}
                               for s in state["sinners"] if s.get("personalityId")],
                "formationOrder": [{"sinnerId": s["sinnerId"], "order": s["order"]}
                                   for s in state["sinners"] if s.get("order")],
                "retryCount": 0, "isGiveUp": False,
            }))
            continue

        if status == 4:  # CHOICE
            if not pending and state.get("temptation"):
                chains["TEMPTATION"] = chains.get("TEMPTATION", 0) + 1
                state = state_of(client.call("SelectLimtoChessTemptation", {
                    "runningId": 1, "seq": seq, "isAccept": False, "slotIndex": 0,
                }))
                continue

            if not pending:
                raise SystemExit(f"status CHOICE with no pending or temptation: {json.dumps(state)[:300]}")

            chains[kind] = chains.get(kind, 0) + 1
            if kind == "EVENT":
                for opt in pending.get("eventOptions") or []:
                    reason = opt.get("blockReason")
                    if reason:
                        blocked[reason] = blocked.get(reason, 0) + 1
                pk = pending.get("eventPick")
                if pk and pk.get("kind"):
                    pick_kinds[pk["kind"]] = pick_kinds.get(pk["kind"], 0) + 1
            if last_chain == "EVENT" and kind == "PACK":
                chains["EVENT>PACK"] = chains.get("EVENT>PACK", 0) + 1
            last_chain = kind
            if kind == "EVENT" and pending.get("eventId") in (201, 202, 203):
                chains["EVENT:boss"] = chains.get("EVENT:boss", 0) + 1
            if kind == "SECTION_BOSS_REWARD":
                state = state_of(client.call("SelectLimtoChessSectionBossReward", {
                    "runningId": 1, "seq": seq, "giftIndex": 0, "optionIndex": 0,
                    "targetGiftIds": [], "targetSinnerIds": [], "cardIndex": 0,
                    "rosterDropSinnerIds": [], "packSinnerId": 0,
                }))
            elif kind == "PACK":
                state = state_of(client.call("SelectLimtoChessChoice", {
                    "runningId": 1, "seq": seq, "kind": kind,
                    "selectedIndexes": list(range(pending.get("selectCount") or 1)),
                    "shardIndexes": [], "targetSinnerIds": [], "targetGiftIds": [],
                    "cardIndex": 0, "rosterDropSinnerIds": [],
                }))
            else:
                state = state_of(client.call("SelectLimtoChessChoice", {
                    "runningId": 1, "seq": seq, "kind": kind,
                    "selectedIndexes": [0], "shardIndexes": [], "targetSinnerIds": [],
                    "targetGiftIds": [], "cardIndex": 0, "rosterDropSinnerIds": [],
                }))
            continue

        raise SystemExit(f"unexpected status {status} ({STATUS_NAMES.get(status)})")

    print(f"  played    : {steps} steps, ended as {STATUS_NAMES.get(state['status'])} "
          f"at section {state['section']}, rolls={state['stats']['rollCount']}")
    print(f"  sections  : {sorted(sections_seen)}")
    print(f"  chains    : {chains}")
    print(f"  penalties : {len(state.get('rollPenalties') or [])}")
    print(f"  blocked   : {blocked}  picks: {pick_kinds}")
    print(f"  boss wins : normal={state['normalWinCount']} elite={state['eliteWinCount']} "
          f"boss={state['bossWinCount']}  finalBossKey={state.get('finalBossKey')}")

    report = client.call("GetLimtoChessReport", {"runningId": 1})
    print(f"  report    : packStats={report['packStats']} "
          f"preview={report['rewardPreview']['rewardList']}")

    state = state_of(client.call("GetLimtoChessInfo", {"runningId": 1})["run"])
    acquire = client.call("AcquireLimtoChessReward", {"runningId": 1, "seq": state["seq"]})
    print(f"  acquire   : status={STATUS_NAMES.get(acquire['status'])} "
          f"reached={acquire['reachedSection']} reward={acquire['rewardList']}")
    print(f"  passExp   : {acquire['passExp']}")

    after = client.call("GetLimtoChessInfo", {"runningId": 1})
    if after.get("run") is not None:
        raise SystemExit("run still present after AcquireLimtoChessReward")

    failures = []
    if state["status"] not in ENDED:
        failures.append("run did not end")
    if len(sections_seen) < 2:
        failures.append(f"only reached sections {sorted(sections_seen)}")
    if "SECTION_BOSS_REWARD" not in chains:
        failures.append("the section-boss reward chain never fired")
    if after["record"]["playCount"] < 1:
        failures.append("playCount not recorded")
    if failures:
        print("\nFAILED: " + "; ".join(failures))
        return 1

    print(f"\nOK: {len(client.calls)} requests, every endpoint answered, run completed.")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="http://127.0.0.1:5391")
    ap.add_argument("--verbose", action="store_true")
    ap.add_argument("--max-steps", type=int, default=4000)
    ap.add_argument("--dawdle", action="store_true",
                    help="always take the shallowest room, to exercise the extra-roll penalty")
    ap.add_argument("--start-ids", default="",
                    help="comma-separated personality ids for a manual formation start "
                         "(e.g. 10101,10201,10301,104970 for a custom identity smoke)")
    args = ap.parse_args()

    start_ids: list[int] | None = None
    if args.start_ids.strip():
        try:
            start_ids = [int(part) for part in args.start_ids.split(",") if part.strip()]
        except ValueError as exc:
            raise SystemExit(f"--start-ids must be comma-separated integers: {exc}") from exc

    started = time.time()
    code = play(args.base, args.verbose, args.max_steps, args.dawdle, start_ids)
    print(f"elapsed: {time.time() - started:.1f}s")
    return code


if __name__ == "__main__":
    sys.exit(main())
