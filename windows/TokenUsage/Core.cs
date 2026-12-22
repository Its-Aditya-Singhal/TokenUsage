using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TokenUsage;

/// <summary>Prices in USD per million tokens.</summary>
public sealed class Rates
{
    public double Input { get; set; }
    public double CacheWrite5m { get; set; }
    public double CacheWrite1h { get; set; }
    public double CacheRead { get; set; }
    public double Output { get; set; }

    public Rates() { }

    public Rates(double input, double w5, double w1, double read, double output)
    {
        Input = input; CacheWrite5m = w5; CacheWrite1h = w1; CacheRead = read; Output = output;
    }

    public static Rates Zero => new(0, 0, 0, 0, 0);

    public Rates Scaled(double k) => new(Input * k, CacheWrite5m * k, CacheWrite1h * k, CacheRead * k, Output * k);

    [JsonIgnore]
    public bool IsZero => Input == 0 && CacheWrite5m == 0 && CacheWrite1h == 0 && CacheRead == 0 && Output == 0;
}

public struct TokenBucket
{
    public double Input { get; set; }
    public double CacheWrite5m { get; set; }
    public double CacheWrite1h { get; set; }
    public double CacheRead { get; set; }
    public double Output { get; set; }

    [JsonIgnore] public readonly double CacheWrite => CacheWrite5m + CacheWrite1h;
    [JsonIgnore] public readonly double Prompt => Input + CacheWrite5m + CacheWrite1h + CacheRead;
    [JsonIgnore] public readonly double Total => Prompt + Output;

    public static TokenBucket operator +(TokenBucket l, TokenBucket r) => new()
    {
        Input = l.Input + r.Input,
        CacheWrite5m = l.CacheWrite5m + r.CacheWrite5m,
        CacheWrite1h = l.CacheWrite1h + r.CacheWrite1h,
        CacheRead = l.CacheRead + r.CacheRead,
        Output = l.Output + r.Output,
    };

    public readonly TokenBucket Scaled(double k) => new()
    {
        Input = Input * k, CacheWrite5m = CacheWrite5m * k, CacheWrite1h = CacheWrite1h * k,
        CacheRead = CacheRead * k, Output = Output * k,
    };

    /// <summary>Cost in USD.</summary>
    public readonly double Cost(Rates r) =>
        (Input * r.Input + CacheWrite5m * r.CacheWrite5m + CacheWrite1h * r.CacheWrite1h
         + CacheRead * r.CacheRead + Output * r.Output) / 1_000_000;
}

/// <summary>Usage of one model, split by whether a request crossed the model's long-context threshold.</summary>
public struct ModelUsage
{
    public TokenBucket Standard;
    public TokenBucket Long;
    public int Requests;
    public readonly TokenBucket Total => Standard + Long;
}

public sealed class ModelPricing
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "cpu";
    public int ColorIndex { get; set; }
    public Rates Rates { get; set; } = Rates.Zero;
    /// <summary>Prompt size (tokens) above which LongRates apply to the whole request.</summary>
    public double? LongThreshold { get; set; }
    public Rates? LongRates { get; set; }
    /// <summary>Budget per 30 days, in USD (demo models: in display currency).</summary>
    public double MonthlyBudget { get; set; } = 100;
    public bool Visible { get; set; } = true;

    public ModelPricing() { }

    public ModelPricing(string id, string name, string icon, int color, Rates rates, double budget = 100,
                        double? longThreshold = null, Rates? longRates = null)
    {
        Id = id; Name = name; Icon = icon; ColorIndex = color; Rates = rates; MonthlyBudget = budget;
        LongThreshold = longThreshold; LongRates = longRates;
    }

    public double Cost(ModelUsage u, double multiplier = 1) =>
        u.Standard.Cost(Rates.Scaled(multiplier)) + u.Long.Cost((LongRates ?? Rates).Scaled(multiplier));
}

public static class Catalog
{
    /// <summary>Raise when prices or names below change, so saved zero-rate entries get filled in once.</summary>
    public const int Version = 2;

    static Rates Gpt() => new(8, 8, 8, 0.40, 40);
    static Rates GptLong() => new(16, 16, 16, 0.80, 60);
    static Rates Opus5() => new(5, 6.25, 10, 0.50, 25);

    /// <summary>List API prices (USD / MTok). Edit in Settings if they change.</summary>
    public static List<ModelPricing> Models() => new()
    {
        new("claude-opus-5-5", "Claude Opus 5.5", "asterisk", 3, new(4, 5, 8, 0.20, 20)),
        new("claude-sonnet-5-5", "Claude Sonnet 5.5", "asterisk", 1, new(2, 2.5, 4, 0.10, 10)),
        new("claude-opus-5-6", "Claude Opus 5.6", "asterisk", 4, new(4, 5, 8, 0.20, 20)),
        new("claude-sonnet-5-6", "Claude Sonnet 5.6", "asterisk", 6, new(2, 2.5, 4, 0.10, 10)),
        new("claude-fable-5-2", "Claude Fable 5.2", "asterisk", 7, new(8, 10, 16, 0.20, 40)),
        new("claude-haiku-5-5", "Claude Haiku 5.5", "asterisk", 2, new(0.10, 0.125, 0.20, 0.01, 0.50),
            longThreshold: 100_000, longRates: new(0.50, 0.625, 1, 0.05, 2.50)),
        new("claude-opus-5", "Claude Opus 5", "asterisk", 4, Opus5()),
        new("claude-opus-4-8", "Claude Opus 4.8", "asterisk", 6, Opus5()),
        new("claude-sonnet-5", "Claude Sonnet 5", "asterisk", 5, new(2, 2.5, 4, 0.20, 10)),
        new("claude-haiku-4-5", "Claude Haiku 4.5", "asterisk", 2, new(1, 1.25, 2, 0.10, 5)),
        new("gpt-6.3-astra", "GPT-6.3 Astra", "hexagon", 0, Gpt(), longThreshold: 272_000, longRates: GptLong()),
        new("gpt-6.2-astra", "GPT-6.2 Astra", "hexagon", 4, Gpt(), longThreshold: 272_000, longRates: GptLong()),
        new("codex-auto-review", "Codex auto-review", "hexagon", 6, Gpt(), longThreshold: 272_000, longRates: GptLong()),
    };

    /// <summary>Older models: not listed by default, filled in on demand when one shows up in the logs.</summary>
    public static List<ModelPricing> Legacy()
    {
        var older = new List<ModelPricing>
        {
            Old("claude-fable-5-1", new(10, 12.5, 20, 0.25, 50)),
            Old("claude-fable-5", new(10, 12.5, 20, 1, 50)),
            Old("claude-opus-4-7", Opus5()),
            Old("claude-opus-4-6", Opus5()),
            Old("claude-opus-4-5", Opus5()),
            Old("claude-opus-4-1", new(15, 18.75, 30, 1.50, 75)),
            Old("claude-opus-4", new(15, 18.75, 30, 1.50, 75)),
            Old("claude-sonnet-4-6", new(3, 3.75, 6, 0.30, 15)),
            Old("claude-sonnet-4-5", new(3, 3.75, 6, 0.30, 15)),
            Old("claude-sonnet-4", new(3, 3.75, 6, 0.30, 15)),
        };
        var current = Models();
        older.RemoveAll(o => current.Any(c => c.Id == o.Id));
        return older;
    }

    static ModelPricing Old(string id, Rates rates) => new(id, PrettyName(id), "asterisk", 0, rates);

    /// <summary>A fresh copy of the catalog or legacy entry for this model id (a date suffix is ignored), or null.</summary>
    public static ModelPricing? Known(string id)
    {
        var key = Normalize(id);
        foreach (var m in Models()) if (m.Id == key) return m;
        foreach (var m in Legacy()) if (m.Id == key) return m;
        return null;
    }

    /// <summary>
    /// Brings saved settings up to this catalog: zero-rate models get name, icon and rates from the catalog (budget,
    /// visibility and colour stay), models the user priced are left alone, missing catalog models are added.
    /// </summary>
    public static Settings Upgrade(Settings s)
    {
        s.Models ??= new List<ModelPricing>();
        s.DemoModels ??= DemoModels();
        s.ManualTokens ??= new Dictionary<string, TokenBucket>();
        s.Fx ??= new Dictionary<string, double> { ["USD"] = 1 };
        if (s.CatalogVersion < Version)
        {
            foreach (var m in s.Models)
            {
                if (m.Rates != null && !m.Rates.IsZero) continue;
                var k = Known(m.Id);
                if (k == null) continue;
                m.Name = k.Name;
                m.Icon = k.Icon;
                m.Rates = k.Rates;
                m.LongThreshold = k.LongThreshold;
                m.LongRates = k.LongRates;
            }
        }
        foreach (var c in Models())
            if (!s.Models.Any(x => x.Id == c.Id)) s.Models.Add(c);
        s.CatalogVersion = Version;
        return s;
    }

    /// <summary>Demo models. Rates are example rates, multiplied by the demo multiplier (10x).</summary>
    public static List<ModelPricing> DemoModels() => new()
    {
        new("demo-gpt", "GPT-6.3 Astra", "hexagon", 0, new(0.25, 0.25, 0.25, 0.025, 2.0), 2.77 * 30),
        new("demo-claude", "Claude Sonnet 5.5", "asterisk", 1, new(0.30, 0.375, 0.6, 0.03, 1.5), 3.33 * 30),
        new("demo-decider", "Decider v1.3", "ladybug", 2, new(0.20, 0.25, 0.4, 0.02, 0.8), 4.99 * 30),
    };

    public static readonly Dictionary<string, TokenBucket> DemoTokens = new()
    {
        ["demo-gpt"] = new TokenBucket { Input = 120_000, Output = 14_000 },
        ["demo-claude"] = new TokenBucket { Input = 438_000, Output = 75_333 },
        ["demo-decider"] = new TokenBucket { Input = 700_000, Output = 150_000 },
    };

    public static double DemoFactor(int index, Period p) => p switch
    {
        Period.Today => 1,
        Period.Week => new[] { 6.2, 5.6, 7.9 }[index % 3],
        _ => new[] { 24.0, 21, 33 }[index % 3],
    };

    static readonly Regex DateSuffix = new(@"-\d{8}$", RegexOptions.Compiled);

    /// <summary>claude-haiku-4-5-20251001 -> claude-haiku-4-5</summary>
    public static string Normalize(string id) => DateSuffix.Replace(id, "");

    public static ModelPricing Unknown(string id, int colorIndex)
    {
        var known = Known(id);
        if (known != null)
        {
            known.ColorIndex = colorIndex;
            return known;
        }
        var icon = id.StartsWith("claude") ? "asterisk" : (id.StartsWith("gpt") || id.Contains("codex") ? "hexagon" : "cpu");
        return new ModelPricing(id, PrettyName(id), icon, colorIndex, Rates.Zero);
    }

    public static string PrettyName(string id)
    {
        if (id.StartsWith("gpt-"))
        {
            var parts = id.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return id.ToUpperInvariant();
            var rest = string.Join(" ", parts.Skip(2).Select(Capitalize));
            return $"GPT-{parts[1]}" + (rest.Length == 0 ? "" : " " + rest);
        }
        if (id.StartsWith("claude-"))
        {
            var parts = id.Split('-', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
            var words = parts.Where(p => !int.TryParse(p, out _)).Select(Capitalize);
            var nums = string.Join(".", parts.Where(p => int.TryParse(p, out _)));
            return string.Join(" ", new[] { "Claude" }.Concat(words)) + (nums.Length == 0 ? "" : " " + nums);
        }
        return id;
    }

    static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
}

public enum RingDisplay { Percent, MoneyAndPercent, Tokens }

public enum DataMode { Demo, Manual, Live }

public enum Period { Today, Week, Month }

public static class Enums
{
    public static string Title(this DataMode m) => m switch
    {
        DataMode.Demo => "Demo",
        DataMode.Manual => "Manual",
        _ => "Live feed",
    };

    public static string Title(this Period p) => p switch
    {
        Period.Today => "Today",
        Period.Week => "Last 7 days",
        _ => "Last 30 days",
    };

    public static int Days(this Period p) => p switch { Period.Today => 1, Period.Week => 7, _ => 30 };

    /// <summary>Start of the period, in UTC.</summary>
    public static DateTime Start(this Period p) => DateTime.Today.AddDays(-(p.Days() - 1)).ToUniversalTime();
}

public static class Currency
{
    public static readonly (string Code, string Symbol)[] All =
    {
        ("USD", "$"), ("EUR", "€"), ("GBP", "£"), ("INR", "₹"),
    };

    public static string Symbol(string code)
    {
        foreach (var c in All) if (c.Code == code) return c.Symbol;
        return "$";
    }
}

/// <summary>Which screen the widget lives on.</summary>
public enum ScreenChoice { Main, Pointer }

public sealed class Settings
{
    public RingDisplay RingDisplay { get; set; } = RingDisplay.Percent;
    public DataMode Mode { get; set; } = DataMode.Live;
    public Period Period { get; set; } = Period.Today;
    public string Currency { get; set; } = "USD";
    /// <summary>1 USD = Fx[code] units. Rough defaults; edit under Token costs.</summary>
    public Dictionary<string, double> Fx { get; set; } = new() { ["USD"] = 1, ["EUR"] = 0.85, ["GBP"] = 0.75, ["INR"] = 90 };
    public double DemoMultiplier { get; set; } = 10;
    public List<ModelPricing> Models { get; set; } = Catalog.Models();
    public List<ModelPricing> DemoModels { get; set; } = Catalog.DemoModels();
    public Dictionary<string, TokenBucket> ManualTokens { get; set; } = new();
    /// <summary>Slide a card out of the tab when a model passes 80% and 100% of its budget.</summary>
    public bool Alerts { get; set; } = true;
    /// <summary>Global shortcut Ctrl+Alt+Shift+T.</summary>
    public bool Hotkey { get; set; } = true;
    public ScreenChoice Screen { get; set; } = ScreenChoice.Main;
    /// <summary>The first-run hint was shown.</summary>
    public bool Welcomed { get; set; }
    /// <summary>Catalog.Version the saved models were last brought up to. Absent in 1.0, which is version 1.</summary>
    public int CatalogVersion { get; set; } = 1;

    [JsonIgnore] public string Symbol => TokenUsage.Currency.Symbol(Currency);
    [JsonIgnore] public double Rate => Currency == "USD" ? 1 : (Fx.TryGetValue(Currency, out var v) ? v : 1);

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(ToJson(), Options) ?? new Settings();

    public bool SameAs(Settings other) => ToJson() == other.ToJson();

    /// <summary>%APPDATA%\TokenUsage\settings.json. Settable so tests never touch the real profile.</summary>
    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TokenUsage", "settings.json");

    public static Settings Load(string? path = null)
    {
        path ??= FilePath;
        Settings s;
        try
        {
            s = File.Exists(path)
                ? JsonSerializer.Deserialize<Settings>(ReadWithRetry(path), Options) ?? new Settings()
                : new Settings();
        }
        catch
        {
            // Unreadable settings: keep a copy so nothing is lost, and start from the defaults.
            try { File.Copy(path, path + ".bad", true); } catch { }
            s = new Settings();
        }
        return Catalog.Upgrade(s);
    }

    /// <summary>A virus scanner or backup can hold the file for a moment at sign-in; try once more before giving up.</summary>
    static string ReadWithRetry(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            System.Threading.Thread.Sleep(100);
            return File.ReadAllText(path);
        }
    }

    /// <summary>Writes a temp file next to the target, then swaps it in, so a crash never leaves half a file.</summary>
    public void Save(string? path = null)
    {
        path ??= FilePath;
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(tmp, ToJson());
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        catch
        {
            // Not fatal: the settings stay in memory.
            try { File.Delete(tmp); } catch { }
        }
    }
}

public static class Fmt
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static string Money(double v, string symbol)
    {
        var a = Math.Abs(v);
        var sign = v < 0 ? "−" : "";
        if (a < 1_000) return sign + symbol + a.ToString("0.00", C);
        if (a < 100_000) return sign + symbol + Math.Round(a, MidpointRounding.AwayFromZero).ToString("N0", C);
        return sign + symbol + (a / 1_000).ToString("0", C) + "K";
    }

    /// <summary>Shorter form for the ring labels.</summary>
    public static string MoneyShort(double v, string symbol)
    {
        var a = Math.Abs(v);
        if (a < 10) return symbol + a.ToString("0.00", C);
        if (a < 1_000) return symbol + a.ToString("0", C);
        return symbol + (a / 1_000).ToString("0.0", C) + "K";
    }

    public static string Percent(double f) => $"{(int)Math.Round(f * 100, MidpointRounding.AwayFromZero)}%";

    public static string Tokens(double v)
    {
        if (v < 1_000) return ((long)v).ToString(C);
        if (v < 1_000_000) return (v / 1_000).ToString(v < 10_000 ? "0.0" : "0", C) + "K";
        if (v < 1_000_000_000) return (v / 1_000_000).ToString(v < 10_000_000 ? "0.00" : "0.0", C) + "M";
        return (v / 1_000_000_000).ToString("0.00", C) + "B";
    }

    public static string Rate(double v)
    {
        if (v == 0) return "—";
        if (v < 0.1) return v.ToString("0.000", C);
        return v.ToString("0.00", C);
    }

    public static string Count(int n) => n.ToString("N0", C);

    /// <summary>Axis labels: $0, $2.5, $120, $1.2K.</summary>
    public static string MoneyAxis(double v, string symbol)
    {
        var a = Math.Abs(v);
        if (a < 0.005) return symbol + "0";
        if (a < 10) return symbol + a.ToString("0.#", C);
        if (a < 1_000) return symbol + a.ToString("0", C);
        return symbol + (a / 1_000).ToString(a < 10_000 ? "0.0" : "0", C) + "K";
    }

    /// <summary>"▲ 12%" or "▼ 8%" against the previous stretch; null when there is nothing to compare with.</summary>
    public static string? Change(double current, double? previous)
    {
        if (previous is not double p || p <= 0) return null;
        var pct = (int)Math.Round((current - p) / p * 100, MidpointRounding.AwayFromZero);
        if (pct == 0) return "No change";
        return (pct > 0 ? "▲ " : "▼ ") + Math.Abs(pct).ToString(C) + "%";
    }

    /// <summary>The words after the change: "vs yesterday by now", "vs previous 7 days".</summary>
    public static string ChangeLabel(Period p) => p switch
    {
        Period.Today => "vs yesterday by now",
        Period.Week => "vs previous 7 days",
        _ => "",
    };

    /// <summary>"On pace for $42 today", "≈ $380 / 30 days", "≈ $12 / day".</summary>
    public static string ForecastLine(Forecast f, string symbol) => f.Kind switch
    {
        ForecastKind.EndOfDay => $"On pace for {MoneyShort(f.Value, symbol)} today",
        ForecastKind.Per30Days => $"≈ {MoneyShort(f.Value, symbol)} / 30 days",
        _ => $"≈ {MoneyShort(f.Value, symbol)} / day",
    };

    /// <summary>Tooltip title of a chart bar: the hour for today, the date otherwise.</summary>
    public static string SlotTitle(Slot s, Period p) =>
        p == Period.Today ? s.Start.ToString("t", CultureInfo.CurrentCulture) : s.Start.ToString("ddd d MMM", CultureInfo.CurrentCulture);

    /// <summary>"Just now", "5 min ago", "2 h ago", "3 d ago".</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var d = nowUtc - utc;
        if (d.TotalSeconds < 60) return "Just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 48) return $"{(int)d.TotalHours} h ago";
        return $"{(int)d.TotalDays} d ago";
    }
}
