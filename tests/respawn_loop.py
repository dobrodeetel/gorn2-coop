"""Join N slots, then kill them in turn several times; print spawn/death events and statuses."""
import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
N = int(sys.argv[1]) if len(sys.argv) > 1 else 2
ROUNDS = int(sys.argv[2]) if len(sys.argv) > 2 else 3
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    def walk_out(i):
        # Walk out of the gate toward the arena centre, like a player does.
        p = g.call("state", {}, timeout_s=30)["party"][i].get("pos")
        if not p: return
        x, z = -p[0], -p[2]; d = max(0.01, (x * x + z * z) ** 0.5)
        ex(f"party pad {i} {x/d:.2f} {z/d:.2f}"); time.sleep(3); ex(f"party pad {i} 0 0")
    st = lambda: [p["status"] for p in g.call("state", {}, timeout_s=30)["party"][:N]]
    ex("party god on")
    for i in range(N): ex(f"party join {i}")
    t0 = time.time()
    while time.time() - t0 < 240 and st() != ["playing"] * N: time.sleep(1)
    print(f"{time.time()-t0:5.1f}s all playing: {st()}", flush=True)
    for i in range(N): walk_out(i)
    bad = 0
    for r in range(ROUNDS):
        for i in range(N):
            ex(f"party kill {i}"); t1 = time.time()
            while time.time() - t1 < 60 and st()[i] != "playing": time.sleep(0.5)
            if st()[i] == "playing": walk_out(i)
            s = st(); ok = s == ["playing"] * N
            bad += not ok
            print(f"round {r} slot {i}: back in {time.time()-t1-2:4.1f}s, statuses {s}", flush=True)
    print("RESULT", "ok" if bad == 0 else f"{bad} bad", flush=True)
