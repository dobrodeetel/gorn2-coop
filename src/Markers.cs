using System;
using System.Collections.Generic;
using UnityEngine;

namespace GornCoop;

/// Shows who is who: a coloured name over the head and a coloured ring at the feet of every player.
/// Gladiator markers are seen in the headset and on the monitor. The headset player's own marker ("ШЛЕМ")
/// is seen on the monitor only.
/// Each name exists twice: one copy turned to the headset (layer 1, which the monitor camera skips) and one
/// turned to the monitor camera (layer 20, which the headset camera skips).
public static class Markers
{
    public const int HeadsetLayer = 1;   // TransparentFX: the headset draws it, the party camera does not
    public static readonly Color VrColor = new(1f, 0.78f, 0.15f);
    public static readonly Color[] SlotColors =
    {
        new(0.25f, 0.6f, 1f), new(1f, 0.28f, 0.28f), new(0.35f, 1f, 0.35f), new(0.9f, 0.4f, 1f),
    };

    sealed class Marker
    {
        public GameObject Ring, PlateHmd, PlateMon;
        public Transform Head;     // cached head bone of the body it follows
        public Transform Body;
    }

    static readonly Dictionary<int, Marker> _m = new();  // key: slot index, -1 for the headset player
    static Font _font;
    static Material _ringMat;

    public static bool Enabled = true;

    public static void Reset()
    {
        foreach (var m in _m.Values) Destroy(m);
        _m.Clear();
    }

    static void Destroy(Marker m)
    {
        if (m.Ring != null) UnityEngine.Object.Destroy(m.Ring);
        if (m.PlateHmd != null) UnityEngine.Object.Destroy(m.PlateHmd);
        if (m.PlateMon != null) UnityEngine.Object.Destroy(m.PlateMon);
    }

    public static string Name(int slot) => slot < 0 ? "ШЛЕМ" : "ИГРОК " + (slot + 1);
    public static Color ColorOf(int slot) => slot < 0 ? VrColor : SlotColors[slot % SlotColors.Length];

    /// Call late in the frame (after the VR body is posed).
    public static void Update(Camera partyCam)
    {
        var seen = new HashSet<int>();
        if (Enabled)
        {
            foreach (var s in PartyMode.Slots)
            {
                if (!s.Joined || s.Root == null || s.DeadSince > 0 || s.MoveSpeed == null) continue;
                var body = s.Root.transform.Find("Body/GraphicsSpawner/RokibeGraphicsRig(Clone)");
                if (body == null) continue;
                Place(s.Index, body, s.Facing != null ? s.Facing.position : body.position, partyCam, monitorOnly: false);
                seen.Add(s.Index);
            }
            var vr = VrBody.Root;
            if (vr != null && vr.gameObject.activeSelf && PartyMode.InParty)
            {
                var feet = Camera.main != null ? Camera.main.transform.position : vr.position;
                var origin = GameObject.Find("Player(Clone)/XR Origin");
                feet.y = origin != null ? origin.transform.position.y : vr.position.y;
                Place(-1, vr, feet, partyCam, monitorOnly: true);
                seen.Add(-1);
            }
        }
        UpdateTargets();
        var gone = new List<int>();
        foreach (var kv in _m) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
        foreach (var k in gone) { Destroy(_m[k]); _m.Remove(k); }
    }

    static void Place(int key, Transform body, Vector3 feet, Camera partyCam, bool monitorOnly)
    {
        if (!_m.TryGetValue(key, out var m) || m.Ring == null || m.Body != body)
        {
            if (m != null) Destroy(m);
            m = Make(key, monitorOnly);
            m.Body = body;
            m.Head = FindDeep(body, "Head");
            _m[key] = m;
        }
        m.Ring.transform.position = feet + Vector3.up * 0.04f;
        var top = (m.Head != null ? m.Head.position : feet + Vector3.up * 1.8f) + Vector3.up * 0.55f;

        var hmd = Camera.main;
        if (m.PlateHmd != null)
        {
            m.PlateHmd.transform.position = top;
            if (hmd != null) Face(m.PlateHmd.transform, hmd.transform);
            // Keep the name readable from far away: grow with distance.
            float d = hmd != null ? Vector3.Distance(hmd.transform.position, top) : 5f;
            m.PlateHmd.transform.localScale = Vector3.one * Mathf.Clamp(d * 0.012f, 0.03f, 0.12f);
        }
        if (key < 0)
        {
            // The headset player's plate counts down while they are dying.
            var tm = m.PlateMon.GetComponent<TextMesh>();
            bool dying = PartyMode.VrDyingLeft >= 0f;
            string want = dying ? $"ШЛЕМ  {Mathf.CeilToInt(PartyMode.VrDyingLeft)}" : Name(key);
            if (tm.text != want) { tm.text = want; tm.color = dying ? new Color(1f, 0.25f, 0.2f) : ColorOf(key); }
        }
        m.PlateMon.transform.position = top;
        if (partyCam != null) FacePlate(m.PlateMon.transform, partyCam);
    }

    static void FacePlate(Transform t, Camera cam)
    {
        Face(t, cam.transform);
        float d = Vector3.Distance(cam.transform.position, t.position);
        t.localScale = Vector3.one * Mathf.Clamp(d * 0.012f, 0.03f, 0.15f);
    }

    // Split screen: every screen has its own camera, so turn the monitor plates to each camera just before it draws.
    static bool _hooked;
    public static void HookCameras()
    {
        if (_hooked) return;
        _hooked = true;
        try
        {
            Camera.CameraCallback cb = new Action<Camera>(OnPreCull);
            Camera.onPreCull = Camera.onPreCull == null ? cb : Il2CppSystem.Delegate.Combine(Camera.onPreCull, cb).Cast<Camera.CameraCallback>();
            Mod.I.LoggerInstance.Msg("markers: per-screen plates on");
        }
        catch (Exception e) { Mod.I.LoggerInstance.Warning("markers: camera hook failed: " + e.Message); }
    }

    // A player's locked target: "ЦЕЛЬ N" in that player's colour above it (monitor only).
    static readonly Dictionary<int, GameObject> _targets = new();
    static void UpdateTargets()
    {
        foreach (var s in PartyMode.Slots)
        {
            _targets.TryGetValue(s.Index, out var plate);
            var t = Enabled && s.Joined ? s.Target : null;
            if (t == null) { if (plate != null) plate.SetActive(false); continue; }
            if (plate == null)
            {
                plate = MakePlate(s.Index, ColorOf(s.Index), VrBody.Layer);
                plate.name = "GornCoopTarget" + s.Index;
                plate.GetComponent<TextMesh>().text = "▼ ЦЕЛЬ " + (s.Index + 1) + " ▼";
                _targets[s.Index] = plate;
            }
            plate.SetActive(true);
            var head = FindDeep(t.root, "Head");
            var top = (head != null ? head.position : t.position + Vector3.up * 1.8f) + Vector3.up * (0.9f + 0.35f * s.Index);
            if (t == Camera.main?.transform) top = t.position + Vector3.up * (0.9f + 0.35f * s.Index);
            plate.transform.position = top;
        }
    }

    static void OnPreCull(Camera cam)
    {
        try
        {
            if (cam == null || !cam.name.StartsWith("GornCoopScreen")) return;
            foreach (var m in _m.Values) if (m.PlateMon != null) FacePlate(m.PlateMon.transform, cam);
            foreach (var t in _targets.Values) if (t != null && t.activeSelf) FacePlate(t.transform, cam);
        }
        catch { }
    }

    // Turn the text to the viewer and keep it level with the viewer's screen (upright for that camera).
    static void Face(Transform t, Transform eye)
    {
        var dir = t.position - eye.position;
        if (dir.sqrMagnitude > 1e-4f) t.rotation = Quaternion.LookRotation(dir, eye.up);
    }

    static Transform FindDeep(Transform t, string name)
    {
        foreach (var c in t.GetComponentsInChildren<Transform>(true)) if (c.name == name) return c;
        return null;
    }

    static Marker Make(int key, bool monitorOnly)
    {
        var col = ColorOf(key);
        var m = new Marker();

        // Ring: a flat cylinder with a lit colour that glows a little.
        m.Ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        m.Ring.name = "GornCoopRing" + key;
        UnityEngine.Object.Destroy(m.Ring.GetComponent<Collider>());
        m.Ring.transform.localScale = new Vector3(1.1f, 0.01f, 1.1f);
        var r = m.Ring.GetComponent<Renderer>();
        var mat = new Material(r.sharedMaterial);
        var c = col; c.a = 0.55f;
        mat.color = c;
        // Standard shader: transparent fade mode, plus emission so the ring shows in dark arenas.
        mat.SetFloat("_Mode", 2f);
        mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetInt("_ZWrite", 0);
        mat.EnableKeyword("_ALPHABLEND_ON");
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", col * 0.8f);
        mat.renderQueue = 3000;
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (monitorOnly) m.Ring.layer = VrBody.Layer;

        if (!monitorOnly) m.PlateHmd = MakePlate(key, col, HeadsetLayer);
        m.PlateMon = MakePlate(key, col, VrBody.Layer);
        return m;
    }

    static GameObject MakePlate(int key, Color col, int layer)
    {
        _font ??= LoadFont();
        var go = new GameObject("GornCoopName" + key + "_" + layer);
        go.layer = layer;
        var tm = go.AddComponent<TextMesh>();
        tm.text = Name(key);
        tm.font = _font;
        tm.fontSize = 64;
        tm.characterSize = 1f;
        tm.anchor = TextAnchor.LowerCenter;
        tm.alignment = TextAlignment.Center;
        tm.fontStyle = FontStyle.Bold;
        tm.color = col;
        var mr = go.GetComponent<MeshRenderer>();
        if (_font != null) mr.sharedMaterial = _font.material;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return go;
    }

    static Font LoadFont()
    {
        foreach (var n in new[] { "LegacyRuntime.ttf", "Arial.ttf" })
        {
            try { var f = Resources.GetBuiltinResource<Font>(n); if (f != null) return f; } catch { }
        }
        try { return Font.CreateDynamicFontFromOSFont("Arial", 64); } catch { return null; }
    }
}
