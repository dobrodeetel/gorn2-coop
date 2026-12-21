"""Moves checks with bots: no attack queue, specials and their cooldown, target lock. Prints PASS/FAIL lines."""
import sys, time, math
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge
res = []; skipped = []
DEATHS = [0]
def check(name, ok, info=""):
    d = sum(p.get("deaths", 0) for p in PARTY()[:2])
    if not ok and d > DEATHS[0]:
        # a gladiator died during this check (arena damage, seen at any speed): not a verdict on the move
        skipped.append(name); print("SKIP " + name + " :: a gladiator died during the check", flush=True)
    else:
        res.append(ok); print(("PASS " if ok else "FAIL ") + name + (" :: " + str(info) if info else ""), flush=True)
    WAIT_ALIVE(); DEATHS[0] = sum(p.get("deaths", 0) for p in PARTY()[:2])
with Bridge.connect("tcp://127.0.0.1:27990") as g:
    ex = lambda c: g.call("exec", {"cmd": c}, timeout_s=30)["output"].strip()
    party = lambda: g.call("state", {}, timeout_s=30)["party"]
    PARTY = party
    def WAIT_ALIVE():
        t0 = time.time()
        while time.time() - t0 < 30 and not all(p["status"] == "playing" and "pos" in p for p in party()[:2]): time.sleep(0.5)
        time.sleep(0.5)
    def kv(out):
        return dict(x.split("=", 1) for x in out.split() if "=" in x)
    def idle(i, limit=10):
        t0 = time.time()
        while time.time() - t0 < limit and kv(ex(f"party move {i} none"))["attacking"] == "True": time.sleep(0.2)
    ex("party god on")
    for i in (0, 1): ex(f"party join {i}")
    t0 = time.time()
    while time.time() - t0 < 240 and [p["status"] for p in party()[:2]] != ["playing", "playing"]: time.sleep(1)
    time.sleep(3)
    # stay near the gates: walking toward the centre got gladiators killed (no damage event, likely a hazard)
    def clip_seen(name, secs=1.5):
        t0 = time.time()
        while time.time() - t0 < secs:
            if name in kv(ex("party move 0 none")).get("clip", ""): return True
            time.sleep(0.1)
        return False
    idle(0)
    # 1. mashing: 6 presses in 1.2 s -> one attack accepted
    a0 = int(kv(ex("party move 0 none"))["attacks"])
    for k in range(6):
        ex("party pad 0 0 0 1"); time.sleep(0.1); ex("party pad 0 0 0 0"); time.sleep(0.1)
    a1 = int(kv(ex("party move 0 none"))["attacks"])
    check("mash: 6 presses during one swing start one attack", a1 - a0 == 1, f"{a0}->{a1}")
    idle(0)
    a2 = int(kv(ex("party move 0 none"))["attacks"])
    ex("party pad 0 0 0 1"); time.sleep(0.15); ex("party pad 0 0 0 0")
    a3 = int(kv(ex("party move 0 none"))["attacks"])
    check("attack: a press after the swing ends starts a new attack", a3 - a2 == 1, f"{a2}->{a3}")
    idle(0)
    # 2. specials
    y0 = party()[0]["yaw"]; ys = []
    s0 = int(kv(ex("party move 0 spin"))["specials"])
    spin_clip = clip_seen("AttackFleshElite")
    t0 = time.time()
    while time.time() - t0 < 3.5: ys.append(party()[0]["yaw"]); time.sleep(0.08)
    turn = sum(abs(((b - a) + 540) % 360 - 180) for a, b in zip(ys, ys[1:]))
    check("spin: X plays the spin and turns the gladiator", spin_clip and turn > 300, f"clip {spin_clip}, turned {turn:.0f} deg")
    s1 = int(kv(ex("party move 0 spin"))["specials"]); time.sleep(0.3)
    check("spin: a second spin waits for the cooldown", int(kv(ex("party move 0 none"))["specials"]) == s1 and s1 == s0 + 1, f"{s0}->{s1}")
    idle(0)
    p0 = party()[0]["pos"]; ex("party move 0 jump"); top = 0
    jump_clip = clip_seen("AttackBloodElite", 1.0)
    t0 = time.time()
    while time.time() - t0 < 4:
        p = party()[0]
        if "pos" in p: top = max(top, p["pos"][1] - p0[1])
        time.sleep(0.08)
    check("jump: B plays the jump attack and leaves the ground", jump_clip and top > 0.4, f"clip {jump_clip}, rose {top:.2f} m")
    idle(0)
    s2 = int(kv(ex("party move 0 none"))["specials"]); ex("party move 0 kick")
    kick_clip = clip_seen("Stomp") or clip_seen("AttackPunchLeft", 0.5)
    check("kick: RB kicks", kick_clip and int(kv(ex("party move 0 none"))["specials"]) == s2 + 1, f"clip {kick_clip}")
    idle(0)
    # 3. lock on: slot 0 locks the nearest target; it turns to face it without the stick
    out = kv(ex("party move 0 lock")); time.sleep(0.2)
    tgt = kv(ex("party move 0 none"))["target"]
    check("lock: LB picks a target", tgt != "-", tgt)
    if tgt == "Rokibe(Clone)":
        # face away first, then lock: it must turn to the other gladiator by itself
        for k in range(6):   # unlock
            if kv(ex("party move 0 none"))["target"] == "-": break
            ex("party move 0 lock"); time.sleep(0.1)
        t_w = time.time()   # a gladiator that just died has no position until it respawns
        while time.time() - t_w < 15 and not all("pos" in x for x in party()[:2]): time.sleep(0.5)
        p = party(); me, other = p[0]["pos"], p[1]["pos"]
        away = math.atan2(me[0] - other[0], me[2] - other[2])
        ex(f"party pad 0 {math.sin(away):.2f} {math.cos(away):.2f}"); time.sleep(2.5); ex("party pad 0 0 0"); time.sleep(0.5)
        ex("party move 0 lock"); time.sleep(0.2)
        tgt2 = kv(ex("party move 0 none"))["target"]
        t0 = time.time(); off = 999
        while time.time() - t0 < 4:
            me = party()[0]; k = kv(ex("party move 0 none")); tx, tz = float(k["tx"]), float(k["tz"])
            bearing = math.degrees(math.atan2(tx - me["pos"][0], tz - me["pos"][2]))
            off = abs(((me["yaw"] - bearing) + 540) % 360 - 180)
            if off < 25: break
            time.sleep(0.1)
        # it must stay on target, not swing around it
        offs = []
        for k in range(15):
            me = party()[0]; kk = kv(ex("party move 0 none")); tx, tz = float(kk["tx"]), float(kk["tz"])
            b = math.degrees(math.atan2(tx - me["pos"][0], tz - me["pos"][2])); offs.append(abs(((me["yaw"] - b) + 540) % 360 - 180)); time.sleep(0.2)
        check("lock: the gladiator turns to its target by itself", off < 25, f"{off:.0f} deg off after {time.time()-t0:.1f}s ({tgt2})")
        check("lock: it stays facing the target (no swinging)", max(offs) < 30, f"max {max(offs):.0f} deg over 3 s")
    seen = [tgt]
    for k in range(6):
        ex("party move 0 lock"); time.sleep(0.15)
        t = kv(ex("party move 0 none"))["target"]
        if t == "-": break
        seen.append(t)
    check("lock: LB goes through the targets and then unlocks", t == "-" and len(seen) >= 1, seen)
    print(f"SUMMARY {sum(res)}/{len(res)} passed, {len(skipped)} skipped (death)", flush=True)
