"""For each trigger x AttackType: wait until no attack plays, fire, record the attack clip that starts."""
import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
trigs = sys.argv[1].split(",") ; types = [int(x) for x in sys.argv[2].split(",")]
extra = sys.argv[3].split(";") if len(sys.argv) > 3 and sys.argv[3] else []
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    def attacking():
        o = ex("party anim 0")
        return [l.split(" ",2)[1] + ":" + l.split("clips=")[1] for l in o.splitlines()
                if l.startswith("L") and "Override" in l and not l.endswith("clips=") and "Lipsync" not in l and "Blink" not in l and "Expression" not in l]
    for tr in trigs:
        for t in types:
            t0 = time.time()
            while attacking() and time.time() - t0 < 8: time.sleep(0.2)
            for c in extra: ex(c)
            ex(f"party animset 0 int AttackType {t}"); ex(f"party animset 0 trig {tr}")
            seen = set(); t1 = time.time()
            while time.time() - t1 < 1.5:
                for a in attacking(): seen.add(a)
                time.sleep(0.1)
            ex(f"party animset 0 reset {tr}")
            print(f"{tr} type={t}: {sorted(seen)}", flush=True)
