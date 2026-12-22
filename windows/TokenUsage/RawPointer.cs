using System;
using System.Runtime.InteropServices;

namespace TokenUsage;

/// <summary>
/// Learns that the mouse did something without polling. Only the arrival of WM_INPUT is used:
/// no input data (positions, buttons, keys) is read. The position comes from GetCursorPos.
/// </summary>
public sealed class RawPointer
{
    public const int WM_INPUT = 0x00FF;
    const uint RIDEV_REMOVE = 0x00000001;
    const uint RIDEV_INPUTSINK = 0x00000100;

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);

    /// <summary>True once a WM_INPUT message has arrived, so raw input works on this machine.</summary>
    public bool Seen { get; private set; }

    public bool Registered { get; private set; }

    public bool Register(IntPtr hwnd)
    {
        if (Registered || hwnd == IntPtr.Zero) return Registered;
        var dev = new[] { new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_INPUTSINK, Target = hwnd } };
        Registered = RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        return Registered;
    }

    public void Unregister()
    {
        if (!Registered) return;
        var dev = new[] { new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_REMOVE, Target = IntPtr.Zero } };
        RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        Registered = false;
    }

    /// <summary>Call from the window hook. Never marks the message handled, so Windows still cleans it up.</summary>
    public bool IsInput(int msg)
    {
        if (msg != WM_INPUT) return false;
        Seen = true;
        return true;
    }
}
