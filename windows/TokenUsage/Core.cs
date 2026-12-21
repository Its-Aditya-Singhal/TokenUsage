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
    static Rates Gpt() => new(8, 8, 8, 0.40, 40);
    static Rates GptLong() => new(16, 16, 16, 0.80, 60);
    static Rates Opus5() => new(5, 6.25, 10, 0.50, 25);

    /// <summary>List API prices (USD / MTok). Edit in Settings if they change.</summary>
    public static List<ModelPricing> Models() => new()
    {
        new("claude-opus-5-5", "Claude Opus 5.5", "asterisk", 3, new(4, 5, 8, 0.20, 20)),
        new("claude-sonnet-5-5", "Claude Sonnet 5.5", "asterisk", 1, new(2, 2.5, 4, 0.10, 10)),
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

    [JsonIgnore] public string Symbol => TokenUsage.Currency.Symbol(Currency);
    [JsonIgnore] public double Rate => Currency == "USD" ? 1 : (Fx.TryGetValue(Currency, out var v) ? v : 1);

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(ToJson(), Options) ?? new Settings();

    public bool SameAs(Settings other) => ToJson() == other.ToJson();

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TokenUsage", "settings.json");

    public static Settings Load()
    {
        var s = new Settings();
        try
        {
            if (File.Exists(FilePath))
            {
                var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options);
                if (saved != null)
                {
                    s = saved;
                    // Pick up catalog models added in newer versions.
                    foreach (var m in Catalog.Models())
                        if (!s.Models.Any(x => x.Id == m.Id)) s.Models.Add(m);
                }
            }
        }
        catch
        {
            // Unreadable settings: start from the defaults.
        }
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, ToJson());
        }
        catch
        {
            // Not fatal: the settings stay in memory.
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
}
