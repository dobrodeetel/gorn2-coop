using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace GornCoop;

/// A small menu on the monitor: F8 or Select/Share on a gamepad opens it.
/// Up/down picks a line, left/right changes a value, Enter / cross runs it, Esc / circle closes.
public static class Menu
{
    public static bool Open;
    static float _closedAt = -10f;
    static int _sel;
    static float _repeatAt;
    static GUIStyle _title, _item, _hint;
    static Texture2D _bg;

    /// Gamepad input goes to the menu, not to the gladiator (and a moment after closing, so the
    /// "confirm" press does not become a swing).
    public static bool BlocksInput => Open || Time.unscaledTime - _closedAt < 0.4f;

    static readonly (string scene, string name)[] Arenas =
    {
        ("FleshArenaCustom", "Плоть"), ("BloodArenaCustom", "Кровь"), ("BoneArenaCustom", "Кости"),
        ("BrainArenaCustom", "Мозг"), ("GutsArenaCustom", "Кишки"), ("OGArenaCustom", "Классика"),
    };

    sealed class Item { public Func<string> Text; public Action Run; public Action<int> Change; }

    static int _page;   // 0 main (F8), 1 screens (F7)

    static List<Item> Items() => _page == 1 ? ScreenItems() : MainItems();

    static List<Item> ScreenItems()
    {
        int n = Screens.Layouts.Length;
        var l = new List<Item>
        {
            new Item { Text = () => "Раскладка:  < " + Screens.Layouts[Screens.LayoutIndex].name + " >", Change = d => { Screens.Layout.Value = ((Screens.LayoutIndex + d) % n + n) % n; Save(); }, Run = () => { Screens.Layout.Value = (Screens.LayoutIndex + 1) % n; Save(); } },
            new Item { Text = () => { var (_, _, w, h) = Screens.Desktop(); return "Окно на все мониторы:  " + (Screens.SpanMonitors.Value ? "да" : "нет") + $"   (мониторов: {Screens.MonitorCount()}, всего {w}×{h})"; }, Change = _ => Flip(Screens.SpanMonitors), Run = () => Flip(Screens.SpanMonitors) },
            new Item { Text = () => "Вид у нового игрока:  < " + Screens.ViewNames[Mathf.Clamp(Screens.DefaultView.Value, 0, 2)] + " >", Change = d => { Screens.DefaultView.Value = ((Screens.DefaultView.Value + d) % 3 + 3) % 3; Save(); }, Run = () => { Screens.DefaultView.Value = (Screens.DefaultView.Value + 1) % 3; Save(); } },
            new Item { Text = () => "Геймпады (Enter — играет / не играет):", Run = () => { } },
        };
        var pads = Pads.All();
        foreach (var g in pads)
        {
            var pad = g;
            l.Add(new Item { Text = () => "   " + PartyMode.PadLine(pad), Run = () => Pads.SetIgnored(pad, !Pads.Ignored(pad), "screens menu"), Change = _ => Pads.SetIgnored(pad, !Pads.Ignored(pad), "screens menu") });
        }
        if (pads.Count == 0) l.Add(new Item { Text = () => "   геймпадов не видно", Run = () => { } });
        l.Add(new Item { Text = () => "◂ Назад в главное меню", Run = () => { _page = 0; _sel = 0; } });
        l.Add(new Item { Text = () => "Закрыть меню", Run = Close });
        return l;
    }

    // The screens page draws the chosen layout over the whole window at its real size, with who plays where.
    static GUIStyle _cellText;
    static void DrawLayoutPreview()
    {
        if (_cellText == null) { _cellText = new GUIStyle(); _cellText.fontSize = Mathf.Max(20, Screen.height / 18); _cellText.fontStyle = FontStyle.Bold; _cellText.normal.textColor = new Color(1f, 0.85f, 0.4f); _cellText.wordWrap = true; }
        var cells = Screens.Layouts[Screens.LayoutIndex].cells.Length;
        var old = GUI.color;
        for (int i = 0; i < cells; i++)
        {
            var c = Screens.CellPixels(i);
            GUI.color = new Color(1f, 0.85f, 0.4f, 0.9f);
            float b = Mathf.Max(3f, Screen.height / 200f);
            GUI.DrawTexture(new Rect(c.x, c.y, c.width, b), _frame);
            GUI.DrawTexture(new Rect(c.x, c.yMax - b, c.width, b), _frame);
            GUI.DrawTexture(new Rect(c.x, c.y, b, c.height), _frame);
            GUI.DrawTexture(new Rect(c.xMax - b, c.y, b, c.height), _frame);
            GUI.color = old;
            GUI.Label(new Rect(c.x + b * 4, c.y + c.height * 0.3f, c.width - b * 8, c.height / 2), "ЭКРАН " + (i + 1) + "\n" + PartyMode.ScreenOwner(i), _cellText);
        }
        GUI.color = old;
    }
    static Texture2D _frame;

    static List<Item> MainItems() => new()
    {
        new Item { Text = () => PartyMode.InParty ? "Новый раунд" : "Начать бой", Run = () => { Close(); PartyMode.StartParty(reload: PartyMode.InParty); } },
        new Item { Text = () => "Арена: " + PartyMode.ChosenArenaTitle() + "  (меняется в «Пользовательской игре» в Хабе)", Change = d => { }, Run = () => { } },
        new Item { Text = () => "Проход с оружием:  " + (PartyMode.Settings.Corridor.Value ? "да" : "нет, сразу на арену"), Change = _ => Flip(PartyMode.Settings.Corridor), Run = () => Flip(PartyMode.Settings.Corridor) },
        new Item { Text = () => "Волны врагов:  " + (PartyMode.Settings.NoEnemyWaves.Value ? "нет" : "есть"), Change = _ => Flip(PartyMode.Settings.NoEnemyWaves), Run = () => Flip(PartyMode.Settings.NoEnemyWaves) },
        new Item { Text = () => "Респавн игроков:  < " + Mathf.RoundToInt(PartyMode.RespawnDelay) + " с >", Change = d => Respawn(d), Run = () => Respawn(1) },
        new Item { Text = () => "Скорость гладиаторов игроков:  < " + PartyMode.Settings.AnimSpeed.Value.ToString("0.0") + " >", Change = d => Step(PartyMode.Settings.AnimSpeed, d, 0.1f, 1f, 2.5f), Run = () => Step(PartyMode.Settings.AnimSpeed, 1, 0.1f, 1f, 2.5f) },
        new Item { Text = () => "Поворот гладиаторов игроков:  < " + PartyMode.Settings.TurnBoost.Value.ToString("0.0") + " >", Change = d => Step(PartyMode.Settings.TurnBoost, d, 0.5f, 1f, 5f), Run = () => Step(PartyMode.Settings.TurnBoost, 1, 0.5f, 1f, 5f) },
        new Item { Text = () => PartyMode.Settings.DyingStep.Value <= 0f ? "Умирание шлема:  < как в игре >" : "Умирание шлема:  < каждый раз на " + PartyMode.Settings.DyingStep.Value.ToString("0.#") + " с короче, не меньше " + PartyMode.Settings.DyingMin.Value.ToString("0.#") + " с >", Change = d => Step(PartyMode.Settings.DyingStep, d, 0.5f, 0f, 3f), Run = () => Step(PartyMode.Settings.DyingStep, 1, 0.5f, 0f, 3f) },
        new Item { Text = () => "Экраны игроков (F7) ▸", Run = () => { _page = 1; _sel = 0; } },
        new Item { Text = () => PartyMode.InParty ? "Закончить и в Хаб" : "", Run = () => { Close(); if (PartyMode.InParty) PartyMode.EndParty(); } },
        new Item { Text = () => "Закрыть меню", Run = Close },
    };

    static string ArenaName() => Arenas.FirstOrDefault(a => a.scene == PartyMode.Settings.Arena.Value).name ?? PartyMode.Settings.Arena.Value;

    static void CycleArena(int d)
    {
        int i = Array.FindIndex(Arenas, a => a.scene == PartyMode.Settings.Arena.Value);
        i = ((i < 0 ? 0 : i + d) % Arenas.Length + Arenas.Length) % Arenas.Length;
        PartyMode.Settings.Arena.Value = Arenas[i].scene;
        Save();
    }

    // Step a number setting by d, wrapping around at the ends.
    static void Step(MelonLoader.MelonPreferences_Entry<float> e, int d, float step, float min, float max)
    {
        float v = Mathf.Round((e.Value + (d == 0 ? 1 : Math.Sign(d)) * step) / step) * step;
        if (v > max + 1e-4f) v = min; if (v < min - 1e-4f) v = max;
        e.Value = v; Save();
    }

    static void Respawn(int d)
    {
        int v = Mathf.RoundToInt(PartyMode.RespawnDelay) + (d == 0 ? 1 : Math.Sign(d));
        if (v > 5) v = 0; if (v < 0) v = 5;
        PartyMode.Settings.RespawnSeconds.Value = v; Save();
    }

    static void Flip(MelonLoader.MelonPreferences_Entry<bool> e) { e.Value = !e.Value; Save(); }
    static void Save() { try { MelonLoader.MelonPreferences.Save(); } catch { } }

    public static void Toggle(int page = 0)
    {
        if (Open && _page == page) { Close(); return; }
        Open = true; _page = page; _sel = 0;
        Mod.I.LoggerInstance.Msg("menu: open" + (page == 1 ? " (screens)" : ""));
    }
    static void Close() { if (!Open) return; Open = false; _closedAt = Time.unscaledTime; }

    static int _injDy, _injDx; static bool _injOk, _injBack;
    /// Bridge/tests: press a menu button as if it came from a keyboard or gamepad.
    public static string Inject(string what)
    {
        switch (what)
        {
            case "toggle": Toggle(); break;
            case "screens": Toggle(1); break;
            case "up": _injDy = -1; break;
            case "down": _injDy = 1; break;
            case "left": _injDx = -1; break;
            case "right": _injDx = 1; break;
            case "ok": _injOk = true; break;
            case "back": _injBack = true; break;
            default: return "menu: toggle|up|down|left|right|ok|back";
        }
        return "menu open=" + Open + " sel=" + _sel;
    }

    public static string Report() => "open=" + Open + " sel=" + _sel + "\n" + string.Join("\n", Items().Select((it, i) => (i == _sel ? "> " : "  ") + it.Text()));

    /// Read menu keys (called every frame from PartyMode.Update).
    public static void Poll()
    {
        if (!Open) { _injDy = _injDx = 0; _injOk = _injBack = false; return; }
        var items = Items();
        int dy = _injDy, dx = _injDx; bool ok = _injOk, back = _injBack;
        _injDy = _injDx = 0; _injOk = _injBack = false;
        if (WinKeys.Pressed(WinKeys.Up) || WinKeys.Pressed(WinKeys.W)) dy = -1;
        if (WinKeys.Pressed(WinKeys.Down) || WinKeys.Pressed(WinKeys.S)) dy = 1;
        if (WinKeys.Pressed(WinKeys.Left) || WinKeys.Pressed(WinKeys.A)) dx = -1;
        if (WinKeys.Pressed(WinKeys.Right) || WinKeys.Pressed(WinKeys.D)) dx = 1;
        ok |= WinKeys.Pressed(WinKeys.Enter) | WinKeys.Pressed(WinKeys.Space);
        back |= WinKeys.Pressed(WinKeys.Esc) | WinKeys.Pressed(WinKeys.Back);
        foreach (var g in Gamepad.all)
        {
            if (!g.added) continue;
            if (g.dpad.up.wasPressedThisFrame) dy = -1;
            if (g.dpad.down.wasPressedThisFrame) dy = 1;
            if (g.dpad.left.wasPressedThisFrame) dx = -1;
            if (g.dpad.right.wasPressedThisFrame) dx = 1;
            // The stick works too, with a repeat delay.
            var st = g.leftStick.ReadValue();
            if (st.magnitude > 0.6f && Time.unscaledTime >= _repeatAt)
            {
                if (Mathf.Abs(st.y) > Mathf.Abs(st.x)) dy = st.y > 0 ? -1 : 1; else dx = st.x > 0 ? 1 : -1;
                _repeatAt = Time.unscaledTime + 0.3f;
            }
            else if (st.magnitude < 0.3f) _repeatAt = 0;
            ok |= g.buttonSouth.wasPressedThisFrame || g.startButton.wasPressedThisFrame;
            back |= g.buttonEast.wasPressedThisFrame;
        }
        if (dy != 0)
        {
            // Skip blank lines (an item that has nothing to say right now).
            for (int n = 0; n < items.Count; n++)
            {
                _sel = (_sel + dy + items.Count) % items.Count;
                if (items[_sel].Text() != "") break;
            }
        }
        _sel = Mathf.Clamp(_sel, 0, items.Count - 1);
        if (dx != 0) items[_sel].Change?.Invoke(dx);
        if (ok) items[_sel].Run?.Invoke();
        else if (back) Close();
    }

    public static void Draw()
    {
        if (!Open) return;
        if (_title == null)
        {
            int fs = Mathf.Max(18, Screen.height / 30);
            _title = new GUIStyle(); _title.fontSize = fs + 6; _title.fontStyle = FontStyle.Bold; _title.normal.textColor = new Color(1f, 0.85f, 0.4f);
            _item = new GUIStyle(); _item.fontSize = fs; _item.normal.textColor = Color.white;
            _hint = new GUIStyle(); _hint.fontSize = Mathf.Max(12, fs * 2 / 3); _hint.normal.textColor = new Color(1, 1, 1, 0.7f); _hint.wordWrap = true;
            _bg = new Texture2D(1, 1); _bg.SetPixel(0, 0, new Color(0, 0, 0, 0.75f)); _bg.Apply();
        }
        if (_frame == null) { _frame = new Texture2D(1, 1); _frame.SetPixel(0, 0, Color.white); _frame.Apply(); }
        if (_page == 1) DrawLayoutPreview();
        var items = Items().Where(i => true).ToList();
        float lh = _item.fontSize * 1.6f;
        float w = Mathf.Min(Screen.width * 0.8f, _item.fontSize * 34f), h = lh * (items.Count + 3.2f);
        var r = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
        GUI.DrawTexture(r, _bg);
        float x = r.x + lh * 0.8f, y = r.y + lh * 0.5f;
        GUI.Label(new Rect(x, y, w, lh), _page == 1 ? "GornCoop — экраны игроков" : "GornCoop — бой с геймпадом", _title);
        y += lh * 1.4f;
        for (int i = 0; i < items.Count; i++)
        {
            var t = items[i].Text();
            if (t == "") { y += lh; continue; }
            _item.normal.textColor = i == _sel ? new Color(1f, 0.85f, 0.4f) : Color.white;
            GUI.Label(new Rect(x, y, w, lh), (i == _sel ? "▶ " : "   ") + t, _item);
            y += lh;
        }
        _item.normal.textColor = Color.white;
        GUI.Label(new Rect(x, y + lh * 0.2f, w - lh, lh * 1.5f), "Стрелки / крестовина — выбор, Enter / крестик — да, Esc / кружок — закрыть", _hint);
    }
}
