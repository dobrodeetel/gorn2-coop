import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    for spec in sys.argv[1:]:
        trig, t = spec.split(":")
        time.sleep(5)
        ex(f"party animset 0 int AttackType {t}"); ex(f"party animset 0 trig {trig}")
        t0 = time.time(); ys=[]; hs=[]; ps=[]
        while time.time()-t0 < 4.5:
            p = g.call("state", {}, timeout_s=30)["party"][0]
            ys.append(p["yaw"]); ps.append(p["pos"])
            hs.append(float(ex("get go:Rokibe(Clone)/Controller.transform.position.y") or 0) if False else 0)
            time.sleep(0.1)
        turn = sum(((b-a+540)%360)-180 for a,b in zip(ys,ys[1:]))
        dist = ((ps[-1][0]-ps[0][0])**2+(ps[-1][2]-ps[0][2])**2)**.5
        maxy = max(p[1] for p in ps) - ps[0][1]
        print(f"{spec}: total turn {turn:.0f} deg, moved {dist:.1f} m, max rise {maxy:.2f} m", flush=True)
