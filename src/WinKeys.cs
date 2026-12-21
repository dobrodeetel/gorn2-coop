using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace GornCoop;

/// GORN 2 disables the Input System keyboard (Keyboard.current.enabled == false: it is a VR game), so keys are read
/// from Windows directly. They work whichever window is in front (SteamVR or another window may have the focus
/// while the headset player plays); menu keys are only read while the menu is open.
public static class WinKeys
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    static readonly Dictionary<int, bool> Was = new();
    static readonly Dictionary<int, int> PressedFrame = new();
    static int _frame = -1;
    static bool _front;
    static readonly uint MyPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

    public const int Up = 0x26, Down = 0x28, Left = 0x25, Right = 0x27, Enter = 0x0D, Space = 0x20, Esc = 0x1B, Back = 0x08,
        W = 0x57, A = 0x41, S = 0x53, D = 0x44;

    /// True on the frame the key went down.
    public static bool Pressed(int vk)
    {
        if (_frame != Time.frameCount)
        {
            _frame = Time.frameCount;
            try { GetWindowThreadProcessId(GetForegroundWindow(), out var pid); _front = pid == MyPid; } catch { _front = true; }
        }
        if (PressedFrame.TryGetValue(vk, out var f) && f == Time.frameCount) return true;
        bool down = (GetAsyncKeyState(vk) & 0x8000) != 0;
        Was.TryGetValue(vk, out var was);
        Was[vk] = down;
        if (down && !was) { PressedFrame[vk] = Time.frameCount; return true; }
        return false;
    }

    /// Virtual key code from a name: F1..F24, a letter or digit, or a few names (Insert, Home, Pause...). Default F8.
    public static int Parse(string name)
    {
        name = (name ?? "").Trim().ToUpperInvariant();
        if (name.Length >= 2 && name[0] == 'F' && int.TryParse(name.Substring(1), out var n) && n >= 1 && n <= 24) return 0x70 + n - 1;
        if (name.Length == 1 && (char.IsLetterOrDigit(name[0]))) return name[0];
        return name switch
        {
            "INSERT" => 0x2D, "HOME" => 0x24, "END" => 0x23, "PAGEUP" => 0x21, "PAGEDOWN" => 0x22, "PAUSE" => 0x13,
            "SCROLLLOCK" => 0x91, "TAB" => 0x09, "BACKQUOTE" => 0xC0, "NUMPAD0" => 0x60,
            _ => 0x77,
        };
    }
}
