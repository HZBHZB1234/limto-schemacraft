import json

BASE = r"E:\desktop\work\PortableLethe\server\src\OpenLethe.Resources\StaticData\static-data"


def load(rel):
    with open(BASE + "\\" + rel, encoding="utf-8") as fh:
        return json.load(fh)


main = load("schema-craft\\schema-craft.json")["list"][0]

for key in ("eventList", "temptationList", "rollPenaltyList", "sectionBossRewardList",
            "eliteRewardOptionList", "restOptionList", "battleRewardList",
            "sectionClearRewardList", "eliteEffectList", "finalBossList", "hardshipTable",
            "skipPenaltyList"):
    print("\n########## " + key)
    print(json.dumps(main.get(key), ensure_ascii=False, indent=1)[:6000])

print("\n########## map")
print(json.dumps(main.get("map"), ensure_ascii=False, indent=1)[:2000])
print("\n########## dice")
print(json.dumps(main.get("dice"), ensure_ascii=False))
print("\n########## pass")
print(json.dumps(main.get("pass"), ensure_ascii=False))
print("\n########## top-level keys")
print(sorted(main.keys()))

print("\n########## schema-craft-dials.json")
d = load("schema-craft-dials\\schema-craft-dials.json")
print(json.dumps(d, ensure_ascii=False, indent=1)[:6000])
