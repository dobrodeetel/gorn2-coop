using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;

namespace GornCoop;

/// Split screen inside the one game window. Screen N belongs to player N (slot N). While a fight runs in an arena the
/// window is split into the players' screens; elsewhere (Hub, armory corridor) the window shows the headset view as
/// the game draws it. Each player switches their own view with Y / triangle: from above, from behind, first person.
public static class Screens
{
    public enum View { Top = 0, Third = 1, First = 2 }
    public static readonly string[] ViewNames = { "сверху", "сзади", "от первого лица" };
    // The window is one, often stretched over two monitors: its left half is the left monitor, its right half the
    // right one. "Left and right" = side by side, "top and bottom" = one above the other. Screens are numbered left
    // half first, then right half; inside a half left to right, then top to bottom.
    // A cell is (x, y, w, h) in window fractions with y from the TOP.
    public static readonly (string name, (float x, float y, float w, float h)[] cells)[] Layouts =
    {
        ("1 — на всё окно", new[] { (0f, 0f, 1f, 1f) }),
        ("2 — слева и справа", new[] { (0f, 0f, .5f, 1f), (.5f, 0f, .5f, 1f) }),
        ("2 — сверху и снизу", new[] { (0f, 0f, 1f, .5f), (0f, .5f, 1f, .5f) }),
        ("3 — левая половина: слева и справа, правая целиком", new[] { (0f, 0f, .25f, 1f), (.25f, 0f, .25f, 1f), (.5f, 0f, .5f, 1f) }),
        ("3 — левая половина: сверху и снизу, правая целиком", new[] { (0f, 0f, .5f, .5f), (0f, .5f, .5f, .5f), (.5f, 0f, .5f, 1f) }),
        ("3 — левая целиком, правая: слева и справа", new[] { (0f, 0f, .5f, 1f), (.5f, 0f, .25f, 1f), (.75f, 0f, .25f, 1f) }),
        ("3 — левая целиком, правая: сверху и снизу", new[] { (0f, 0f, .5f, 1f), (.5f, 0f, .5f, .5f), (.5f, .5f, .5f, .5f) }),
        ("4 — обе половины: слева и справа", new[] { (0f, 0f, .25f, 1f), (.25f, 0f, .25f, 1f), (.5f, 0f, .25f, 1f), (.75f, 0f, .25f, 1f) }),
        ("4 — левая: сверху и снизу, правая: слева и справа", new[] { (0f, 0f, .5f, .5f), (0f, .5f, .5f, .5f), (.5f, 0f, .25f, 1f), (.75f, 0f, .25f, 1f) }),
        ("4 — левая: слева и справа, правая: сверху и снизу", new[] { (0f, 0f, .25f, 1f), (.25f, 0f, .25f, 1f), (.5f, 0f, .5f, .5f), (.5f, .5f, .5f, .5f) }),
        ("4 — обе половины: сверху и снизу", new[] { (0f, 0f, .5f, .5f), (0f, .5f, .5f, .5f), (.5f, 0f, .5f, .5f), (.5f, .5f, .5f, .5f) }),
    };
    public static int ScreenCount => Layouts[LayoutIndex].cells.Length;
    public static int LayoutIndex => Mathf.Clamp(Layout?.Value ?? 0, 0, Layouts.Length - 1);

    public static MelonLoader.MelonPreferences_Entry<int> Layout, DefaultView;
    public static MelonLoader.MelonPreferences_Entry<bool> SpanMonitors;

    public static void LoadSettings(MelonLoader.MelonPreferences_Category cat)
    {
        Layout = cat.CreateEntry("SplitLayout", 0, description: "Split screen layout, 0-10 (see the screens menu, F7): 0 whole window, 1 left+right, 2 top+bottom, 3-6 three screens, 7-10 four screens");
        DefaultView = cat.CreateEntry("DefaultView", 1, description: "View a new player starts with: 0 from above, 1 from behind, 2 first person (Y / triangle switches)");
        SpanMonitors = cat.CreateEntry("SpanMonitors", false, description: "Stretch the game window over all monitors, without a frame");
    }

    static readonly Camera[] Cams = new Camera[4];
    static readonly float[] Yaw = new float[4];
    public static bool Active { get; private set; }
    public static int CellCount { get; private set; }

    /// The camera that shows this player's screen right now, or null.
    public static Camera CamOf(int slot) => Active && slot >= 0 && slot < CellCount ? Cams[slot] : null;

    /// Unity viewport rect (y from the bottom) of screen i in layout lay.
    public static Rect CellRect(int i, int lay = -1)
    {
        var c = Layouts[lay < 0 ? LayoutIndex : lay].cells[i];
        return new Rect(c.x, 1f - c.y - c.h, c.w, c.h);
    }

    /// Same rect in IMGUI pixels (y from the top).
    public static Rect CellPixels(int i, int lay = -1)
    {
        var c = Layouts[lay < 0 ? LayoutIndex : lay].cells[i];
        return new Rect(c.x * Screen.width, c.y * Screen.height, c.w * Screen.width, c.h * Screen.height);
    }

    public static void Reset()
    {
        foreach (var c in Cams) if (c != null) UnityEngine.Object.Destroy(c.gameObject);
        Array.Clear(Cams, 0, Cams.Length);
        Active = false; CellCount = 0;
    }

    /// Called every frame from PartyMode.Update. inArena: a party fight is on in this scene.
    public static void Update(bool inArena)
    {
        ApplyWindow();
        bool want = inArena && PartyMode.InParty;
        if (!want)
        {
            if (Active) { foreach (var c in Cams) if (c != null) c.enabled = false; Active = false; }
            return;
        }
        int n = Layouts[LayoutIndex].cells.Length;
        CellCount = n; Active = true;
        for (int i = 0; i < Cams.Length; i++)
        {
            if (i >= n) { if (Cams[i] != null) Cams[i].enabled = false; continue; }
            var cam = Cams[i];
            if (cam == null) cam = Cams[i] = MakeCam(i);
            cam.enabled = true;
            cam.rect = CellRect(i);
            Aim(cam, i);
        }
    }

    static Camera MakeCam(int i)
    {
        var go = new GameObject("GornCoopScreen" + (i + 1));
        var cam = go.AddComponent<Camera>();
        cam.stereoTargetEye = StereoTargetEyeMask.None;
        cam.targetDisplay = 0;
        cam.depth = 100 + i;
        cam.fieldOfView = 60;
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 300;
        // The headset-facing copies of the name plates are for the headset only.
        cam.cullingMask = ~(1 << Markers.HeadsetLayer);
        return cam;
    }

    static void Aim(Camera cam, int i)
    {
        var s = PartyMode.Slots[i];
        bool live = s.Joined && s.Root != null && s.Facing != null && s.DeadSince < 0;
        if (!live) { Overview(cam); return; }
        switch (s.View)
        {
            case View.First: FirstPerson(cam, s); break;
            case View.Top: FromAbove(cam, s.Facing.position); break;
            default: Behind(cam, s, i); break;
        }
    }

    static float Smooth(float speed) => 1f - Mathf.Exp(-speed * Time.deltaTime);

    static void Place(Camera cam, Vector3 pos, Quaternion rot, float speed)
    {
        var t = cam.transform;
        if (t.position == Vector3.zero || (t.position - pos).sqrMagnitude > 400f) { t.position = pos; t.rotation = rot; return; }
        t.position = Vector3.Lerp(t.position, pos, Smooth(speed));
        t.rotation = Quaternion.Slerp(t.rotation, rot, Smooth(speed));
    }

    static void FromAbove(Camera cam, Vector3 at)
    {
        cam.fieldOfView = 50; cam.nearClipPlane = 0.3f;
        var pos = at + new Vector3(0, 9f, -5f);
        Place(cam, pos, Quaternion.LookRotation(at - pos, Vector3.up), 6f);
    }

    // The whole arena from above: every player gladiator and the headset player in view (screens of players who are
    // dead or still coming out).
    static void Overview(Camera cam)
    {
        cam.fieldOfView = 50; cam.nearClipPlane = 0.3f;
        var pts = new List<Vector3>();
        foreach (var s in PartyMode.Slots) if (s.Root != null && s.Facing != null) pts.Add(s.Facing.position);
        var head = Camera.main;
        if (head != null) pts.Add(head.transform.position);
        var c = pts.Count > 0 ? pts.Aggregate(Vector3.zero, (a, b) => a + b) / pts.Count : Vector3.zero;
        float spread = pts.Count > 1 ? pts.Max(p => Vector3.Distance(p, c)) : 0;
        float h = Mathf.Clamp(7f + spread * 1.1f, 7f, 26f);
        var pos = c + new Vector3(0, h, -h * 0.55f);
        Place(cam, pos, Quaternion.LookRotation(c - pos, Vector3.up), 3f);
    }

    static void Behind(Camera cam, PartyMode.Slot s, int i)
    {
        cam.fieldOfView = 60; cam.nearClipPlane = 0.3f;
        var t = s.Facing;
        var fwd = t.forward; fwd.y = 0;
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
        fwd.Normalize();
        Yaw[i] = Mathf.LerpAngle(Yaw[i], Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, Smooth(3f));
        var back = Quaternion.Euler(0, Yaw[i], 0) * Vector3.back;
        float scale = Mathf.Max(0.5f, s.Root.transform.localScale.y);
        var focus = t.position + Vector3.up * 1.3f * scale;
        var want = focus + back * PartyMode.Settings.FollowDistance.Value * scale + Vector3.up * PartyMode.Settings.FollowHeight.Value * scale;
        // Keep the camera out of walls: in front of the first static wall between gladiator and camera.
        var dir = want - focus;
        float len = dir.magnitude;
        foreach (var hit in Physics.SphereCastAll(focus, 0.25f, dir / len, len, ~0, QueryTriggerInteraction.Ignore))
        {
            if ((hit.rigidbody != null && !hit.rigidbody.isKinematic) || hit.collider.transform.IsChildOf(s.Root.transform)) continue;
            if (hit.distance < len) len = hit.distance;
        }
        want = focus + dir.normalized * Mathf.Max(0.6f, len - 0.1f);
        var tr = cam.transform;
        tr.position = tr.position == Vector3.zero || (tr.position - want).sqrMagnitude > 400f ? want : Vector3.Lerp(tr.position, want, Smooth(8f));
        tr.rotation = Quaternion.LookRotation(focus - tr.position, Vector3.up);
    }

    static void FirstPerson(Camera cam, PartyMode.Slot s)
    {
        cam.fieldOfView = 75; cam.nearClipPlane = 0.08f;
        var head = s.HeadBone;
        var fwd = s.Facing.forward; fwd.y = 0;
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
        fwd.Normalize();
        float scale = Mathf.Max(0.5f, s.Root.transform.localScale.y);
        var pos = (head != null ? head.position : s.Facing.position + Vector3.up * 1.7f * scale) + fwd * 0.18f * scale + Vector3.up * 0.06f * scale;
        var rot = Quaternion.LookRotation(Quaternion.AngleAxis(8f, Vector3.Cross(Vector3.up, fwd)) * fwd, Vector3.up);
        cam.transform.position = pos;
        cam.transform.rotation = Quaternion.Slerp(cam.transform.rotation, rot, Smooth(14f));
    }

    public static void NextView(PartyMode.Slot s)
    {
        s.View = (View)(((int)s.View + 1) % 3);
        Mod.I.LoggerInstance.Msg($"screens: player {s.Index + 1} view {ViewNames[(int)s.View]}");
    }

    // ---------- the window over all monitors ----------
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    delegate bool EnumProc(IntPtr h, IntPtr p);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    const int GWL_STYLE = -16;
    const long WS_POPUP = 0x80000000L, WS_VISIBLE = 0x10000000L, WS_OVERLAPPEDWINDOW = 0x00CF0000L;
    const uint SWP_NOZORDER = 0x0004, SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;

    public static int MonitorCount() { try { return GetSystemMetrics(80); } catch { return 1; } }
    public static (int x, int y, int w, int h) Desktop() => (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    static IntPtr _hwnd;
    static IntPtr GameWindow()
    {
        if (_hwnd != IntPtr.Zero) return _hwnd;
        uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        EnumWindows((h, p) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != me || !IsWindowVisible(h)) return true;
            var sb = new System.Text.StringBuilder(64);
            GetClassName(h, sb, 64);
            if (sb.ToString() != "UnityWndClass") return true;
            _hwnd = h; return false;
        }, IntPtr.Zero);
        return _hwnd;
    }

    static bool? _applied;
    static RECT _saved;
    static long _savedStyle;
    static float _nextWindowCheck;

    static void ApplyWindow()
    {
        if (SpanMonitors == null || Time.unscaledTime < _nextWindowCheck) return;
        _nextWindowCheck = Time.unscaledTime + 2f;
        bool want = SpanMonitors.Value;
        try
        {
            var h = GameWindow();
            if (h == IntPtr.Zero) return;
            if (want)
            {
                var (x, y, w, hh) = Desktop();
                GetWindowRect(h, out var r);
                if (_applied == true && r.L == x && r.T == y && r.R - r.L == w && r.B - r.T == hh) return;
                if (_applied != true) { _saved = r; _savedStyle = (long)GetWindowLongPtr(h, GWL_STYLE); }

                SetWindowLongPtr(h, GWL_STYLE, (IntPtr)(WS_POPUP | WS_VISIBLE));
                SetWindowPos(h, IntPtr.Zero, x, y, w, hh, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                if (_applied != true) Mod.I.LoggerInstance.Msg($"screens: window over all monitors {w}x{hh} at {x},{y} ({MonitorCount()} monitors)");
                _applied = true;
            }
            else if (_applied == true)
            {
                int w = Math.Max(640, _saved.R - _saved.L), hh = Math.Max(360, _saved.B - _saved.T);
                SetWindowLongPtr(h, GWL_STYLE, (IntPtr)(_savedStyle != 0 ? _savedStyle : WS_OVERLAPPEDWINDOW | WS_VISIBLE));
                SetWindowPos(h, IntPtr.Zero, _saved.L, _saved.T, w, hh, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                Mod.I.LoggerInstance.Msg("screens: window back to normal");
                _applied = false;
            }
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("screens: window: " + e.Message); _nextWindowCheck = Time.unscaledTime + 30f; }
    }

    public static string Report()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"active={Active} cells={CellCount} layout={Layout?.Value} span={SpanMonitors?.Value} monitors={MonitorCount()} window={Screen.width}x{Screen.height}");
        for (int i = 0; i < CellCount; i++)
        {
            var c = Cams[i];
            var s = PartyMode.Slots[i];
            sb.Append($"\n screen {i + 1}: rect={CellRect(i)} slot joined={s.Joined} view={s.View} cam={(c != null ? c.transform.position.ToString() : "-")}");
        }
        return sb.ToString();
    }
}
