"""Spin N times with one bot and count its deaths (self-hits / falls during the spin). usage: spin_safety.py anim N"""
import sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
anim, n = sys.argv[1], int(sys.argv[2])
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    p0 = lambda: g.call("state", {}, timeout_s=30)["party"][0]
    ex("party god on"); ex("party join 0"); ex(f"party speed {anim} 2.5")
    t0 = time.time()
    while time.time() - t0 < 240 and p0()["status"] != "playing": time.sleep(1)
    time.sleep(3); d0 = p0()["deaths"]; deaths = []
    for k in range(n):
        while p0()["status"] != "playing": time.sleep(0.5)
        time.sleep(1); d = p0()["deaths"]; ts = time.time()
        ex("party move 0 spin")
        while time.time() - ts < 8:
            if p0()["deaths"] > d: deaths.append(round(time.time() - ts, 1)); break
            time.sleep(0.2)
        time.sleep(max(0, 4.5 - (time.time() - ts)))
    print(f"anim {anim}: {len(deaths)} deaths in {n} spins, seconds after spin: {deaths}", flush=True)
