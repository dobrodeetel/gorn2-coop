using System.Linq;
using UnityEngine;

namespace GornCoop;

/// Text on the desktop window (IMGUI draws to the monitor only, never into the headset).
public static class Hud
{
    static GUIStyle _small, _big;

    public static void Draw()
    {
        var joined = PartyMode.Slots.Where(s => s.Joined).ToList();
        if (joined.Count == 0) return;
        if (_small == null)
        {
            _small = new GUIStyle(); _small.fontSize = Mathf.Max(16, Screen.height / 40); _small.fontStyle = FontStyle.Bold;
            _small.normal.textColor = Color.white;
            _big = new GUIStyle(); _big.fontSize = Mathf.Max(28, Screen.height / 12); _big.fontStyle = FontStyle.Bold;
            _big.alignment = TextAnchor.MiddleCenter; _big.normal.textColor = Color.white;
        }
        if (Screens.Active)
        {
            // Split screen: each player's screen shows their own line, the headset's hearts and the dying timer.
            for (int i = 0; i < Screens.CellCount; i++)
            {
                var cell = Screens.CellPixels(i);
                var s = PartyMode.Slots[i];
                var t = new System.Text.StringBuilder();
                if (s.Joined)
                {
                    t.Append("Игрок ").Append(i + 1).Append(": ").Append(SlotText(s)).Append('\n');
                    t.Append("вид: ").Append(Screens.ViewNames[(int)s.View]).Append("  (Y — сменить)\n");
                    t.Append(Moves.HudLine(s)).Append('\n');
                }
                else t.Append("Экран ").Append(i + 1).Append(": свободен — подключите геймпад\n");
                if (PartyMode.VrHpMax > 0) t.Append("Шлем: ").Append(Hearts(PartyMode.VrHp, PartyMode.VrHpMax));
                Shadowed(new Rect(cell.x + 12, cell.y + 8, cell.width - 24, cell.height / 3f), t.ToString(), _small);
                if (PartyMode.VrDyingLeft >= 0f) DrawDying(cell);
            }
            // Thin lines between the screens.
            if (_white == null) { _white = new Texture2D(1, 1); _white.SetPixel(0, 0, Color.white); _white.Apply(); }
            var old = GUI.color; GUI.color = new Color(0, 0, 0, 0.9f);
            for (int i = 0; i < Screens.CellCount; i++)
            {
                var c = Screens.CellPixels(i);
                GUI.DrawTexture(new Rect(c.xMax - 1, c.y, 2, c.height), _white);
                GUI.DrawTexture(new Rect(c.x, c.yMax - 1, c.width, 2), _white);
            }
            GUI.color = old;
        }
        else
        {
            var lines = new System.Text.StringBuilder();
            if (PartyMode.VrHpMax > 0) lines.Append("Шлем: ").Append(Hearts(PartyMode.VrHp, PartyMode.VrHpMax)).Append('\n');
            foreach (var s in joined) lines.Append("Гладиатор ").Append(s.Index + 1).Append(": ").Append(SlotText(s)).Append('\n');
            Shadowed(new Rect(16, 12, Screen.width, Screen.height / 3f), lines.ToString(), _small);
            if (PartyMode.VrDyingLeft >= 0f) DrawDying(new Rect(0, 0, Screen.width, Screen.height));
        }

        if (PartyMode.MatchOver)
        {
            var r = new Rect(0, Screen.height * 0.3f, Screen.width, Screen.height * 0.3f);
            Shadowed(r, "ШЛЕМ ПОГИБ\nконец матча", _big);
        }
    }

    static Texture2D _white;
    static GUIStyle _mid;
    // A small panel at the top centre: the headset player is dying, how long is left, a shrinking bar.
    static void DrawDying(Rect area)
    {
        if (_white == null) { _white = new Texture2D(1, 1); _white.SetPixel(0, 0, Color.white); _white.Apply(); }
        if (_mid == null)
        {
            _mid = new GUIStyle(); _mid.fontSize = Mathf.Max(18, Screen.height / 32); _mid.fontStyle = FontStyle.Bold;
            _mid.alignment = TextAnchor.MiddleCenter; _mid.normal.textColor = new Color(1f, 0.35f, 0.3f);
        }
        float w = area.width * 0.5f, h = Mathf.Max(8f, area.height / 50f);
        float x = area.x + (area.width - w) / 2f, y = area.y + area.height * 0.1f;
        float lh = _mid.fontSize * 1.4f;
        Shadowed(new Rect(area.x, y, area.width, lh), $"ШЛЕМ УМИРАЕТ: {Mathf.CeilToInt(PartyMode.VrDyingLeft)} с — спасёт только убийство", _mid);
        y += lh + 4f;
        var old = GUI.color;
        GUI.color = new Color(0, 0, 0, 0.6f); GUI.DrawTexture(new Rect(x - 2, y - 2, w + 4, h + 4), _white);
        GUI.color = Color.Lerp(new Color(1f, 0.15f, 0.1f), new Color(1f, 0.78f, 0.15f), PartyMode.VrDyingFrac);
        GUI.DrawTexture(new Rect(x, y, w * Mathf.Clamp01(PartyMode.VrDyingFrac), h), _white);
        GUI.color = old;
    }

    static string Hearts(int hp, int max)
    {
        hp = Mathf.Clamp(hp, 0, max);
        return new string('♥', hp) + new string('·', max - hp) + $"  {hp}/{max}";
    }

    static string SlotText(PartyMode.Slot s)
    {
        if (PartyMode.MatchOver) return "победил";
        if (s.Root == null && s.Status == "waiting for the salute") return "выйдет, когда шлем поднимет кулак";
        if (s.Root == null) return s.Spawning ? "выходит на арену..." : "ждёт";
        if (s.DeadSince > 0)
        {
            float left = PartyMode.RespawnDelay - (Time.time - s.DeadSince);
            return left > 0 ? $"погиб, снова в бой через {Mathf.CeilToInt(left)} с" : "выходит на арену...";
        }
        return s.MoveSpeed != null ? "в бою" : "выходит на арену...";
    }

    static void Shadowed(Rect r, string text, GUIStyle st)
    {
        var white = st.normal.textColor;
        st.normal.textColor = new Color(0, 0, 0, 0.85f);
        GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, st);
        st.normal.textColor = white;
        GUI.Label(r, text, st);
    }
}
