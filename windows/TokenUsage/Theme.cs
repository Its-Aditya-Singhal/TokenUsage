using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TokenUsage;

public static class Theme
{
    static readonly Color[] Colors =
    {
        Rgb(0.66, 0.55, 1.00), // purple
        Rgb(1.00, 0.40, 0.45), // coral red
        Rgb(0.28, 0.87, 0.62), // green
        Rgb(1.00, 0.62, 0.28), // orange
        Rgb(0.33, 0.65, 1.00), // blue
        Rgb(0.98, 0.82, 0.30), // yellow
        Rgb(0.25, 0.82, 0.84), // teal
        Rgb(1.00, 0.48, 0.78), // pink
    };

    public static Color Rgb(double r, double g, double b, double a = 1) =>
        Color.FromArgb((byte)Math.Round(a * 255), (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));

    public static Color PaletteColor(int i) => Colors[((i % Colors.Length) + Colors.Length) % Colors.Length];

    static readonly Dictionary<(Color, int), SolidColorBrush> brushCache = new();

    public static SolidColorBrush Brush(Color c, double opacity = 1)
    {
        var key = (c, (int)Math.Round(opacity * 1000));
        if (brushCache.TryGetValue(key, out var b)) return b;
        b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(c.A * opacity), c.R, c.G, c.B));
        b.Freeze();
        brushCache[key] = b;
        return b;
    }

    public static SolidColorBrush White(double opacity = 1) => Brush(System.Windows.Media.Colors.White, opacity);

    public static readonly SolidColorBrush Panel = Brush(System.Windows.Media.Colors.Black);
    public static readonly SolidColorBrush Dim = White(0.45);
    public static readonly SolidColorBrush Faint = White(0.07);
    public static readonly SolidColorBrush Red = Brush(Rgb(1, 0.45, 0.45));
    public static readonly SolidColorBrush Warn = Brush(Rgb(1, 0.7, 0.35));

    public static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Typeface Face(FontWeight weight) => new(UiFont, FontStyles.Normal, weight, FontStretches.Normal);

    public static FormattedText Text(string s, double size, FontWeight weight, Brush brush, double dpi,
                                     double maxWidth = 0, TextAlignment align = TextAlignment.Left)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(weight), size, brush, dpi)
        {
            TextAlignment = align,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (maxWidth > 0) t.MaxTextWidth = maxWidth;
        return t;
    }

    public static FormattedText Glyph(string glyph, double size, Brush brush, double dpi) =>
        new(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(IconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, brush, dpi);

    public const string GearGlyph = "\uE713";
    public const string PinGlyph = "\uE718";
    public const string PinnedGlyph = "\uE840";
    public const string CloseGlyph = "\uE8BB";
}

/// <summary>Model icons drawn as vector paths, centered on (0,0) and sized to fit a box of `size`.</summary>
public static class Icons
{
    public static void Draw(DrawingContext dc, string icon, Point c, double size, Brush brush, double weight = 1)
    {
        var s = size / 16.0;
        var pen = new Pen(brush, 1.9 * s * weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        switch (icon)
        {
            case "asterisk":
            {
                for (var k = 0; k < 3; k++)
                {
                    var a = Math.PI / 2 + k * Math.PI / 3;
                    var dx = Math.Cos(a) * 6.5 * s;
                    var dy = Math.Sin(a) * 6.5 * s;
                    dc.DrawLine(pen, new Point(c.X - dx, c.Y - dy), new Point(c.X + dx, c.Y + dy));
                }
                break;
            }
            case "hexagon":
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    for (var k = 0; k < 6; k++)
                    {
                        var a = -Math.PI / 2 + k * Math.PI / 3;
                        var p = new Point(c.X + Math.Cos(a) * 7 * s, c.Y + Math.Sin(a) * 7 * s);
                        if (k == 0) ctx.BeginFigure(p, false, true);
                        else ctx.LineTo(p, true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, pen, g);
                break;
            }
            case "ladybug":
            {
                var thin = new Pen(brush, 1.5 * s * weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawEllipse(null, thin, new Point(c.X, c.Y + 1.2 * s), 5.6 * s, 6 * s);
                dc.DrawLine(thin, new Point(c.X, c.Y - 3.2 * s), new Point(c.X, c.Y + 7 * s));
                dc.DrawEllipse(brush, null, new Point(c.X, c.Y - 5.8 * s), 2.6 * s, 1.8 * s);
                dc.DrawEllipse(brush, null, new Point(c.X - 2.6 * s, c.Y + 0.6 * s), 1.1 * s, 1.1 * s);
                dc.DrawEllipse(brush, null, new Point(c.X + 2.6 * s, c.Y + 3 * s), 1.1 * s, 1.1 * s);
                break;
            }
            case "tray":
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(c.X - 7 * s, c.Y + 1 * s), false, true);
                    ctx.LineTo(new Point(c.X - 4.5 * s, c.Y - 5 * s), true, true);
                    ctx.LineTo(new Point(c.X + 4.5 * s, c.Y - 5 * s), true, true);
                    ctx.LineTo(new Point(c.X + 7 * s, c.Y + 1 * s), true, true);
                    ctx.LineTo(new Point(c.X + 7 * s, c.Y + 5.5 * s), true, true);
                    ctx.LineTo(new Point(c.X - 7 * s, c.Y + 5.5 * s), true, true);
                    ctx.BeginFigure(new Point(c.X - 7 * s, c.Y + 1 * s), false, false);
                    ctx.LineTo(new Point(c.X - 2.5 * s, c.Y + 1 * s), true, true);
                    ctx.LineTo(new Point(c.X - 1.5 * s, c.Y + 2.8 * s), true, true);
                    ctx.LineTo(new Point(c.X + 1.5 * s, c.Y + 2.8 * s), true, true);
                    ctx.LineTo(new Point(c.X + 2.5 * s, c.Y + 1 * s), true, true);
                    ctx.LineTo(new Point(c.X + 7 * s, c.Y + 1 * s), true, true);
                }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(brush, 1.4 * s) { LineJoin = PenLineJoin.Round }, g);
                break;
            }
            default: // cpu
            {
                var thin = new Pen(brush, 1.5 * s * weight) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawRoundedRectangle(null, thin, new Rect(c.X - 4.8 * s, c.Y - 4.8 * s, 9.6 * s, 9.6 * s), 1.6 * s, 1.6 * s);
                dc.DrawRectangle(brush, null, new Rect(c.X - 2 * s, c.Y - 2 * s, 4 * s, 4 * s));
                for (var k = -1; k <= 1; k++)
                {
                    var o = k * 2.6 * s;
                    dc.DrawLine(thin, new Point(c.X + o, c.Y - 7.2 * s), new Point(c.X + o, c.Y - 5.6 * s));
                    dc.DrawLine(thin, new Point(c.X + o, c.Y + 5.6 * s), new Point(c.X + o, c.Y + 7.2 * s));
                    dc.DrawLine(thin, new Point(c.X - 7.2 * s, c.Y + o), new Point(c.X - 5.6 * s, c.Y + o));
                    dc.DrawLine(thin, new Point(c.X + 5.6 * s, c.Y + o), new Point(c.X + 7.2 * s, c.Y + o));
                }
                break;
            }
        }
    }
}

/// <summary>A damped spring, matching SwiftUI's spring(response:dampingFraction:).</summary>
public sealed class Spring
{
    public double Value;
    public double Velocity;
    public double Target;
    public double Response;
    public double Damping;
    readonly double eps;

    public Spring(double value, double response, double damping, double eps = 0.001)
    {
        Value = Target = value;
        Response = response;
        Damping = damping;
        this.eps = eps;
    }

    public bool Settled => Math.Abs(Value - Target) < eps && Math.Abs(Velocity) < eps * 20;

    public void Step(double dt)
    {
        var w = 2 * Math.PI / Response;
        var a = -w * w * (Value - Target) - 2 * Damping * w * Velocity;
        Velocity += a * dt;
        Value += Velocity * dt;
        if (Settled)
        {
            Value = Target;
            Velocity = 0;
        }
    }
}

/// <summary>Steps springs once per rendered frame, and only while one of them is moving.</summary>
public sealed class Animator
{
    readonly List<Spring> springs = new();
    bool running;
    TimeSpan last;

    public event Action? Frame;

    public Spring Make(double value, double response, double damping, double eps = 0.001)
    {
        var s = new Spring(value, response, damping, eps);
        springs.Add(s);
        return s;
    }

    public void Forget(Spring s) => springs.Remove(s);

    /// <summary>True when the system has animation effects off: springs jump straight to their targets.</summary>
    public bool Instant;

    public void Set(Spring s, double target)
    {
        if (s.Target == target) return;
        s.Target = target;
        if (Instant)
        {
            Snap(s, target);
            Frame?.Invoke();
            return;
        }
        Kick();
    }

    /// <summary>Moves a spring without animation.</summary>
    public static void Snap(Spring s, double value)
    {
        s.Value = s.Target = value;
        s.Velocity = 0;
    }

    public void Kick()
    {
        if (running) return;
        running = true;
        last = TimeSpan.Zero;
        System.Windows.Media.CompositionTarget.Rendering += OnRendering;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        var now = e is System.Windows.Media.RenderingEventArgs r ? r.RenderingTime : TimeSpan.FromTicks(Environment.TickCount64 * 10_000);
        if (last == TimeSpan.Zero)
        {
            last = now;
            Frame?.Invoke();
            return;
        }
        var dt = (now - last).TotalSeconds;
        if (dt <= 0) return; // same frame reported twice
        last = now;
        dt = Math.Min(dt, 1 / 30.0);

        var moving = false;
        foreach (var s in springs)
        {
            if (s.Settled && s.Value == s.Target) continue;
            var steps = (int)Math.Ceiling(dt / (1 / 480.0));
            var h = dt / steps;
            for (var k = 0; k < steps; k++) s.Step(h);
            if (!(s.Settled && s.Value == s.Target)) moving = true;
        }
        Frame?.Invoke();
        if (!moving)
        {
            System.Windows.Media.CompositionTarget.Rendering -= OnRendering;
            running = false;
        }
    }
}
