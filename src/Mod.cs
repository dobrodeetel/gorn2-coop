using System;
using System.Text;
using System.Text.Json.Nodes;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

[assembly: MelonInfo(typeof(GornCoop.Mod), "GornCoop", GornCoop.Mod.Version, "coop-anything")]
[assembly: MelonGame("Cortopia Studios", "GORN2")]

namespace GornCoop;

public class Mod : MelonMod
{
    public const string Version = "0.8.0";
    public static Mod I;
    public Bridge Bridge;

    public override void OnInitializeMelon()
    {
        I = this;
        var port = int.TryParse(Environment.GetEnvironmentVariable("GORNCOOP_BRIDGE_PORT"), out var pp) ? pp : 27990;
        PartyMode.Settings.Load();
        PartyMode.InstallLoadPatch();
        Markers.HookCameras();
        // The test bridge (remote control for bots) is off in player installs; tools/launch.ps1 turns it on.
        if (Environment.GetEnvironmentVariable("GORNCOOP_BRIDGE") == "1")
        {
            Bridge = new Bridge { Build = Version };
            Bridge.Register("exec", p => Exec(p["cmd"]?.GetValue<string>() ?? ""));
            Bridge.Register("state", p => State());
            try
            {
                var ep = Path.Combine(MelonLoader.Utils.MelonEnvironment.GameRootDirectory, "bridge-endpoint.json");
                Bridge.Start(port, ep);
                LoggerInstance.Msg($"bridge on tcp://127.0.0.1:{Bridge.Port}");
            }
            catch (Exception e) { LoggerInstance.Error("bridge failed: " + e.Message); Bridge = null; }
        }
    }

    public override void OnUpdate()
    {
        Bridge?.Pump();
        try { PartyMode.Update(); }
        catch (Exception e) { if (_errs++ < 20) LoggerInstance.Error("party: " + e); }
    }
    int _errs;

    public override void OnGUI()
    {
        try { Hud.Draw(); Menu.Draw(); } catch (Exception e) { if (_hudErr++ < 5) LoggerInstance.Warning("hud: " + e.Message); }
    }
    int _hudErr;

    public override void OnLateUpdate()
    {
        try { VrBody.Pose(); Markers.Update(PartyMode.PartyCam); } catch (Exception e) { if (_bodyErr++ < 5) LoggerInstance.Warning("vr body pose: " + e.Message); }
    }
    int _bodyErr;

    public override void OnSceneWasLoaded(int buildIndex, string sceneName)
    {
        LoggerInstance.Msg($"scene loaded: {sceneName}");
        PartyMode.OnSceneLoaded(sceneName);
        Bridge?.PushEvent("scene", sceneName);
    }

    public override void OnApplicationQuit() => Bridge?.Stop();

    JsonNode State()
    {
        var scenes = new JsonArray();
        for (int i = 0; i < SceneManager.sceneCount; i++) scenes.Add(SceneManager.GetSceneAt(i).name);
        return new JsonObject
        {
            ["version"] = Version,
            ["active"] = SceneManager.GetActiveScene().name,
            ["scenes"] = scenes,
            ["time"] = Time.time,
            ["fps"] = 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f),
            ["party"] = PartyMode.StateJson(),
            ["enemiesAlive"] = EnemiesAlive(),
        };
    }

    // Addressables operations still in the cache, unfinished first: "loads" or "loads all".
    static string Loads(bool all)
    {
        var rm = UnityEngine.AddressableAssets.Addressables.ResourceManager;
        var sb = new System.Text.StringBuilder();
        int total = 0, open = 0;
        var e = rm.m_AssetOperationCache.Values.GetEnumerator();
        while (e.MoveNext())
        {
            total++;
            var op = e.Current;
            bool done; float pc; string name;
            try { done = op.IsDone; pc = op.PercentComplete; name = op.DebugName; } catch (Exception ex) { sb.Append("? " + ex.Message + "\n"); continue; }
            if (!done) open++;
            if (all || !done) sb.Append($"{(done ? "done" : "OPEN")} {pc:F2} {name}\n");
        }
        return $"cached={total} open={open}\n" + sb;
    }

    static int EnemiesAlive()
    {
        try
        {
            var a = UnityEngine.Object.FindObjectOfType<Il2CppCortopia.Scripts.Arena.ArenaController>();
            return a == null ? -1 : a.EnemiesAlive.Value;
        }
        catch { return -1; }
    }

    JsonNode Exec(string cmd)
    {
        string output;
        bool ok = true;
        try { output = Run(cmd.Trim()); }
        catch (Exception e) { ok = false; output = e.GetType().Name + ": " + e.Message; }
        return new JsonObject { ["ok"] = ok, ["output"] = output };
    }

    string Run(string cmd)
    {
        var sp = cmd.IndexOf(' ');
        var verb = sp < 0 ? cmd : cmd.Substring(0, sp);
        var rest = sp < 0 ? "" : cmd.Substring(sp + 1).Trim();
        switch (verb)
        {
            case "get": return Inspect.Show(Inspect.Eval(rest));
            case "members": return Inspect.Members(Inspect.Eval(rest));
            case "find": return Inspect.Show(Inspect.FindObjects(Inspect.FindType(rest)));
            case "types": return string.Join("\n", Inspect.SearchTypes(rest).Take(200));
            case "let":
                {
                    var eq = rest.IndexOf('=');
                    var name = rest.Substring(0, eq).Trim();
                    var v = Inspect.Eval(rest.Substring(eq + 1));
                    Inspect.Vars[name] = v;
                    return name + " = " + Inspect.Show(v);
                }
            case "scene":
                {
                    var sb = new StringBuilder("active " + SceneManager.GetActiveScene().name);
                    for (int i = 0; i < SceneManager.sceneCount; i++) sb.Append("\n  ").Append(SceneManager.GetSceneAt(i).name);
                    return sb.ToString();
                }
            case "roots":
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < SceneManager.sceneCount; i++)
                    {
                        var s = SceneManager.GetSceneAt(i);
                        sb.Append(s.name).Append('\n');
                        foreach (var go in s.GetRootGameObjects()) sb.Append("  ").Append(go.name).Append(go.activeSelf ? "" : " (off)").Append('\n');
                    }
                    return sb.ToString();
                }
            case "children":
                {
                    var go = GameObject.Find(rest) ?? throw new Exception("no GameObject " + rest);
                    var sb = new StringBuilder();
                    Dump(go.transform, 0, 3, sb);
                    return sb.ToString();
                }
            case "comps":
                {
                    var go = GameObject.Find(rest) ?? throw new Exception("no GameObject " + rest);
                    var sb = new StringBuilder();
                    foreach (var c in go.GetComponents<Component>()) sb.Append(c.GetIl2CppType().FullName).Append('\n');
                    return sb.ToString();
                }
            case "trace": return Trace.Add(rest);
            case "party": return PartyMode.Command(rest);
            case "loads": return Loads(rest == "all");
            case "shot":
                {
                    var path = string.IsNullOrEmpty(rest) ? Path.Combine(MelonLoader.Utils.MelonEnvironment.GameRootDirectory, "shot.png") : rest;
                    ScreenCapture.CaptureScreenshot(path);
                    return path;
                }
            case "counts": return string.Join("\n", Trace.Counts.Select(kv => kv.Key + " " + kv.Value));
            case "timescale": Time.timeScale = float.Parse(rest, System.Globalization.CultureInfo.InvariantCulture); return "ok";
            default: throw new Exception("unknown command " + verb);
        }
    }

    static void Dump(Transform t, int depth, int max, StringBuilder sb)
    {
        sb.Append(new string(' ', depth * 2)).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)").Append('\n');
        if (depth >= max) return;
        for (int i = 0; i < t.childCount; i++) Dump(t.GetChild(i), depth + 1, max, sb);
    }
}
