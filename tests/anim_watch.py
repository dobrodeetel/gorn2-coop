"""Fire an animator action on slot 0 and print the layer clips every 0.1 s for N seconds.
usage: anim_watch.py "<party command>" [seconds]"""
import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
cmd = sys.argv[1]; secs = float(sys.argv[2]) if len(sys.argv) > 2 else 4
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    for c in cmd.split(";"): print(">", c, ex(c))
    t0 = time.time(); last = None
    while time.time() - t0 < secs:
        o = ex("party anim 0")
        L = [l for l in o.splitlines() if l.startswith("L") and "clips=" in l and not l.endswith("clips=") and "Lipsync" not in l]
        cur = " | ".join(l.split(" ",2)[1] + ":" + l.split("clips=")[1] for l in L)
        if cur != last: print(f"{time.time()-t0:4.1f}s {cur}"); last = cur
        time.sleep(0.1)
