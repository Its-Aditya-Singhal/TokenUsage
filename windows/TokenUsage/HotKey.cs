using System;
using System.Runtime.InteropServices;

namespace TokenUsage;

/// <summary>The global shortcut Ctrl+Alt+Shift+T. Registration fails when another app already owns it.</summary>
public sealed class HotKey
{
    public const int WM_HOTKEY = 0x0312;
    public const string Keys = "Ctrl+Alt+Shift+T";

    const int Id = 0x5455;
    const uint MOD_ALT = 0x0001;
    const uint MOD_CONTROL = 0x0002;
    const uint MOD_SHIFT = 0x0004;
    const uint MOD_NOREPEAT = 0x4000;
    const uint VK_T = 0x54;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    IntPtr owner;

    public bool Registered => owner != IntPtr.Zero;

    public bool Register(IntPtr hwnd)
    {
        if (Registered) return true;
        if (hwnd == IntPtr.Zero) return false;
        if (!RegisterHotKey(hwnd, Id, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_T)) return false;
        owner = hwnd;
        return true;
    }

    public void Unregister()
    {
        if (!Registered) return;
        UnregisterHotKey(owner, Id);
        owner = IntPtr.Zero;
    }

    public static bool IsHotKey(int msg, IntPtr wParam) => msg == WM_HOTKEY && wParam.ToInt64() == Id;
}
