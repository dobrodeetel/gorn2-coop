"""Bot test for GORN 2 party mode: virtual gamepads drive gladiators in a real game copy.

Run after tools/arena.sh <SceneKey> with SALUTE=0. Prints one line per check and a summary.
"""
import json, math, sys, time
import os
# bridge client from coop-anything (tools/bridge); set COOP_ANYTHING if this repo is not inside it at local/gorn2-coop
sys.path.insert(0, os.path.join(os.environ.get("COOP_ANYTHING") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."), "tools", "bridge"))
from bridge_client import Bridge

EP = "tcp://127.0.0.1:27990"
results = []

def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + (" :: " + detail if detail else ""), flush=True)

def ex(g, cmd):
    r = g.call("exec", {"cmd": cmd}, timeout_s=60)
    if not r.get("ok"):
        raise RuntimeError(cmd + " -> " + r.get("output", ""))
    return r.get("output", "")

def party(g):
    return g.call("state", {}, timeout_s=60)["party"]

def wait(g, pred, timeout, step=1.0):
    end = time.time() + timeout
    last = None
    while time.time() < end:
        last = g.call("state", {}, timeout_s=60)
        if pred(last):
            return last
        time.sleep(step)
    return None

def pos(slot):
    p = slot.get("pos")
    return None if p is None else (p[0], p[2])

def drive(g, slot, x, y, seconds, attack=False):
    ex(g, f"party pad {slot} {x} {y} {1 if attack else 0}")
    time.sleep(seconds)
    ex(g, f"party pad {slot} 0 0 0")

def main():
    scene2 = sys.argv[1] if len(sys.argv) > 1 else "BloodArenaCustom"
    t0 = time.time()
    with Bridge.connect(EP, wait_s=60) as g:
        ver = g.call("version", {}, timeout_s=10)
        st0 = g.call("state", {}, timeout_s=30)
        print("version", json.dumps(ver), "scene", st0["active"], flush=True)
        ex(g, "party god on")
        # Players fight each other: the game's free-for-all on (custom game menu), so each slot gets its own team.
        ex(g, "party gv CustomGameSetFreeForAll 1"); ex(g, "party gv FreeForAll 1")

        # 1. three gamepad players join and each gets a gladiator
        for i in range(3):
            ex(g, f"party join {i}")
        st = wait(g, lambda s: all(p["status"] == "playing" for p in s["party"][:3]), 900, 2)
        check("join: 3 slots playing", st is not None, json.dumps([p["status"] for p in (st or g.call("state", {}))["party"][:3]]))
        if st is None:
            return finish(t0)
        teams = [p.get("gameTeam") for p in st["party"][:3]]
        check("teams: each slot on its own team", len(set(teams)) == 3 and None not in teams, str(teams))
        print("spawn time %.0fs" % (time.time() - t0), flush=True)
        time.sleep(15)
        ps = party(g)
        check("gate: gladiators survive 15 s in the gates", all(p["deaths"] == 0 for p in ps[:3]),
              json.dumps([(p["deaths"], p.get("gateKillsBlocked")) for p in ps[:3]]))

        # 2. movement: stick toward the arena centre, then sideways; the gladiator goes that way
        a = pos(party(g)[0])
        d = math.hypot(*a) or 1
        ux, uz = -a[0] / d, -a[1] / d
        drive(g, 0, ux, uz, 4)
        b = pos(party(g)[0])
        along = (b[0] - a[0]) * ux + (b[1] - a[1]) * uz
        check("move: stick toward centre moves toward centre", along > 0.8, f"{along:.2f} m from {a} to {b}")
        px, pz = -uz, ux
        drive(g, 0, px, pz, 4)
        c = pos(party(g)[0])
        side = (c[0] - b[0]) * px + (c[1] - b[1]) * pz
        check("move: stick sideways moves sideways", side > 0.8, f"{side:.2f} m")
        idle = pos(party(g)[1])
        time.sleep(3)
        idle2 = pos(party(g)[1])
        still = math.dist(idle, idle2)
        check("move: no stick, no walking (AI is off)", still < 0.5, f"moved {still:.2f}")

        # 3. attack button fires the attack trigger: one attack per press once the previous swing is over
        # (0.8.0: presses during a swing are dropped, so wait for the swing to end between presses)
        before = party(g)[0]["attacks"]
        for _ in range(3):
            t0 = time.time()
            while time.time() - t0 < 8 and "attacking=True" in ex(g, "party move 0 none"): time.sleep(0.2)
            ex(g, "party pad 0 0 0 1"); time.sleep(0.3); ex(g, "party pad 0 0 0 0"); time.sleep(0.5)
        after = party(g)[0]["attacks"]
        check("attack: button presses reach the trigger", after - before == 3, f"{before}->{after}")

        # 4. free-for-all: slot 1 walks to slot 0, releases the stick and swings (aim assist turns it)
        killed = False
        swings = 0
        base = party(g)
        v0, a0 = base[0]["deaths"], base[1]["deaths"]
        end = time.time() + 120
        while time.time() < end:
            ps = party(g)
            if ps[0]["deaths"] > v0:
                killed = True
                break
            p0, p1 = pos(ps[0]), pos(ps[1])
            if p0 is None or p1 is None or ps[0]["status"] != "playing" or ps[1]["status"] != "playing":
                time.sleep(1); continue
            vx, vz = p0[0] - p1[0], p0[1] - p1[1]
            d = math.hypot(vx, vz) or 1
            if d > 1.9:
                ex(g, f"party pad 1 {vx/d:.2f} {vz/d:.2f} 0"); time.sleep(0.3)
            else:
                ex(g, "party pad 1 0 0 1"); time.sleep(0.25); ex(g, "party pad 1 0 0 0"); time.sleep(1.0); swings += 1
        ex(g, "party pad 1 0 0 0")
        ps = party(g)
        check("ffa: a gamepad gladiator kills another", killed and swings > 0 and ps[1]["deaths"] == a0,
              f"swings={swings} victim deaths {v0}->{ps[0]['deaths']} attacker deaths {a0}->{ps[1]['deaths']}")

        # 5. respawn: a killed slot comes back
        ex(g, "party kill 2")
        st = wait(g, lambda s: s["party"][2]["deaths"] >= 1, 20)
        check("respawn: death is counted", st is not None)
        st = wait(g, lambda s: s["party"][2]["spawns"] >= 2 and s["party"][2]["status"] == "playing", 120, 2)
        check("respawn: slot 2 plays again", st is not None, json.dumps(party(g)[2]))

        # 6. scene change: slots come back in the next arena
        ex(g, f'get T:Il2CppCortopia.Scripts.Core.SceneLoadManager.Instance.LoadSceneWithTransition("{scene2}", T:UnityEngine.Color.black, 0.2f, 0)')
        st = wait(g, lambda s: s["active"] == scene2, 240, 2)
        check("scene: next arena loaded", st is not None)
        st = wait(g, lambda s: s["active"] == scene2 and all(p["status"] == "playing" for p in s["party"][:3]), 900, 3)
        check("scene: 3 slots playing in the next arena", st is not None, json.dumps([p["status"] for p in party(g)[:3]]))
    finish(t0)

def finish(t0):
    n = sum(1 for r in results if r[1])
    print(f"SUMMARY {n}/{len(results)} passed in {time.time()-t0:.0f}s", flush=True)
    sys.exit(0 if n == len(results) and results else 1)

if __name__ == "__main__":
    main()
