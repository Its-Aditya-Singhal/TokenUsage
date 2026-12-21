using System;
using System.ComponentModel;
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
/// A transparent, always-on-top window along the right edge of the primary screen.
/// It ignores the mouse (clicks fall through) until the pointer reaches the notch.
/// </summary>
public sealed class MainWindow : Window
{
    readonly AppModel model;
    readonly Animator anim = new();
    readonly NotchView notch;
    readonly SettingsPanel settings;
    readonly Spring settingsT;
    readonly ScaleTransform settingsScale = new(0.08, 0.08);
    readonly DispatcherTimer poll;
    IntPtr hwnd;
    bool clickThrough = true;
    bool canActivate;
    AppModel.Phase lastPhase = AppModel.Phase.Collapsed;

    public MainWindow(AppModel model)
    {
        this.model = model;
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

        var root = new Canvas { Width = Layout.W, Height = Layout.H, ClipToBounds = true };
        notch = new NotchView(model, anim);
        notch.MouseLeftButtonUp += (_, e) =>
        {
            if (model.Click(e.GetPosition(notch))) e.Handled = true;
        };
        root.Children.Add(notch);

        settings = new SettingsPanel(model)
        {
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            RenderTransformOrigin = new Point(1, 1),
            RenderTransform = settingsScale,
        };
        var sr = model.Layout.SettingsRect;
        Canvas.SetLeft(settings, sr.Left);
        Canvas.SetTop(settings, sr.Top);
        root.Children.Add(settings);
        Content = root;

        settingsT = anim.Make(0, 0.36, 0.86);
        anim.Frame += ApplySettingsTransition;

        model.Changed += OnModelChanged;
        model.DraftReplaced += settings.Rebuild;

        PreviewKeyDown += (_, e) =>
        {
            if (model.CurrentPhase != AppModel.Phase.Settings) return;
            if (e.Key == Key.Escape)
            {
                model.CloseSettings();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                // Commit the field being edited, then save.
                Keyboard.ClearFocus();
                settings.Save();
                e.Handled = true;
            }
        };

        poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        poll.Tick += (_, _) => Poll();

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            SetExStyle(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED, true);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            Place();
        };
        Loaded += (_, _) => poll.Start();
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        };
    }

    // MARK: placement

    void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) Place();
    }

    void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(Place));

    /// <summary>Right edge of the primary screen, with the tab a little above the middle.</summary>
    void Place()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Layout.W;
        var top = wa.Top + wa.Height * 0.46 - Layout.TabCY;
        Top = Math.Max(wa.Top, Math.Min(top, wa.Bottom - Layout.H));
    }

    // MARK: state

    void OnModelChanged()
    {
        notch.Update();
        var phase = model.CurrentPhase;
        if (phase != lastPhase)
        {
            if (phase == AppModel.Phase.Settings)
            {
                settings.Visibility = Visibility.Visible;
                anim.Set(settingsT, 1);
                AllowActivation(true);
            }
            else if (lastPhase == AppModel.Phase.Settings)
            {
                anim.Set(settingsT, 0);
                AllowActivation(false);
            }
            lastPhase = phase;
        }
        settings.ModelChanged();
        Poll();
    }

    void ApplySettingsTransition()
    {
        var t = settingsT.Value;
        var s = 0.08 + 0.92 * t;
        settingsScale.ScaleX = settingsScale.ScaleY = s;
        settings.Opacity = Math.Clamp(t, 0, 1);
        if (t < 0.01 && settingsT.Target == 0) settings.Visibility = Visibility.Collapsed;
    }

    /// <summary>The settings panel has text fields, so the window may take focus only while it is open.</summary>
    void AllowActivation(bool on)
    {
        canActivate = on;
        SetExStyle(WS_EX_NOACTIVATE, !on);
        if (on)
        {
            Activate();
        }
    }

    // MARK: mouse

    bool polling;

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
        Point p;
        try
        {
            p = PointFromScreen(new Point(pt.X, pt.Y));
        }
        catch (InvalidOperationException)
        {
            return;
        }
        var result = model.HandleMouse(p);
        SetClickThrough(!result.Interactive);
        // Poll faster while the notch is open, so hover tracks the pointer closely.
        var interval = model.CurrentPhase == AppModel.Phase.Collapsed ? 40 : 15;
        if ((int)poll.Interval.TotalMilliseconds != interval) poll.Interval = TimeSpan.FromMilliseconds(interval);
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetCursorPos(out POINT p);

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
