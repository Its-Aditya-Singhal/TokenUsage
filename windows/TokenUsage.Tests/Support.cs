using System;
using System.IO;
using System.Linq;

namespace TokenUsage.Tests;

/// <summary>Made-up data and helpers shared by the tests. Nothing here reads the real profile.</summary>
internal static class T
{
    public static TimeZoneInfo NewYork()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    }

    /// <summary>A New York wall-clock time as UTC. Not for times inside a DST gap or overlap.</summary>
    public static DateTime Ny(int y, int mo, int d, int h = 0, int mi = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified), NewYork());

    public static DateTime Utc(int y, int mo, int d, int h = 0, int mi = 0) =>
        new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

    /// <summary>$1 per million of every kind of token, so 1M output tokens cost $1.</summary>
    public static ModelPricing Model(string id, double budget = 100, bool visible = true) =>
        new(id, id, "cpu", 0, new Rates(1, 1, 1, 1, 1), budget) { Visible = visible };

    public static Settings Config(Period period, params ModelPricing[] models) =>
        new() { Mode = DataMode.Live, Period = period, Models = models.ToList() };

    public static UsageRecord Rec(string key, DateTime utc, string model, double outputTokens = 1_000_000, string project = "") =>
        new(key, utc, model, new TokenBucket { Output = outputTokens }, project);

    public static UsageRecord Rec(string key, DateTime utc, string model, TokenBucket tokens, string project = "") =>
        new(key, utc, model, tokens, project);

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tokenusage-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
