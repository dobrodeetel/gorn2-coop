"""Turn rate, run speed and stopping slide of bot slot 0, walking back and forth through the arena centre.
usage: agility.py "Var=val,..." ...   (prints per config)"""
import sys, time, math
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    st = lambda: g.call("state", {}, timeout_s=30)["party"][0]
    def yawdiff(a, b): return abs(((a - b) + 540) % 360 - 180)
    for cfg in sys.argv[1:]:
        for kv in filter(None, cfg.split(",")):
            k, v = kv.split("="); ex(f"party vars 0 {k} {v}")
        rates, runs, slides = [], [], []
        for rep in range(4):
            p = st(); x, z = p["pos"][0], p["pos"][2]
            d = math.hypot(x, z)
            # toward the centre if far out, else outward away from the centre
            dx, dz = (-x / d, -z / d) if d > 4 else (x / max(d, .01), z / max(d, .01))
            if d <= 4 and d < 0.5: dx, dz = 1, 0
            want = math.degrees(math.atan2(dx, dz)); start = yawdiff(p["yaw"], want)
            ex(f"party pad 0 {dx:.2f} {dz:.2f}"); t0 = time.time()
            while time.time() - t0 < 6 and yawdiff(st()["yaw"], want) > 15: time.sleep(0.04)
            tt = time.time() - t0
            if start > 60: rates.append((start - 15) / tt)
            time.sleep(0.8); a = st()["pos"]; time.sleep(1.0); b = st()["pos"]
            runs.append(math.dist((a[0], a[2]), (b[0], b[2])))
            ex("party pad 0 0 0"); a = st()["pos"]; time.sleep(1.5); b = st()["pos"]
            slides.append(math.dist((a[0], a[2]), (b[0], b[2])))
            time.sleep(0.5)
        avg = lambda l: sum(l) / len(l) if l else float('nan')
        print(f"{cfg or 'default'}: turn {avg(rates):.0f} deg/s, run {avg(runs):.2f} m/s, slide {avg(slides):.2f} m  (slides {[round(s,2) for s in slides]})", flush=True)
