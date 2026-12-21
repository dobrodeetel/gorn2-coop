"""Drive gladiator slot 0 to the VR player's head and swing; print the VR player's health as it changes."""
import sys, time, math
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
LIMIT = float(sys.argv[1]) if len(sys.argv) > 1 else 120
def ex(g, c): return g.call("exec", {"cmd": c}, timeout_s=20)["output"]
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    last = None; t0 = time.time(); scene = None; swings = 0
    while time.time() - t0 < LIMIT:
        st = g.call("state", {}, timeout_s=20); p = st["party"][0]
        hp = ex(g, "party vrhp").strip()
        dying = ex(g, "party gv PlayerInDyingMode").strip() + " " + ex(g, "party gv PlayerFadedToDead").strip()
        line = f"{hp} {dying} scene={st.get('active')} glad={p['status']}"
        if line != last: print(f"{time.time()-t0:5.1f}s {line} swings={swings}", flush=True); last = line
        head = ex(g, "get T:UnityEngine.Camera.main.transform.position").strip().strip('()').split(',')
        pos = p.get("pos")
        if "--fx" in sys.argv and "PlayerInDyingMode=True" in dying:
            print(f"{time.time()-t0:5.1f}s fx {ex(g, 'party fx').strip()}", flush=True)
        if "--once" in sys.argv and "PlayerInDyingMode=True" in dying:
            ex(g, "party pad 0 0 0"); time.sleep(0.3); continue
        if pos and p["status"] == "playing":
            dx, dz = float(head[0]) - pos[0], float(head[2]) - pos[2]; d = math.hypot(dx, dz)
            if d > 1.5: ex(g, f"party pad 0 {dx/d:.2f} {dz/d:.2f}")
            else: ex(g, "party pad 0 0 0 1"); time.sleep(0.15); ex(g, "party pad 0 0 0"); swings += 1
        time.sleep(0.3)
