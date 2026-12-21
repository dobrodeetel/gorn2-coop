using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GornCoop;

/// Which gamepads take part. Tools like DS4Windows show one PlayStation gamepad twice: as itself and as a virtual
/// Xbox gamepad (seen on the owner's PC: two "Xbox Controller" and one "Wireless Controller" for two real gamepads).
/// Both copies press the same buttons at the same moment, so a pair that does that several times in a row is one
/// gamepad: the Xbox copy stays, the other is not used. The screens menu can also switch any gamepad off by hand.
public static class Pads
{
    public static MelonLoader.MelonPreferences_Entry<string> IgnoredSetting;

    public static void LoadSettings(MelonLoader.MelonPreferences_Category cat)
    {
        IgnoredSetting = cat.CreateEntry("IgnoredPads", "", description: "Gamepads that do not play (layout|name, separated by ';'); set from the screens menu or found as twins of another gamepad");
    }

    static HashSet<string> Set() => new((IgnoredSetting?.Value ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
    public static string Key(Gamepad g) => g.layout + "|" + g.displayName;
    static HashSet<string> _cache; static string _cacheOf;
    public static bool Ignored(Gamepad g)
    {
        if (IgnoredSetting == null || g == null) return false;
        if (_cacheOf != IgnoredSetting.Value) { _cache = Set(); _cacheOf = IgnoredSetting.Value; }
        return _cache.Contains(Key(g));
    }

    public static void SetIgnored(Gamepad g, bool on, string why)
    {
        var set = Set();
        if (on ? !set.Add(Key(g)) : !set.Remove(Key(g))) return;
        IgnoredSetting.Value = string.Join(";", set);
        MelonLoader.MelonPreferences.Save();
        Mod.I.LoggerInstance.Msg($"pads: {Key(g)} {(on ? "not used" : "used again")} ({why})");
    }

    public static List<Gamepad> All()
    {
        var l = new List<Gamepad>();
        foreach (var g in Gamepad.all) if (g != null && g.added) l.Add(g);
        l.Sort((a, b) => a.deviceId.CompareTo(b.deviceId));
        return l;
    }

    // ---------- twin detection ----------
    static readonly Dictionary<int, int> LastMask = new();
    static readonly List<(int id, float t)> Edges = new();
    static readonly Dictionary<(int, int), int> Together = new();
    public static readonly Dictionary<int, int> TwinOf = new();
    static readonly List<(int id, float t)> _judged = new();

    static int Mask(Gamepad g)
    {
        int m = 0, i = 0;
        void B(bool p) { if (p) m |= 1 << i; i++; }
        B(g.buttonSouth.isPressed); B(g.buttonEast.isPressed); B(g.buttonWest.isPressed); B(g.buttonNorth.isPressed);
        B(g.leftShoulder.isPressed); B(g.rightShoulder.isPressed); B(g.startButton.isPressed); B(g.selectButton.isPressed);
        B(g.dpad.up.isPressed); B(g.dpad.down.isPressed); B(g.dpad.left.isPressed); B(g.dpad.right.isPressed);
        B(g.leftStickButton.isPressed); B(g.rightStickButton.isPressed); B(g.leftTrigger.isPressed); B(g.rightTrigger.isPressed);
        return m;
    }

    public static void Watch()
    {
        var pads = All();
        if (pads.Count < 2) return;
        var masks = new List<(int, int)>();
        foreach (var g in pads) { try { masks.Add((g.deviceId, Mask(g))); } catch { } }
        foreach (var (a, b) in Feed(masks, Time.unscaledTime))
        {
            var ga = pads.FirstOrDefault(p => p.deviceId == a); var gb = pads.FirstOrDefault(p => p.deviceId == b);
            if (ga != null && gb != null) Twins(ga, gb);
        }
    }

    /// One frame of button masks per gamepad id; returns pairs found to be one gamepad seen twice.
    public static List<(int, int)> Feed(List<(int id, int mask)> pads, float now)
    {
        var found = new List<(int, int)>();
        foreach (var (id, m) in pads)
        {
            LastMask.TryGetValue(id, out var old);
            LastMask[id] = m;
            if ((m & ~old) != 0) Edges.Add((id, now));
        }
        // Judge each press once the other gamepads had 0.2 s to show the same press.
        while (Edges.Count > 0 && now - Edges[0].t > 0.2f)
        {
            var e = Edges[0]; Edges.RemoveAt(0);
            foreach (var (oid, _) in pads)
            {
                if (oid == e.id) continue;
                var key = e.id < oid ? (e.id, oid) : (oid, e.id);
                bool same = Edges.Any(x => x.id == oid && Mathf.Abs(x.t - e.t) < 0.12f) || _judged.Any(x => x.id == oid && Mathf.Abs(x.t - e.t) < 0.12f);
                Together.TryGetValue(key, out var n);
                Together[key] = same ? n + 1 : 0;
                if (same && n + 1 == 6) found.Add(key);
            }
            _judged.Add(e);
            _judged.RemoveAll(x => now - x.t > 1f);
        }
        return found;
    }

    /// Bridge self-test of the twin finder with made-up presses: pads 1 and 2 are one gamepad, 3 is someone else.
    public static string SelfTest()
    {
        LastMask.Clear(); Edges.Clear(); _judged.Clear(); Together.Clear();
        var hits = new List<(int, int)>();
        float t = 1000f;
        void Frame(int m1, int m2, int m3) { hits.AddRange(Feed(new List<(int, int)> { (101, m1), (102, m2), (103, m3) }, t)); t += 1f / 60f; }
        void Idle(int frames) { for (int k = 0; k < frames; k++) Frame(0, 0, 0); }
        // 1+2 together, then one frame late, then together again; 3 presses alone and once together with 1+2.
        for (int r = 0; r < 4; r++)
        {
            Frame(1, 0, 0); Frame(1, 1, 0); Idle(30);        // twin, one frame late
            Frame(0, 0, 4); Idle(30);                       // someone else alone
            if (r == 1) { Frame(2, 2, 2); Idle(30); }       // all three at once (a coincidence)
        }
        Idle(30);
        var res = string.Join(",", hits.Select(h => h.Item1 + "-" + h.Item2));
        LastMask.Clear(); Edges.Clear(); _judged.Clear(); Together.Clear();
        return res == "101-102" ? "PASS twins found: " + res : "FAIL twins found: [" + res + "]";
    }

    static void Twins(Gamepad a, Gamepad b)
    {
        if (Ignored(a) || Ignored(b)) return;
        // Keep the Xbox (XInput) copy: it is the one Steam Input and DS4Windows hand to games.
        bool ax = a.layout.Contains("XInput"), bx = b.layout.Contains("XInput");
        var drop = ax && !bx ? b : bx && !ax ? a : (a.deviceId > b.deviceId ? a : b);
        var keep = drop == a ? b : a;
        if (Key(drop) == Key(keep)) return;   // two of the same kind: cannot tell them apart by name, leave both
        TwinOf[drop.deviceId] = keep.deviceId;
        SetIgnored(drop, true, $"presses the same buttons as {keep.displayName} #{keep.deviceId}: one gamepad seen twice");
    }

    public static string Report()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var g in All()) sb.Append($"#{g.deviceId} {g.layout} \"{g.displayName}\" ignored={Ignored(g)}\n");
        foreach (var kv in Together) sb.Append($"pair {kv.Key.Item1}-{kv.Key.Item2}: {kv.Value} presses together\n");
        return sb.ToString();
    }
}
