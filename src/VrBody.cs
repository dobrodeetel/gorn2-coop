using System;
using System.Linq;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace GornCoop;

/// A gladiator body for the VR player, seen by the gamepad players on the monitor only.
/// It is a copy of a gladiator's graphics rig (mesh + its own bone tree) with every script, collider and
/// animator removed. Each frame the head follows the headset, the arms reach for the game's hands.
/// It sits on layer 20, which the headset camera does not render (its cullingMask is layers 0-14).
public static class VrBody
{
    public const int Layer = 20;
    static GameObject _rig;
    static Transform _hips, _head, _lArm, _lFore, _lHand, _rArm, _rFore, _rHand;
    static Vector3 _headInRig;          // head bone position in rig space at bind pose (unscaled)
    static Quaternion _headRotInRig;    // head bone rotation relative to the rig at bind pose
    static Quaternion _rigFacing;       // rig-local rotation that turns the rig's own forward into +Z
    static float _rigHeadHeight;        // head bone height above the feet at bind pose
    static float _standing = 1.65f;
    public static float WorldScale = 1f;   // the VR player's size setting, as the XR Origin scale     // the VR player's standing eye height, learned as they play
    static float _yaw;
    static readonly Dictionary<Transform, (Vector3 pos, Quaternion rot)> _bind = new();
    static float _nextTry;
    public static string Status = "none";
    public static int DebugReach;
    static Transform _dbgL, _dbgR;

    public static bool Exists => _rig != null;
    public static Transform Root => _rig != null ? _rig.transform : null;

    public static void Reset()
    {
        if (_rig != null) UnityEngine.Object.Destroy(_rig);
        _rig = null; _bind.Clear(); _local = null; Status = "none";
    }

    /// Make the body from a gladiator that is on the field (called while party mode runs).
    public static void Ensure(GameObject gladiator)
    {
        if (_rig != null || gladiator == null || Time.unscaledTime < _nextTry) return;
        _nextTry = Time.unscaledTime + 2f;
        var src = gladiator.transform.Find("Body/GraphicsSpawner/RokibeGraphicsRig(Clone)");
        if (src == null) { Status = "no graphics rig on the gladiator yet"; return; }
        try { Build(src); }
        catch (Exception e) { Status = "build failed: " + e.Message; Mod.I.LoggerInstance.Warning("vr body: " + e); Reset(); }
    }

    static void Build(Transform src)
    {
        // Copy under an inactive holder so none of the copied scripts ever wake up.
        var holder = new GameObject("GornCoopVrBodyHolder");
        holder.SetActive(false);
        var copy = UnityEngine.Object.Instantiate(src.gameObject, holder.transform);
        copy.name = "GornCoopVrBody";

        foreach (var c in copy.GetComponentsInChildren<Component>(true))
        {
            if (c == null) continue;
            var t = c.GetIl2CppType();
            if (t.FullName == "UnityEngine.Transform" || c.TryCast<SkinnedMeshRenderer>() != null) continue;
            UnityEngine.Object.DestroyImmediate(c);
        }
        foreach (var n in new[] { "MirrorSkeleton", "StartPathFindingArea", "MorphTarget" })
        {
            var x = copy.transform.Find(n);
            if (x != null) UnityEngine.Object.DestroyImmediate(x.gameObject);
        }

        var reference = copy.transform.Find("Reference") ?? throw new Exception("no Reference bones");
        var byName = new Dictionary<string, Transform>();
        foreach (var t in reference.GetComponentsInChildren<Transform>(true)) byName.TryAdd(t.name, t);
        Transform B(string n) => byName.TryGetValue(n, out var t) ? t : throw new Exception("no bone " + n);

        var smrs = copy.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (smrs.Length == 0) throw new Exception("no mesh");
        // The character shader reads per-renderer data (slicing, paint) from a property block: copy it.
        var srcSmrs = src.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < smrs.Length && i < srcSmrs.Length; i++)
        {
            var mpb = new MaterialPropertyBlock();
            srcSmrs[i].GetPropertyBlock(mpb);
            smrs[i].SetPropertyBlock(mpb);
            // The slicing variant draws nothing without the gore system's per-body data, so use a copy without it.
            var mats = srcSmrs[i].sharedMaterials;
            var mine = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Material>(mats.Length);
            for (int k = 0; k < mats.Length; k++)
            {
                if (mats[k] == null) continue;
                var m = new Material(mats[k]);
                m.DisableKeyword("_Slicable");
                mine[k] = m;
            }
            smrs[i].sharedMaterials = mine;
        }
        int remapped = 0;
        foreach (var smr in smrs)
        {
            // Point the mesh at the copy's own bones (by name) in case it was bound to another skeleton.
            var bones = smr.bones;
            var nb = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Transform>(bones.Length);
            for (int i = 0; i < bones.Length; i++)
            {
                var b = bones[i];
                if (b != null && byName.TryGetValue(b.name, out var mine)) { nb[i] = mine; if (!b.IsChildOf(copy.transform)) remapped++; }
                else nb[i] = b;
            }
            smr.bones = nb;
            if (smr.rootBone != null && byName.TryGetValue(smr.rootBone.name, out var rb)) smr.rootBone = rb;
            smr.updateWhenOffscreen = true;

            // Bind pose: put every bone where the mesh was modelled (a standing T/A pose).
            var bp = smr.sharedMesh.bindposes;
            var m = smr.transform.localToWorldMatrix;
            for (int i = 0; i < nb.Length && i < bp.Length; i++)
            {
                if (nb[i] == null || _bind.ContainsKey(nb[i])) continue;
                var w = m * bp[i].inverse;
                _bind[nb[i]] = (w.GetColumn(3), w.rotation);
            }
        }

        _rig = copy;
        foreach (var t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;
        copy.transform.SetParent(null, true);
        UnityEngine.Object.Destroy(holder);

        _hips = B("Hips"); _head = B("Head");
        _lArm = B("LeftArm"); _lFore = B("LeftForeArm"); _lHand = B("LeftHand");
        _rArm = B("RightArm"); _rFore = B("RightForeArm"); _rHand = B("RightHand");

        // Measure the bind pose in rig space with the rig at the origin, unrotated, unscaled.
        copy.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        copy.transform.localScale = Vector3.one;
        ApplyBind();
        // The game's hands are already drawn; hide the body's own hands inside them.
        _lHand.localScale = Vector3.one * 0.001f; _rHand.localScale = Vector3.one * 0.001f;
        var right = _rArm.position - _lArm.position; right.y = 0;
        var fwd = Vector3.Cross(right.normalized, Vector3.up);
        _rigFacing = Quaternion.Inverse(Quaternion.LookRotation(fwd, Vector3.up));
        _headInRig = _head.position;
        _headRotInRig = _head.rotation;
        float feet = float.MaxValue;
        foreach (var t in byName.Values) feet = Mathf.Min(feet, t.position.y);
        _rigHeadHeight = Mathf.Max(0.5f, _head.position.y - feet);
        copy.SetActive(true);
        Status = $"ok ({smrs.Length} meshes, {_bind.Count} bones, remapped {remapped}, head {_rigHeadHeight:0.00} m)";
        Mod.I.LoggerInstance.Msg("vr body: " + Status);
    }

    public static string Test(string what)
    {
        if (_rig == null) return "no body";
        var smr = _rig.GetComponentInChildren<SkinnedMeshRenderer>(true);
        if (what == "cube")
        {
            var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
            UnityEngine.Object.Destroy(c.GetComponent<Collider>());
            c.transform.position = _head.position; c.transform.localScale = Vector3.one * 0.3f;
            c.layer = Layer;
            return "cube at " + _head.position + " mat " + c.GetComponent<Renderer>().sharedMaterial?.shader?.name;
        }
        if (what == "plain")
        {
            var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mat = c.GetComponent<Renderer>().sharedMaterial;
            UnityEngine.Object.Destroy(c);
            smr.sharedMaterials = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Material>(new[] { mat });
            smr.SetPropertyBlock(null);
            return "plain material " + mat?.shader?.name;
        }
        if (what.StartsWith("nokw"))
        {
            var m = new Material(smr.sharedMaterial);
            var kw = what.Length > 5 ? what.Substring(5) : "_Slicable";
            m.DisableKeyword(kw);
            smr.sharedMaterial = m;
            return "keywords now " + string.Join(",", m.shaderKeywords);
        }
        if (what == "off" || what == "on") { Disabled = what == "off"; return "body " + what; }
        if (what.StartsWith("reach")) { DebugReach = what.Length > 5 ? int.Parse(what.Substring(5)) : 1; return "reach " + DebugReach; }
        if (what == "props")
        {
            var m = smr.sharedMaterial; var sh = m.shader; var sb = new System.Text.StringBuilder();
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                var n = sh.GetPropertyName(i); var t = sh.GetPropertyType(i);
                string v = t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range ? m.GetFloat(n).ToString() :
                           t == UnityEngine.Rendering.ShaderPropertyType.Vector ? m.GetVector(n).ToString() :
                           t == UnityEngine.Rendering.ShaderPropertyType.Color ? m.GetColor(n).ToString() : (m.GetTexture(n)?.name ?? "null");
                sb.Append(n).Append('=').Append(v).Append("; ");
            }
            return sb.ToString();
        }
        if (what.StartsWith("layer")) { int l = int.Parse(what.Substring(5)); foreach (var t in _rig.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = l; return "layer " + l; }
        if (what == "orig")
        {
            var g = UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>().FirstOrDefault(r => r.name == "Body" && r.transform.root.name == "Rokibe(Clone)");
            if (g == null) return "no gladiator";
            var mpb = new MaterialPropertyBlock(); g.GetPropertyBlock(mpb); smr.SetPropertyBlock(mpb);
            smr.sharedMaterials = g.sharedMaterials;
            return "orig material " + g.sharedMaterial.shader.name + " keywords " + string.Join(",", g.sharedMaterial.shaderKeywords);
        }
        return $"smr enabled={smr.enabled} visible={smr.isVisible} bounds={smr.bounds} mats={smr.sharedMaterials.Length} forceOff={smr.forceRenderingOff} shadowOnly={smr.shadowCastingMode}";
    }

    static void ApplyBind()
    {
        // Parents first: sort by depth.
        var list = new List<KeyValuePair<Transform, (Vector3 pos, Quaternion rot)>>(_bind);
        list.Sort((a, b) => Depth(a.Key).CompareTo(Depth(b.Key)));
        foreach (var kv in list) kv.Key.SetPositionAndRotation(kv.Value.pos, kv.Value.rot);
    }

    static int Depth(Transform t) { int d = 0; while (t.parent != null) { d++; t = t.parent; } return d; }

    /// Pose the body from the headset and the game's hands. Call late in the frame.
    public static bool Disabled;
    // For tests: feet and head height of the body above the floor, and the size setting.
    public static string Measure()
    {
        if (_rig == null || _head == null) return "";
        var origin = GameObject.Find("Player(Clone)")?.transform.Find("XR Origin");
        float floor = origin != null ? origin.position.y : 0f;
        float feet = float.MaxValue;
        foreach (var t in _rig.GetComponentsInChildren<Transform>()) feet = Mathf.Min(feet, t.position.y);
        var cam = Camera.main;
        return $"; size x{WorldScale:0.00}, eye {(cam != null ? cam.transform.position.y - floor : 0):0.00} m, head bone {_head.position.y - floor:0.00} m, lowest bone {feet - floor:0.00} m, rig scale {_rig.transform.localScale.y:0.00}";
    }

    public static void Pose()
    {
        if (_rig == null) return;
        if (Disabled) { if (_rig.activeSelf) _rig.SetActive(false); return; }
        var cam = Camera.main;
        var player = GameObject.Find("Player(Clone)");
        if (cam == null || player == null) { _rig.SetActive(false); return; }
        if (!_rig.activeSelf) _rig.SetActive(true);
        // Keep the body out of the headset view even if the game changes the camera.
        cam.cullingMask &= ~(1 << Layer);

        var origin = player.transform.Find("XR Origin");
        float floor = origin != null ? origin.position.y : 0f;
        var hmd = cam.transform;
        // The custom game "player size" setting scales the XR Origin (ModifiedSettingPlayerScale): learn the real
        // standing height in origin units and scale the body with the origin.
        float world = origin != null ? Mathf.Max(0.05f, origin.lossyScale.y) : 1f;
        float eye = (hmd.position.y - floor) / world;
        if (eye > 1.2f && eye < 2.2f) _standing = Mathf.Max(_standing * 0.9995f, eye);
        float scale = Mathf.Clamp(_standing / (_rigHeadHeight + 0.08f), 0.75f, 1.3f) * world;
        WorldScale = world;

        var f = hmd.forward; f.y = 0;
        if (f.sqrMagnitude < 0.01f) f = hmd.up * -Mathf.Sign(hmd.forward.y); f.y = 0;
        float want = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        // The torso follows the head only when the head turns more than 35 degrees away from it.
        float d = Mathf.DeltaAngle(_yaw, want);
        if (Mathf.Abs(d) > 35f) _yaw += d - Mathf.Sign(d) * 35f;
        _yaw = Mathf.LerpAngle(_yaw, want, Time.deltaTime * 2f);
        var yawRot = Quaternion.Euler(0, _yaw, 0);

        var rigRot = yawRot * _rigFacing;
        _rig.transform.localScale = Vector3.one * scale;
        _rig.transform.rotation = rigRot;
        ApplyBind_Local();
        // Eyes sit about 10 cm in front of and above the head bone.
        var headWorldOffset = rigRot * (_headInRig * scale);
        var eyeToHead = yawRot * new Vector3(0, -0.1f, -0.08f) * scale;
        var rootPos = hmd.position + eyeToHead - headWorldOffset;
        // Crouching: do not push the feet through the floor, bend the hips down instead is not done; just clamp.
        _rig.transform.position = rootPos;

        _head.rotation = hmd.rotation * _rigFacing * _headRotInRig;

        var hands = player.transform.Find("Hands");
        if (DebugReach != 0)
        {
            // Test pose: fists up in front of the face (a boxing guard), or one arm stretched out to the side.
            var fw = yawRot * Vector3.forward; var rt = yawRot * Vector3.right;
            _dbgL ??= new GameObject("GornCoopDbgL").transform; _dbgR ??= new GameObject("GornCoopDbgR").transform;
            _dbgL.position = hmd.position + fw * 0.35f - rt * 0.2f - Vector3.up * 0.25f;
            _dbgR.position = DebugReach == 2 ? hmd.position + rt * 0.9f - Vector3.up * 0.2f : hmd.position + fw * 0.35f + rt * 0.2f - Vector3.up * 0.25f;
            Reach(_lArm, _lFore, _lHand, _dbgL, -1);
            Reach(_rArm, _rFore, _rHand, _dbgR, +1);
            return;
        }
        Reach(_lArm, _lFore, _lHand, hands?.Find("LeftHandPhysics"), -1);
        Reach(_rArm, _rFore, _rHand, hands?.Find("RightHandPhysics"), +1);
    }

    static float Yaw(Quaternion q) { var f = q * Vector3.forward; return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; }

    // Local bind pose for every bone, so each frame starts from the same pose.
    static Dictionary<Transform, (Vector3, Quaternion)> _local;
    static void ApplyBind_Local()
    {
        if (_local == null)
        {
            // Bind is in world space measured at the origin; convert once to local.
            var save = (_rig.transform.position, _rig.transform.rotation, _rig.transform.localScale);
            _rig.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            _rig.transform.localScale = Vector3.one;
            ApplyBind();
            _local = new();
            foreach (var t in _bind.Keys) _local[t] = (t.localPosition, t.localRotation);
            _rig.transform.SetPositionAndRotation(save.Item1, save.Item2);
            _rig.transform.localScale = save.Item3;
        }
        foreach (var kv in _local) { kv.Key.localPosition = kv.Value.Item1; kv.Key.localRotation = kv.Value.Item2; }
    }

    static void Reach(Transform upper, Transform lower, Transform end, Transform target, int side)
    {
        if (target == null || !target.gameObject.activeInHierarchy) return;
        var a = upper.position; var b = lower.position; var c = end.position;
        float la = (b - a).magnitude, lb = (c - b).magnitude;
        var t = target.position;
        var toT = t - a;
        float dist = Mathf.Clamp(toT.magnitude, 0.05f, (la + lb) * 0.999f);
        var dir = toT.normalized;
        // Elbow points down and a bit outward.
        var pole = Vector3.down + _rig.transform.right * side * 0.4f - _rig.transform.forward * 0.2f;
        var poleDir = Vector3.ProjectOnPlane(pole, dir).normalized;
        float cosA = Mathf.Clamp((la * la + dist * dist - lb * lb) / (2 * la * dist), -1f, 1f);
        float ang = Mathf.Acos(cosA);
        var elbow = a + (dir * Mathf.Cos(ang) + poleDir * Mathf.Sin(ang)) * la;
        upper.rotation = Quaternion.FromToRotation(b - a, elbow - a) * upper.rotation;
        b = lower.position; c = end.position;
        var tip = a + dir * dist;
        lower.rotation = Quaternion.FromToRotation(c - b, tip - b) * lower.rotation;
    }
}
