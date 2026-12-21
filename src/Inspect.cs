using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace GornCoop;

// Tiny reflection evaluator for live exploration over the bridge.
// Roots:  T:TypeName            static members of a type (full or short name)
//         find:TypeName         all live UnityEngine.Object of that type (array)
//         go:Name               GameObject.Find(Name)
//         $name                 a value saved with "let"
// Steps:  .Member  .Method(args)  [index]
// Args:   numbers, "strings", true/false, null, or nested expressions
public static class Inspect
{
    public static readonly Dictionary<string, object> Vars = new();
    static readonly Dictionary<string, Type> TypeCache = new();

    public static Type FindType(string name)
    {
        if (TypeCache.TryGetValue(name, out var c)) return c;
        Type best = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] ts;
            try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); }
            foreach (var t in ts)
            {
                if (t.FullName == name || t.FullName == "Il2Cpp" + name) { best = t; break; }
                if (best == null && (t.Name == name)) best = t;
            }
            if (best != null && (best.FullName == name || best.FullName == "Il2Cpp" + name)) break;
        }
        if (best == null) throw new Exception("type not found: " + name);
        TypeCache[name] = best;
        return best;
    }

    public static IEnumerable<string> SearchTypes(string part)
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] ts;
            try { ts = a.GetTypes(); } catch (ReflectionTypeLoadException e) { ts = e.Types.Where(x => x != null).ToArray(); }
            foreach (var t in ts)
                if (t.FullName != null && t.FullName.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0 && !t.FullName.Contains("<"))
                    yield return t.FullName;
        }
    }

    public static object[] FindObjects(Type t)
    {
        var il2 = Il2CppType.From(t);
        var arr = UnityEngine.Object.FindObjectsOfType(il2, true);
        var res = new object[arr.Length];
        for (int i = 0; i < arr.Length; i++) res[i] = Cast(arr[i], t);
        return res;
    }

    public static object[] FindAll(Type t)
    {
        var arr = Resources.FindObjectsOfTypeAll(Il2CppType.From(t));
        var res = new object[arr.Length];
        for (int i = 0; i < arr.Length; i++) res[i] = Cast(arr[i], t);
        return res;
    }

    public static object Cast(Il2CppObjectBase o, Type t)
    {
        if (o == null) return null;
        if (t.IsInstanceOfType(o)) return o;
        return Activator.CreateInstance(t, o.Pointer);
    }

    // ---------- parser ----------
    sealed class P
    {
        public string S; public int I;
        public char Peek => I < S.Length ? S[I] : '\0';
        public void Ws() { while (I < S.Length && char.IsWhiteSpace(S[I])) I++; }
    }

    public static object Eval(string expr)
    {
        var p = new P { S = expr.Trim() };
        var v = ParseExpr(p);
        p.Ws();
        if (p.I != p.S.Length) throw new Exception("unexpected text at " + p.I + ": " + p.S.Substring(p.I));
        return v;
    }

    static object ParseExpr(P p)
    {
        p.Ws();
        object cur; Type staticType = null;
        char c = p.Peek;
        if (c == '"') return ParseString(p);
        if (char.IsDigit(c) || c == '-') return ParseNumber(p);
        string head = ReadIdent(p, allowColon: true);
        if (head == "true") return true;
        if (head == "false") return false;
        if (head == "null") return null;
        if (head.StartsWith("T:")) { staticType = FindType(head.Substring(2)); cur = null; }
        else if (head.StartsWith("find:")) cur = FindObjects(FindType(head.Substring(5)));
        else if (head.StartsWith("new:"))
        {
            var nt = FindType(head.Substring(4));
            p.Ws();
            var cargs = p.Peek == '(' ? ParseArgs(p) : new List<object>();
            cur = null;
            foreach (var ci in nt.GetConstructors())
            {
                var ps = ci.GetParameters();
                if (ps.Length != cargs.Count || (ps.Length == 1 && ps[0].ParameterType == typeof(IntPtr))) continue;
                try { cur = ci.Invoke(ps.Select((x, i) => Convert(cargs[i], x.ParameterType)).ToArray()); break; } catch { }
            }
            if (cur == null) throw new Exception("no constructor of " + nt.Name + " fits");
        }
        else if (head.StartsWith("all:")) cur = FindAll(FindType(head.Substring(4)));
        else if (head.StartsWith("go:")) cur = GameObject.Find(head.Substring(3));
        else if (head.StartsWith("$")) { if (!Vars.TryGetValue(head.Substring(1), out cur)) throw new Exception("no var " + head); }
        else throw new Exception("bad root: " + head);

        while (true)
        {
            p.Ws();
            if (p.Peek == '.')
            {
                p.I++;
                string name = ReadIdent(p, false);
                p.Ws();
                List<object> args = null;
                if (p.Peek == '(') args = ParseArgs(p);
                cur = Member(cur, staticType, name, args);
                staticType = null;
            }
            else if (p.Peek == '[')
            {
                p.I++;
                var idx = ParseExpr(p);
                p.Ws();
                if (p.Peek != ']') throw new Exception("expected ]");
                p.I++;
                cur = Index(cur, idx);
            }
            else break;
        }
        if (staticType != null) return staticType;
        return cur;
    }

    static List<object> ParseArgs(P p)
    {
        var res = new List<object>();
        p.I++; // (
        p.Ws();
        if (p.Peek == ')') { p.I++; return res; }
        while (true)
        {
            res.Add(ParseExpr(p));
            p.Ws();
            if (p.Peek == ',') { p.I++; continue; }
            if (p.Peek == ')') { p.I++; return res; }
            throw new Exception("expected , or )");
        }
    }

    static string ReadIdent(P p, bool allowColon)
    {
        int s = p.I;
        if (p.Peek == '$') p.I++;
        while (p.I < p.S.Length)
        {
            char c = p.S[p.I];
            if (char.IsLetterOrDigit(c) || c == '_' || c == '`' || (allowColon && (c == ':' || c == '+' || (c == '.' && p.S.Substring(s, p.I - s).Contains(':')))))
            {
                // for "T:A.B.C" and "find:A.B.C" the dots belong to the type name, up to the next '.' that is followed by a member we cannot know;
                // rule: type names end at "::" if given, else take the longest name that resolves.
                p.I++;
            }
            else break;
        }
        var id = p.S.Substring(s, p.I - s);
        if (allowColon && (id.StartsWith("T:") || id.StartsWith("find:") || id.StartsWith("all:") || id.StartsWith("new:")))
        {
            // Split "T:A.B.C.Member" -> longest prefix that is a type.
            var pre = id.StartsWith("T:") ? "T:" : id.StartsWith("all:") ? "all:" : id.StartsWith("new:") ? "new:" : "find:";
            var full = id.Substring(pre.Length);
            var parts = full.Split('.');
            for (int n = parts.Length; n >= 1; n--)
            {
                var cand = string.Join(".", parts.Take(n));
                try { FindType(cand); p.I = s + pre.Length + cand.Length; return pre + cand; } catch { }
            }
            throw new Exception("type not found in " + full);
        }
        if (id.Length == 0) throw new Exception("identifier expected at " + p.I);
        return id;
    }

    static string ParseString(P p)
    {
        var sb = new StringBuilder();
        p.I++;
        while (p.I < p.S.Length && p.S[p.I] != '"') { if (p.S[p.I] == '\\') p.I++; sb.Append(p.S[p.I]); p.I++; }
        p.I++;
        return sb.ToString();
    }

    static object ParseNumber(P p)
    {
        int s = p.I;
        if (p.Peek == '-') p.I++;
        while (p.I < p.S.Length && (char.IsDigit(p.S[p.I]) || p.S[p.I] == '.' || p.S[p.I] == 'f')) p.I++;
        var t = p.S.Substring(s, p.I - s);
        if (t.EndsWith("f")) return float.Parse(t.TrimEnd('f'), CultureInfo.InvariantCulture);
        if (t.Contains('.')) return double.Parse(t, CultureInfo.InvariantCulture);
        return long.Parse(t, CultureInfo.InvariantCulture);
    }

    // ---------- member access ----------
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

    static object Member(object target, Type staticType, string name, List<object> args)
    {
        var t = staticType ?? target?.GetType() ?? throw new Exception("null target for ." + name);
        if (name == "As" && args != null && args.Count == 1 && args[0] is string tn && target is Il2CppObjectBase iob) return Cast(iob, FindType(tn));
        if (name == "Where" && args != null && args.Count == 1 && args[0] is string want && target is Array arr0)
            return arr0.Cast<object>().Where(o => { try { return (o as UnityEngine.Object)?.name == want; } catch { return false; } }).ToArray();
        if (args == null)
        {
            var prop = t.GetProperty(name, All);
            if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(staticType != null ? null : target);
            var field = t.GetField(name, All);
            if (field != null) return field.GetValue(staticType != null ? null : target);
            args = new List<object>();
        }
        var ms = t.GetMethods(All).Where(m => m.Name == name && m.GetParameters().Length == args.Count).ToList();
        if (ms.Count == 0) throw new Exception($"no member {t.Name}.{name}/{args.Count}");
        Exception last = null;
        foreach (var m in ms)
        {
            var ps = m.GetParameters();
            var conv = new object[args.Count];
            bool ok = true;
            for (int i = 0; i < ps.Length && ok; i++)
            {
                try { conv[i] = Convert(args[i], ps[i].ParameterType); } catch (Exception e) { ok = false; last = e; }
            }
            if (!ok) continue;
            var mm = m;
            if (m.ContainsGenericParameters) continue;
            try { return mm.Invoke(staticType != null ? null : target, conv); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }
        throw new Exception($"no overload of {t.Name}.{name} fits: {last?.Message}");
    }

    public static object Convert(object v, Type to)
    {
        if (to.IsByRef) to = to.GetElementType();
        if (v == null) return null;
        if (to.IsInstanceOfType(v)) return v;
        if (to == typeof(string)) return v.ToString();
        if (to.IsEnum) return v is string s ? Enum.Parse(to, s) : Enum.ToObject(to, System.Convert.ToInt64(v));
        if (to.IsPrimitive) return System.Convert.ChangeType(v, to, CultureInfo.InvariantCulture);
        if (v is Type st && to == typeof(Il2CppSystem.Type)) return Il2CppType.From(st);
        if (v is string tname && to == typeof(Il2CppSystem.Type)) return Il2CppType.From(FindType(tname));
        if (to == typeof(Il2CppSystem.Object) && v is string str) return (Il2CppSystem.Object)(Il2CppSystem.String)str;
        if (v is Il2CppObjectBase ob && typeof(Il2CppObjectBase).IsAssignableFrom(to)) return Activator.CreateInstance(to, ob.Pointer);
        throw new Exception($"cannot convert {v.GetType().Name} to {to.Name}");
    }

    static object Index(object cur, object idx)
    {
        if (cur == null) throw new Exception("index on null");
        int i = System.Convert.ToInt32(idx);
        if (cur is Array a) return a.GetValue(i);
        if (cur is IList l) return l[i];
        var t = cur.GetType();
        var item = t.GetProperty("Item", All);
        if (item != null) return item.GetValue(cur, new object[] { i });
        var gi = t.GetMethod("get_Item", All);
        if (gi != null) return gi.Invoke(cur, new object[] { i });
        throw new Exception("not indexable: " + t.Name);
    }

    // ---------- formatting ----------
    public static string Show(object v, int depth = 0)
    {
        if (v == null) return "null";
        switch (v)
        {
            case string s: return "\"" + s + "\"";
            case bool b: return b ? "true" : "false";
            case float f: return f.ToString("0.###", CultureInfo.InvariantCulture);
            case double d: return d.ToString("0.###", CultureInfo.InvariantCulture);
            case Vector3 v3: return $"({v3.x:0.##},{v3.y:0.##},{v3.z:0.##})".Replace(',', ',');
            case Quaternion q: return $"euler{Show(q.eulerAngles)}";
            case Type t: return "type " + t.FullName;
            case Il2CppSystem.String ist: return "\"" + (string)ist + "\"";
        }
        var tt = v.GetType();
        if (tt.IsPrimitive || tt.IsEnum) return System.Convert.ToString(v, CultureInfo.InvariantCulture);
        if (v is UnityEngine.Object uo)
        {
            string nm; try { nm = uo.name; } catch { nm = "?"; }
            if (v is Component comp) { try { return $"{tt.Name}@{nm} pos{Show(comp.transform.position)}"; } catch { } }
            if (v is GameObject go) { try { return $"GO {nm} active={go.activeInHierarchy} pos{Show(go.transform.position)}"; } catch { } }
            return $"{tt.Name}@{nm}";
        }
        if (depth < 2)
        {
            // Reactive-ish wrappers: show their value
            foreach (var pn in new[] { "Value" })
            {
                var pr = tt.GetProperty(pn, BindingFlags.Public | BindingFlags.Instance);
                if (pr != null && pr.GetIndexParameters().Length == 0) { try { return tt.Name + "=" + Show(pr.GetValue(v), depth + 1); } catch { } }
            }
            var rp = tt.GetProperty("Reactive", BindingFlags.Public | BindingFlags.Instance);
            if (rp != null) { try { return tt.Name + "=" + Show(rp.GetValue(v), depth + 1); } catch { } }
            if (v is Array arr)
            {
                var sb = new StringBuilder($"[{arr.Length}]");
                for (int i = 0; i < Math.Min(arr.Length, 40); i++) sb.Append("\n  ").Append(i).Append(": ").Append(Show(arr.GetValue(i), depth + 1));
                return sb.ToString();
            }
            var cnt = tt.GetProperty("Count", BindingFlags.Public | BindingFlags.Instance) ?? tt.GetProperty("Length", BindingFlags.Public | BindingFlags.Instance);
            if (cnt != null) { try { return $"{tt.Name}[{cnt.GetValue(v)}]"; } catch { } }
        }
        try { return tt.Name + ":" + v; } catch { return tt.Name; }
    }

    public static string Members(object v)
    {
        var t = v as Type ?? v?.GetType() ?? throw new Exception("null");
        var sb = new StringBuilder(t.FullName + " : " + t.BaseType?.Name);
        foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).OrderBy(x => x.Name))
        {
            if (m.Name.StartsWith("NativeFieldInfoPtr") || m.Name.StartsWith("NativeMethodInfoPtr") || m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) continue;
            switch (m)
            {
                case PropertyInfo pi: sb.Append("\n  prop ").Append(pi.PropertyType.Name).Append(' ').Append(pi.Name); break;
                case FieldInfo fi: sb.Append("\n  field ").Append(fi.FieldType.Name).Append(' ').Append(fi.Name); break;
                case MethodInfo mi: sb.Append("\n  method ").Append(mi.ReturnType.Name).Append(' ').Append(mi.Name).Append('(').Append(string.Join(", ", mi.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name))).Append(')'); break;
            }
        }
        return sb.ToString();
    }
}
