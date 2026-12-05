"""Full event trace of one capture run: request params + response state summary."""
import json
import os
import sys

ROOT = r"E:\desktop\work\LimbusDecompile\SeedOfMirror-server\.local\captures"


def main():
    run = sys.argv[1] if len(sys.argv) > 1 else sorted(
        d for d in os.listdir(ROOT) if os.path.isdir(os.path.join(ROOT, d))
    )[-1]
    p = os.path.join(ROOT, run, "events.jsonl")
    print("run:", run)
    for raw in open(p, "rb"):
        if b"LimtoChess" not in raw:
            continue
        try:
            ev = json.loads(raw.decode("utf-8", "replace"))
        except json.JSONDecodeError:
            continue
        kind = ev.get("kind")
        path = (ev.get("path") or "").replace("/api/", "")
        if kind == "request":
            prm = None
            try:
                prm = json.loads(ev.get("req_raw") or "{}").get("parameters")
            except json.JSONDecodeError:
                pass
            print("  REQ  %-34s %s" % (path, json.dumps(prm, ensure_ascii=False)[:160]))
        else:
            try:
                body = json.loads(ev.get("body_raw") or "{}")
            except json.JSONDecodeError:
                body = {}
            r = body.get("result") or {}
            st = r.get("state") or {}
            if not st:
                print("  RES  %-34s keys=%s" % (path, list(r.keys())))
                continue
            lr = st.get("lastRoll") or {}
            pend = st.get("pending") or {}
            line = (
                "  RES  %-34s seq=%s sec=%s st=%s cur=%s seed=%s cseed=%s roll=%s pend=%s"
                % (
                    path,
                    st.get("seq"),
                    st.get("section"),
                    st.get("status"),
                    st.get("currentRoomId"),
                    st.get("seed"),
                    st.get("clientSeed"),
                    lr.get("value"),
                    pend.get("kind"),
                )
            )
            print(line)


if __name__ == "__main__":
    main()
