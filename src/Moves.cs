using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Il2CppCortopia.Scripts.ReactiveComponents;

namespace GornCoop;

/// What a player gladiator can do beyond walking: the main attack without a queue, the arena gladiators' special
/// moves (found in their animator: AttackFullBody + AttackType 6 = spin, 7 = jump attack, 12 = stomp kick), a
/// faster body, and locking onto a target.
public static class Moves
{
    public enum Kind { Spin, Jump, Kick }
    static readonly int[] TypeOf = { 6, 7, 12 };
    public static readonly string[] KindNames = { "юла", "прыжок", "пинок" };

    public static MelonLoader.MelonPreferences_Entry<float> SpinCooldown, JumpCooldown, KickCooldown;

    public static void LoadSettings(MelonLoader.MelonPreferences_Category cat)
    {
        SpinCooldown = cat.CreateEntry("SpinCooldown", 4f, description: "Seconds between two spin attacks (X / square)");
        JumpCooldown = cat.CreateEntry("JumpCooldown", 6f, description: "Seconds between two jump attacks (B / circle)");
        KickCooldown = cat.CreateEntry("KickCooldown", 1.5f, description: "Seconds between two kicks (RB / R1)");
    }

    static Animator Anim(PartyMode.Slot s)
    {
        if (s.Anim == null && s.Root != null) s.Anim = s.Root.transform.Find("Controller")?.GetComponent<Animator>();
        return s.Anim;
    }

    static int _upper = -1, _full = -1;
    /// An attack animation is playing. The upper body layer also holds idle poses (IdleBoxing, IdleShield, ...), so
    /// look at the clip names: Attack* and Stomp are attacks.
    public static bool Attacking(PartyMode.Slot s)
    {
        var an = Anim(s);
        if (an == null) return false;
        try
        {
            if (_upper < 0) { _upper = an.GetLayerIndex("UpperBodyOverride"); _full = an.GetLayerIndex("FullBodyOverride"); }
            foreach (int l in new[] { _upper, _full })
            {
                if (l < 0) continue;
                foreach (var c in an.GetCurrentAnimatorClipInfo(l)) if (IsAttack(c)) return true;
                if (an.IsInTransition(l)) foreach (var c in an.GetNextAnimatorClipInfo(l)) if (IsAttack(c)) return true;
            }
        }
        catch { }
        return false;
    }
    static bool IsAttack(AnimatorClipInfo c)
    {
        var n = c.clip != null ? c.clip.name : "";
        return n.StartsWith("Attack") || n == "Stomp";
    }

    /// Main attack: one press = one attack, and no press is kept for later. The game's attack counter is a queue
    /// read by the gladiator's AI a moment later, so after a press nothing more is sent until that attack has started
    /// and finished (0.7.0 and before: mashing the button queued several attacks that played one after another).
    public static bool Attack(PartyMode.Slot s)
    {
        if (s.AttackTrigger == null || Busy(s)) return false;
        s.AttackTrigger.IncreaseCounter();
        s.LastAttackAt = Time.time;
        s.PendingSince = Time.time; s.PendingStarted = false;
        s.Attacks++;
        return true;
    }

    /// An attack is playing, or one was asked for and has not finished yet.
    public static bool Busy(PartyMode.Slot s)
    {
        bool now = Attacking(s);
        if (s.PendingSince > 0f)
        {
            if (now) s.PendingStarted = true;
            else if (s.PendingStarted || Time.time - s.PendingSince > 1.5f) s.PendingSince = 0f;   // done (or never came)
        }
        return now || s.PendingSince > 0f;
    }

    /// Log which clip a special move really started (the attack numbers may depend on the weapon).
    public static void LogClip(PartyMode.Slot s)
    {
        if (s.CheckClipAt <= 0f || Time.time < s.CheckClipAt) return;
        s.CheckClipAt = 0f;
        var an = Anim(s);
        if (an == null) return;
        try
        {
            string Names(int l) => l < 0 ? "" : string.Join(",", an.GetCurrentAnimatorClipInfo(l).Select(c => c.clip != null ? c.clip.name : "?")) + (an.IsInTransition(l) ? "->" + string.Join(",", an.GetNextAnimatorClipInfo(l).Select(c => c.clip != null ? c.clip.name : "?")) : "");
            Mod.I.LoggerInstance.Msg($"moves: player {s.Index + 1} playing full=[{Names(_full)}] upper=[{Names(_upper)}] twoHanded={an.GetBool("TwoHanded")} shield={an.GetBool("Shield")} boxing={an.GetBool("Boxing")} type={an.GetInteger("AttackType")}");
        }
        catch { }
    }

    /// "X юла · B прыжок 3 · RB пинок · LB цель" — a number = seconds until the move is ready again.
    public static string HudLine(PartyMode.Slot s)
    {
        string M(string key, Kind k) { float c = CooldownLeft(s, k); return key + " " + KindNames[(int)k] + (c > 0f ? " " + Mathf.CeilToInt(c) : ""); }
        return M("X", Kind.Spin) + " · " + M("B", Kind.Jump) + " · " + M("RB", Kind.Kick) + " · LB " + (s.Target != null ? "цель ✔" : "цель");
    }

    /// Clip names now playing on the full body layer (for the bot tests).
    public static string FullClips(PartyMode.Slot s)
    {
        var an = Anim(s);
        if (an == null || _full < 0) return "";
        try { return string.Join(",", an.GetCurrentAnimatorClipInfo(_full).Select(c => c.clip != null ? c.clip.name : "?")); } catch { return ""; }
    }

    public static float CooldownLeft(PartyMode.Slot s, Kind k)
    {
        float cd = k switch { Kind.Spin => SpinCooldown.Value, Kind.Jump => JumpCooldown.Value, _ => KickCooldown.Value };
        return Mathf.Max(0f, s.SpecialAt[(int)k] + cd - Time.time);
    }

    public static bool Special(PartyMode.Slot s, Kind k)
    {
        var an = Anim(s);
        if (an == null || Busy(s) || CooldownLeft(s, k) > 0f) return false;
        if (k != Kind.Kick)
        {
            s.SpecialAt[(int)k] = Time.time; s.SpeedDirty = true; ApplySpeed(s, s.Vars);
            try { an.SetFloat("AnimationSpeed", 1f); } catch { }
        }
        try
        {
            an.SetInteger("AttackType", TypeOf[(int)k]);
            an.SetTrigger("AttackFullBody");
        }
        catch { return false; }
        s.SpecialAt[(int)k] = Time.time;
        s.SpeedDirty = true;
        ApplySpeed(s, s.Vars);
        s.PendingSince = Time.time; s.PendingStarted = false;
        s.LastAttackAt = Time.time;
        s.Specials++;
        Mod.I.LoggerInstance.Msg($"moves: player {s.Index + 1} {KindNames[(int)k]}");
        s.CheckClipAt = Time.time + 0.35f;
        return true;
    }

    /// Faster body: the gladiator's AnimationSpeed variable scales walking, running and attacks.
    public static void ApplySpeed(PartyMode.Slot s, Transform vars)
    {
        if (Time.time < s.NextSpeedCheck && !s.SpeedDirty) return;
        s.SpeedDirty = false;
        s.NextSpeedCheck = Time.time + 0.5f;
        try
        {
            s.AnimSpeedVar ??= vars?.Find("AnimationSpeed")?.GetComponent<ReactiveSourceFloat>();
            if (s.AnimSpeedVar == null) return;
            float want = Mathf.Clamp(PartyMode.Settings.AnimSpeed.Value, 0.5f, 3f);
            // Spin and jump at normal speed: sped up, the spin throws the gladiator so hard that it dies from the
            // landing (bot test on Blood: 3 deaths in 8 spins at 1.4, 0 in 8 at 1.0, each 90 damage on Spine1).
            float since = Time.time - Mathf.Max(s.SpecialAt[(int)Kind.Spin], s.SpecialAt[(int)Kind.Jump]);
            if (since < 7f) want = Mathf.Min(want, 1f);
            if (Mathf.Abs(s.AnimSpeedVar.Value.Value - want) > 0.01f) s.AnimSpeedVar.Set(want);
        }
        catch { }
    }

    // ---------- target lock ----------

    /// Candidates: other player gladiators, arena gladiators that fight this player, the headset player.
    public static List<Transform> Targets(PartyMode.Slot s, float range)
    {
        var l = new List<(Transform t, float d)>();
        var me = s.Facing.position;
        void Add(Transform t)
        {
            var d = t.position - me; d.y = 0;
            if (d.magnitude <= range) l.Add((t, d.magnitude));
        }
        foreach (var o in PartyMode.Slots)
            if (o != s && o.Root != null && o.Facing != null && o.Life != null && o.Life.IsAliveNonReactive) Add(o.Facing);
        bool ffa = PartyMode.FreeForAll();
        foreach (var tm in UnityEngine.Object.FindObjectsOfType<Il2CppCortopia.Scripts.Gameplay.TeamMember>())
        {
            var go = tm.gameObject;
            if (go.Pointer == s.Root.Pointer || PartyMode.Slots.Any(o => o.Root != null && o.Root.Pointer == go.Pointer)) continue;
            if (!go.name.StartsWith("Rokibe")) continue;
            var life = tm.GetComponent<Il2CppCortopia.Scripts.Gameplay.Life>();
            if (life != null && !life.IsAliveNonReactive) continue;
            if (!ffa) { try { if (tm.Team.Value == s.Team) continue; } catch { } }   // same team: not an enemy
            var c = tm.transform.Find("Controller");
            Add(c != null ? c : tm.transform);
        }
        // The headset camera by path: Camera.main can be one of the split-screen cameras, which made LB
        // find a different "head" each press and never unlock.
        var head = GameObject.Find("Player(Clone)/XR Origin/Rotation/Camera Offset/Main Camera");
        if (head != null) Add(head.transform);
        return l.OrderBy(x => x.d).Select(x => x.t).ToList();
    }

    /// LB: lock onto the nearest target; again: the next one; after the last: unlock.
    public static void NextTarget(PartyMode.Slot s)
    {
        var all = Targets(s, 25f);
        if (all.Count == 0) { s.Target = null; return; }
        int i = 0;
        if (s.Target != null)
        {
            int at = all.FindIndex(t => t.Pointer == s.Target.Pointer);
            i = at < 0 ? all.Count : at + 1;   // current target no longer listed: unlock rather than start over
        }
        s.Target = i >= all.Count ? null : all[i];
        Mod.I.LoggerInstance.Msg($"moves: player {s.Index + 1} target {(s.Target != null ? s.Target.root.name : "off")}");
    }

    /// Drop a target that died, vanished or got too far.
    public static void CheckTarget(PartyMode.Slot s)
    {
        if (s.Target == null) return;
        bool ok;
        try
        {
            ok = s.Target.gameObject.activeInHierarchy;
            var life = s.Target.root.GetComponent<Il2CppCortopia.Scripts.Gameplay.Life>();
            if (life != null && !life.IsAliveNonReactive) ok = false;
            var d = s.Target.position - s.Facing.position; d.y = 0;
            if (d.magnitude > 30f) ok = false;
        }
        catch { ok = false; }
        if (!ok) { s.Target = null; Mod.I.LoggerInstance.Msg($"moves: player {s.Index + 1} target lost"); }
    }
}
