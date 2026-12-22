using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TokenUsage;

/// <summary>
/// A transparent, always-on-top window along the right edge of a screen.
/// It ignores the mouse (clicks fall through) until the pointer reaches the notch.
/// </summary>
public sealed class MainWindow : Window
{
    /// <summary>A panel that scales and fades in front of the gear.</summary>
    sealed class PanelFx
    {
        public FrameworkElement El = null!;
        public Spring T = null!;
        public ScaleTransform Scale = null!;
    }

    const double IdleStopSeconds = 0.2;

    readonly AppModel model;
    readonly Animator anim = new();
    readonly NotchView notch;
    readonly SettingsPanel settings;
    readonly InsightsPanel insights;
    readonly PanelFx settingsFx, insightsFx;
    readonly DispatcherTimer poll;
    readonly DispatcherTimer fallback;
    readonly RawPointer raw = new();
    readonly HotKey hotkey = new();
    readonly Canvas root;
    readonly ScaleTransform fit = new(1, 1);
    IntPtr hwnd;
    IntPtr prevForeground;
    bool clickThrough = true;
    bool canActivate;
    bool polling;
    AppModel.Phase lastPhase = AppModel.Phase.Collapsed;
    ScreenChoice lastScreen;

    // Pointer tracking: the 15 ms timer runs only while the pointer moves.
    long lastActivityTicks;
    long recheckAt;
    POINT lastPos;
    bool hasLastPos;
    IntPtr currentMonitor;

    public MainWindow(AppModel model)
    {
        this.model = model;
        anim.Instant = !SystemParameters.ClientAreaAnimation;
        lastScreen = model.Settings.Screen;

        Title = "Token Usage";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Layout.W;
        Height = Layout.H;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        root = new Canvas
        {
            Width = Layout.W,
            Height = Layout.H,
            ClipToBounds = true,
            LayoutTransform = fit,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        notch = new NotchView(model, anim);
        notch.MouseLeftButtonUp += (_, e) =>
        {
            if (model.Click(e.GetPosition(notch))) e.Handled = true;
        };
        root.Children.Add(notch);

        settings = new SettingsPanel(model);
        settingsFx = MakeFx(settings);
        root.Children.Add(settings);

        insights = new InsightsPanel();
        insights.PeriodPicked += model.SetPeriod;
        insights.CloseRequested += model.CloseInsights;
        insightsFx = MakeFx(insights);
        root.Children.Add(insights);
        Content = root;

        anim.Frame += ApplyPanels;

        model.Changed += OnModelChanged;
        model.DraftReplaced += settings.Rebuild;

        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += (_, _) =>
        {
            // An outside click closes Insights and ends a held-open sidebar; the pointer's buttons are never read.
            // Settings stays open so a half-typed rate is not lost.
            if (model.CurrentPhase == AppModel.Phase.Insights) model.CloseInsights();
            if (model.Held && model.CurrentPhase == AppModel.Phase.Sidebar) model.EndHold();
        };

        poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        poll.Tick += (_, _) => OnPollTick();
        fallback = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        fallback.Tick += (_, _) => OnFallbackTick();

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            SetExStyle(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED, true);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            raw.Register(hwnd);
            Place(ChooseMonitor());
            SyncHotKey();
        };
        Loaded += (_, _) =>
        {
            Place(ChooseMonitor()); // showing the window can apply WPF's own size once more
            // Raw input normally wakes the timer; until it has delivered anything, check once a second.
            if (!raw.Seen) fallback.Start();
        };
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            model.Changed -= OnModelChanged;
            poll.Stop();
            fallback.Stop();
            raw.Unregister();
            hotkey.Unregister();
        };
    }

    PanelFx MakeFx(FrameworkElement el)
    {
        var scale = new ScaleTransform(0.08, 0.08);
        el.Visibility = Visibility.Collapsed;
        el.Opacity = 0;
        el.RenderTransformOrigin = new Point(1, 1);
        el.RenderTransform = scale;
        return new PanelFx { El = el, Scale = scale, T = anim.Make(0, 0.36, 0.86) };
    }

    // MARK: placement

    void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea))
            Dispatcher.BeginInvoke(new Action(() => Place(ChooseMonitor())));
        else if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            anim.Instant = !SystemParameters.ClientAreaAnimation;
    }

    // Raised on another thread.
    void OnDisplayChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(() => Place(ChooseMonitor())));

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // Windows moves the window itself when the DPI changes; put it back where we want it.
        Dispatcher.BeginInvoke(new Action(() => Place(currentMonitor)));
    }

    /// <summary>The primary screen, or the one under the pointer when that is chosen and the sidebar is collapsed.</summary>
    IntPtr ChooseMonitor()
    {
        if (model.Settings.Screen == ScreenChoice.Pointer)
        {
            // An open sidebar never jumps to another screen.
            if (model.CurrentPhase != AppModel.Phase.Collapsed && IsMonitor(currentMonitor)) return currentMonitor;
            if (GetCursorPos(out var pt)) return MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        }
        return MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
    }

    static bool IsMonitor(IntPtr mon)
    {
        if (mon == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(mon, ref mi);
    }

    /// <summary>Right edge of the chosen screen's work area, with the tab a little above the middle. Sized in pixels for that screen's DPI.</summary>
    void Place(IntPtr monitor)
    {
        if (hwnd == IntPtr.Zero || monitor == IntPtr.Zero) return;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref mi)) return;
        currentMonitor = monitor;

        double dpi = 96 * VisualTreeHelper.GetDpi(this).DpiScaleX;
        try
        {
            if (GetDpiForMonitor(monitor, 0, out var dx, out _) == 0 && dx > 0) dpi = dx;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }

        var scale = dpi / 96.0;
        var work = mi.rcWork;
        // On a short screen everything shrinks a little instead of running off the bottom.
        var shrink = Math.Clamp((work.Bottom - work.Top) / (Layout.H * scale), 0.5, 1);
        if (Math.Abs(fit.ScaleX - shrink) > 0.001) fit.ScaleX = fit.ScaleY = shrink;
        scale *= shrink;
        var w = (int)Math.Round(Layout.W * scale);
        var h = (int)Math.Round(Layout.H * scale);
        var left = work.Right - w;
        var top = (int)Math.Round(work.Top + (work.Bottom - work.Top) * 0.46 - Layout.TabCY * scale);
        top = Math.Max(work.Top, Math.Min(top, work.Bottom - h));

        if (GetWindowRect(hwnd, out var now) && now.Left == left && now.Top == top &&
            now.Right - now.Left == w && now.Bottom - now.Top == h) return;
        SetWindowPos(hwnd, HWND_TOPMOST, left, top, w, h, SWP_NOACTIVATE);
    }

    // MARK: state

    void OnModelChanged()
    {
        var phase = model.CurrentPhase;
        notch.Update();
        if (phase != AppModel.Phase.Collapsed) PlacePanels();

        if (phase != lastPhase)
        {
            if (phase == AppModel.Phase.Settings) ShowFx(settingsFx);
            else if (lastPhase == AppModel.Phase.Settings) HideFx(settingsFx);

            if (phase == AppModel.Phase.Insights)
            {
                ShowFx(insightsFx);
                UpdateInsights();
                insights.Opened(!anim.Instant);
            }
            else if (lastPhase == AppModel.Phase.Insights) HideFx(insightsFx);
            lastPhase = phase;
        }
        else if (phase == AppModel.Phase.Insights)
        {
            UpdateInsights();
        }

        // Text fields and Esc need the window to take focus while a panel is open or the sidebar is held.
        var wantActive = phase == AppModel.Phase.Settings || phase == AppModel.Phase.Insights || model.Held;
        if (wantActive != canActivate) AllowActivation(wantActive);

        SyncHotKey(); // first, so the settings panel shows this change's conflict state
        settings.ModelChanged();
        if (model.Settings.Screen != lastScreen)
        {
            lastScreen = model.Settings.Screen;
            Place(ChooseMonitor());
        }
        Poll();
    }

    void UpdateInsights() =>
        insights.Update(model.CurrentInsights, model.AllRows, model.Settings.Symbol, model.Settings.Mode, model.Scanning);

    void PlacePanels()
    {
        var L = model.Layout;
        var sr = L.SettingsRect;
        Canvas.SetLeft(settings, sr.Left);
        Canvas.SetTop(settings, sr.Top);
        var ir = L.InsightsRect;
        Canvas.SetLeft(insights, ir.Left);
        Canvas.SetTop(insights, ir.Top);
    }

    void ShowFx(PanelFx fx)
    {
        fx.El.Visibility = Visibility.Visible;
        anim.Set(fx.T, 1);
    }

    void HideFx(PanelFx fx) => anim.Set(fx.T, 0);

    void ApplyPanels()
    {
        ApplyFx(settingsFx);
        ApplyFx(insightsFx);
    }

    static void ApplyFx(PanelFx fx)
    {
        var t = fx.T.Value;
        var s = 0.08 + 0.92 * t;
        fx.Scale.ScaleX = fx.Scale.ScaleY = s;
        fx.El.Opacity = Math.Clamp(t, 0, 1);
        if (t < 0.01 && fx.T.Target == 0) fx.El.Visibility = Visibility.Collapsed;
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var phase = model.CurrentPhase;
        if (e.Key == Key.Escape)
        {
            if (phase == AppModel.Phase.Settings) model.CloseSettings();
            else if (phase == AppModel.Phase.Insights) model.CloseInsights();
            else if (model.Held) model.EndHold();
            else return;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && phase == AppModel.Phase.Settings)
        {
            // Commit the field being edited, then save.
            Keyboard.ClearFocus();
            settings.Save();
            e.Handled = true;
        }
    }

    /// <summary>The panels have text fields and buttons, so the window may take focus only while one is open.</summary>
    void AllowActivation(bool on)
    {
        canActivate = on;
        SetExStyle(WS_EX_NOACTIVATE, !on);
        if (!on)
        {
            // Hand the keyboard back to the program that had it, unless the user already clicked elsewhere.
            if (prevForeground != IntPtr.Zero && GetForegroundWindow() == hwnd && IsWindow(prevForeground))
                SetForegroundWindow(prevForeground);
            prevForeground = IntPtr.Zero;
        }
        else
        {
            var front = GetForegroundWindow();
            prevForeground = front == hwnd ? IntPtr.Zero : front;
            Activate();
            if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
            Focus();
        }
    }

    void SyncHotKey()
    {
        if (hwnd == IntPtr.Zero) return;
        if (model.Settings.Hotkey)
        {
            if (!hotkey.Registered) model.HotkeyConflict = !hotkey.Register(hwnd);
        }
        else
        {
            if (hotkey.Registered) hotkey.Unregister();
            model.HotkeyConflict = false;
        }
    }

    // MARK: pointer

    static double Seconds(long ticks) => (double)ticks / Stopwatch.Frequency;

    /// <summary>Raw input said the pointer moved: run the 15 ms timer until it has been still for a moment.</summary>
    void WakePointer()
    {
        lastActivityTicks = Stopwatch.GetTimestamp();
        if (!poll.IsEnabled) poll.Start();
    }

    void OnPollTick()
    {
        Poll();
        var now = Stopwatch.GetTimestamp();
        if (now >= recheckAt && Seconds(now - lastActivityTicks) > IdleStopSeconds) poll.Stop();
    }

    void OnFallbackTick()
    {
        if (raw.Seen)
        {
            fallback.Stop();
            return;
        }
        if (!GetCursorPos(out var pt)) return;
        if (!hasLastPos || pt.X != lastPos.X || pt.Y != lastPos.Y) WakePointer();
    }

    void Poll()
    {
        if (polling || hwnd == IntPtr.Zero || !GetCursorPos(out var pt)) return;
        polling = true;
        try
        {
            PollAt(pt);
        }
        finally
        {
            polling = false;
        }
    }

    void PollAt(POINT pt)
    {
        var now = Stopwatch.GetTimestamp();
        if (!hasLastPos || pt.X != lastPos.X || pt.Y != lastPos.Y)
        {
            lastPos = pt;
            hasLastPos = true;
            lastActivityTicks = now;
        }

        // Follow the pointer to another screen, but only while collapsed so an open sidebar never jumps.
        if (model.Settings.Screen == ScreenChoice.Pointer && model.CurrentPhase == AppModel.Phase.Collapsed)
        {
            var mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero && mon != currentMonitor)
            {
                Place(mon);
                return; // the window moved; the next tick reads the pointer in its new place
            }
        }

        Point p;
        try
        {
            p = root.PointFromScreen(new Point(pt.X, pt.Y));
        }
        catch (InvalidOperationException)
        {
            return;
        }
        var result = model.HandleMouse(p);
        SetClickThrough(!result.Interactive);
        if (result.Recheck is double secs)
        {
            recheckAt = now + (long)(secs * Stopwatch.Frequency);
            if (!poll.IsEnabled) poll.Start();
        }
        else
        {
            recheckAt = 0;
        }
    }

    void SetClickThrough(bool on)
    {
        if (on == clickThrough) return;
        clickThrough = on;
        SetExStyle(WS_EX_TRANSPARENT, on);
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x0021;
        const int MA_NOACTIVATE = 3;
        if (raw.IsInput(msg))
        {
            // Not marked handled: Windows still needs its default processing of the message.
            WakePointer();
            return IntPtr.Zero;
        }
        if (HotKey.IsHotKey(msg, wParam))
        {
            handled = true;
            model.ToggleHeld();
            return IntPtr.Zero;
        }
        if (msg == WM_MOUSEACTIVATE && !canActivate)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    // MARK: Win32

    const int GWL_EXSTYLE = -20;
    const long WS_EX_TRANSPARENT = 0x00000020;
    const long WS_EX_TOOLWINDOW = 0x00000080;
    const long WS_EX_LAYERED = 0x00080000;
    const long WS_EX_NOACTIVATE = 0x08000000;
    const uint MONITOR_DEFAULTTOPRIMARY = 1;
    const uint MONITOR_DEFAULTTONEAREST = 2;
    const uint SWP_NOACTIVATE = 0x0010;
    static readonly IntPtr HWND_TOPMOST = new(-1);

    void SetExStyle(long bits, bool on)
    {
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        var next = on ? style | bits : style & ~bits;
        if (next != style) SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(next));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowRect(IntPtr h, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr h, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetForegroundWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsWindow(IntPtr h);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr64(IntPtr h, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong32(IntPtr h, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr64(IntPtr h, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong32(IntPtr h, int index, int value);

    static IntPtr GetWindowLongPtr(IntPtr h, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(h, index) : new IntPtr(GetWindowLong32(h, index));

    static void SetWindowLongPtr(IntPtr h, int index, IntPtr value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(h, index, value);
        else SetWindowLong32(h, index, value.ToInt32());
    }
}
