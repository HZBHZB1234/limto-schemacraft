#!/usr/bin/env python3
"""Measure the SchemaCraft distributions in a local capture corpus.

Offline tool. It NEVER runs at server runtime and the plugin never reads its input: the
corpus is evidence used to calibrate and gate the generator, nothing more. When the corpus
is absent the tool exits with a clear message and code 0 (nothing to do), so a checkout
without captures still builds and tests.

    python tools/limto_calibrate.py --captures <dir> [--since 20261126] [--out data/calibration.json]

Environment fallbacks: LIMTO_CAPTURES, then the SeedOfMirror default path used on this box.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from collections import Counter, defaultdict

DEFAULT_CAPTURES = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"

# Minimal sample sizes before a metric is allowed to gate anything (DRIFT.md D-14).
MIN_SAMPLES = {
    "dice": 1000,
    "rooms_per_section": 100,
    "room_type": 100,
    "link_degree": 1000,
    "pack_offer": 100,
    "pack_select": 100,
    "canvas": 50,
}


def iter_events(path: str):
    with open(path, "rb") as handle:
        for line in handle:
            # Session events never mention LimtoChess but carry the client build version.
            if b"LimtoChess" not in line and b'"session"' not in line:
                continue
            try:
                yield json.loads(line.decode("utf-8", "replace"))
            except json.JSONDecodeError:
                continue


def scan(captures: str, since: str | None):
    dice = Counter()
    rooms_per_section = defaultdict(Counter)
    room_type = defaultdict(Counter)
    link_degree = Counter()
    canvas = Counter()
    pack_offer = Counter()
    pack_select = Counter()
    enemy_sets = defaultdict(Counter)
    pack_grades = defaultdict(Counter)
    builds = Counter()
    maps = 0
    runs_with_limto = 0

    for run in sorted(os.listdir(captures)):
        if since and run < since:
            continue
        path = os.path.join(captures, run, "events.jsonl")
        if not os.path.isfile(path):
            continue
        try:
            with open(path, "rb") as handle:
                blob = handle.read()
        except OSError:
            continue
        if b"LimtoChess" not in blob:
            continue
        runs_with_limto += 1

        for event in iter_events(path):
            if event.get("kind") == "session":
                builds[(event.get("userAuth") or {}).get("version")] += 1
            if event.get("kind") != "response":
                continue
            try:
                body = json.loads(event.get("body_raw") or "{}")
            except json.JSONDecodeError:
                continue
            result = body.get("result") or {}
            state = result.get("state") or {}
            path_name = event.get("path") or ""

            if "RollLimtoChessDice" in path_name:
                roll = (state.get("lastRoll") or {}).get("value")
                if isinstance(roll, int):
                    dice[roll] += 1

            pending = state.get("pending") or {}
            if pending.get("kind") == "PACK_OFFER":
                pack_offer[len(pending.get("offerIndexes") or [])] += 1
            if pending.get("kind") == "PACK":
                pack_select[pending.get("selectCount")] += 1

            map_obj = (result.get("run") or {}).get("map") or result.get("map")
            if not map_obj or not map_obj.get("rooms"):
                continue
            maps += 1
            rooms = map_obj["rooms"]
            areas = map_obj.get("sectionAreas") or []
            per_section = Counter()
            for room in rooms:
                section = room.get("section")
                if not isinstance(section, int):
                    continue
                per_section[section] += 1
                room_type[section][room.get("type")] += 1
                if room.get("enemySetId"):
                    enemy_sets[(section, room.get("type"))][room["enemySetId"]] += 1
                if room.get("packGrade"):
                    pack_grades[section][room["packGrade"]] += 1
            for section, count in per_section.items():
                rooms_per_section[section][count] += 1

            degree = Counter()
            for link in map_obj.get("links") or []:
                degree[link.get("a")] += 1
                degree[link.get("b")] += 1
            for value in degree.values():
                link_degree[value] += 1

            if areas:
                xs = [a["x"] for a in areas]
                ys = [a["y"] for a in areas]
                canvas[
                    (max(a["x"] + a["width"] for a in areas) - min(xs),
                     max(a["y"] + a["height"] for a in areas) - min(ys))
                ] += 1

    return {
        "runs_with_limto": runs_with_limto,
        "maps": maps,
        "builds": dict(builds),
        "dice": dict(sorted(dice.items())),
        "rooms_per_section": {str(s): dict(sorted(c.items())) for s, c in sorted(rooms_per_section.items())},
        "room_type": {str(s): dict(c.most_common()) for s, c in sorted(room_type.items())},
        "link_degree": dict(sorted(link_degree.items())),
        "canvas": {"{}x{}".format(*k): v for k, v in canvas.most_common(12)},
        "pack_offer_indexes": dict(sorted(pack_offer.items())),
        "pack_select_count": {str(k): v for k, v in sorted(pack_select.items())},
        "enemy_sets": {
            "{}|{}".format(*k): {"distinct": len(v), "samples": sum(v.values()), "top": v.most_common(6)}
            for k, v in sorted(enemy_sets.items())
        },
        "pack_grades": {str(s): dict(sorted(c.items())) for s, c in sorted(pack_grades.items())},
    }


def as_fractions(counter: dict, key_type=int) -> dict:
    total = sum(counter.values())
    if total == 0:
        return {}
    return {str(k): round(counter[k] / total, 4) for k in sorted(counter, key=lambda x: key_type(x))}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--captures", default=os.environ.get("LIMTO_CAPTURES") or DEFAULT_CAPTURES)
    parser.add_argument("--since", default="20261126", help="ignore runs older than this (YYYYMMDD prefix)")
    parser.add_argument("--out", default=os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "data", "calibration.json"))
    args = parser.parse_args()

    if not os.path.isdir(args.captures):
        print("no capture corpus at '{}' -- nothing to calibrate".format(args.captures))
        print("(offline tool only; the plugin never needs this)")
        return 0

    raw = scan(args.captures, args.since)
    if raw["maps"] == 0 and not raw["dice"]:
        print("corpus has no LimtoChess traffic -- nothing to calibrate")
        return 0

    dice_fractions = as_fractions(raw["dice"])
    calibration = {
        "schema": "limto-calibration/1",
        "source": {"tool": "tools/limto_calibrate.py", "since": args.since, "builds": raw["builds"],
                   "runs_with_limto": raw["runs_with_limto"], "maps": raw["maps"]},
        "min_samples": MIN_SAMPLES,
        "confidence": {},
        "dice": {"counts": raw["dice"], "fractions": dice_fractions,
                 "faces_from_static_table": [1, 1, 2, 2, 2, 3, 3, 3]},
        "rooms_per_section": raw["rooms_per_section"],
        "room_type": raw["room_type"],
        "link_degree": {"counts": raw["link_degree"], "fractions": as_fractions(raw["link_degree"])},
        "canvas": raw["canvas"],
        "pack_offer_indexes": raw["pack_offer_indexes"],
        "pack_select_count": raw["pack_select_count"],
        "enemy_sets": raw["enemy_sets"],
        "pack_grades": raw["pack_grades"],
    }

    # A metric below its sample floor is recorded but explicitly not allowed to gate.
    totals = {
        "dice": sum(raw["dice"].values()),
        "rooms_per_section": raw["maps"],
        "room_type": sum(sum(c.values()) for c in raw["room_type"].values()),
        "link_degree": sum(raw["link_degree"].values()),
        "pack_offer": sum(raw["pack_offer_indexes"].values()),
        "pack_select": sum(raw["pack_select_count"].values()),
        "canvas": raw["maps"],
    }
    for name, floor in MIN_SAMPLES.items():
        have = totals.get(name, 0)
        calibration["confidence"][name] = {
            "samples": have,
            "floor": floor,
            "gating": have >= floor,
        }

    os.makedirs(os.path.dirname(args.out), exist_ok=True)
    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(calibration, handle, ensure_ascii=False, indent=2, sort_keys=False)
        handle.write("\n")

    print("runs={} maps={} builds={}".format(raw["runs_with_limto"], raw["maps"], raw["builds"]))
    print("dice n={} fractions={}".format(totals["dice"], dice_fractions))
    print("wrote {}".format(args.out))
    for name, info in calibration["confidence"].items():
        print("  {:<18} samples={:<7} {}".format(name, info["samples"], "gating" if info["gating"] else "record-only"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
