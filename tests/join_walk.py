"""Join N bots at once; each walks out of its gate toward the centre as soon as it is playing (like a person does).
Prints deaths and whether everyone ends up playing."""
import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
N = int(sys.argv[1]) if len(sys.argv) > 1 else 4
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    party = lambda: g.call("state", {}, timeout_s=30)["party"][:N]
    ex("party god on")
    for i in range(N): ex(f"party join {i}")
    walking = {}; t0 = time.time()
    while time.time() - t0 < 150:
        ps = party()
        for i, p in enumerate(ps):
            if p["status"] == "playing" and p.get("pos") and i not in walking:
                x, z = -p["pos"][0], -p["pos"][2]; d = max(.01, (x*x + z*z) ** .5)
                ex(f"party pad {i} {x/d:.2f} {z/d:.2f}"); walking[i] = time.time()
            if i in walking and time.time() - walking[i] > 3: ex(f"party pad {i} 0 0")
            if p["status"] != "playing" and i in walking and time.time() - walking[i] > 3: del walking[i]
        if all(p["status"] == "playing" for p in ps) and len(walking) == N and time.time() - min(walking.values()) > 8: break
        time.sleep(0.3)
    ps = party()
    print(f"{time.time()-t0:.0f}s statuses {[p['status'] for p in ps]} deaths {[p['deaths'] for p in ps]}")
