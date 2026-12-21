using System.Reflection;
using HarmonyLib;

namespace GornCoop;

// "trace Type.Method" : Harmony prefix that logs each call (args) to the bridge events and the Melon log.
public static class Trace
{
    static readonly HarmonyLib.Harmony H = new("gorncoop.trace");
    static readonly HashSet<MethodBase> Patched = new();
    public static readonly Dictionary<string, int> Counts = new();

    static readonly HashSet<string> WithStack = new();

    // "Type.Method!" also writes a Unity Debug.Log line, so the game's own log gets the IL2CPP call stack.
    public static string Add(string spec)
    {
        bool stack = spec.EndsWith("!");
        if (stack) spec = spec.TrimEnd('!');
        var dot = spec.LastIndexOf('.');
        var t = Inspect.FindType(spec.Substring(0, dot));
        var name = spec.Substring(dot + 1);
        var ms = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                  .Where(m => m.Name == name && !m.ContainsGenericParameters).ToList();
        if (ms.Count == 0) throw new Exception("no method " + spec);
        var pre = new HarmonyMethod(typeof(Trace).GetMethod(nameof(Prefix), BindingFlags.Static | BindingFlags.NonPublic));
        int n = 0;
        if (stack) WithStack.Add(t.Name + "." + name);
        foreach (var m in ms) { if (Patched.Add(m)) { H.Patch(m, prefix: pre); n++; } }
        return $"patched {n} overload(s) of {t.Name}.{name}";
    }

    static void Prefix(MethodBase __originalMethod, object __instance, object[] __args)
    {
        try
        {
            var key = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
            Counts[key] = Counts.TryGetValue(key, out var c) ? c + 1 : 1;
            var who = __instance is UnityEngine.Object uo ? SafeName(uo) : "";
            var args = string.Join(", ", __args.Select(a => Inspect.Show(a, 1)));
            var line = $"{key} [{who}] ({args})";
            Mod.I.LoggerInstance.Msg("trace " + line);
            Mod.I.Bridge?.PushEvent("trace", line);
            if (WithStack.Contains(key)) UnityEngine.Debug.Log("GORNCOOP-TRACE " + line);
        }
        catch { }
    }

    static string SafeName(UnityEngine.Object o) { try { return o.name; } catch { return "?"; } }
}
