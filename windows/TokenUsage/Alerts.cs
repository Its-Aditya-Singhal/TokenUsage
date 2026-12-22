using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TokenUsage;

/// <param name="Id">Model id.</param>
/// <param name="Level">80 or 100 (percent of budget).</param>
public sealed record BudgetAlert(string Id, string Name, string Icon, int ColorIndex, int Level, double Fraction);

/// <summary>Which alerts were already shown. Persisted by the caller.</summary>
public sealed class AlertState
{
    public Period Period { get; set; }
    /// <summary>Local start of the day the state belongs to.</summary>
    public DateTime Day { get; set; }
    /// <summary>Highest level already announced per model id.</summary>
    public Dictionary<string, int> Levels { get; set; } = new();
}

public static class BudgetAlerts
{
    const double Rearm = 0.70;

    static int LevelOf(double fraction) => fraction >= 1 ? 100 : (fraction >= 0.8 ? 80 : 0);

    static bool Eligible(UsageRow r) => r.Budget > 0 && r.HasRates;

    /// <summary>
    /// Returns the most serious newly crossed level, if any, and records it in the state.
    /// The first call, or one for another period, only records where things stand.
    /// </summary>
    public static BudgetAlert? Update(ref AlertState? state, IReadOnlyList<UsageRow> rows, Period period, DateTime now)
    {
        var day = now.Date;
        if (state == null || state.Period != period)
        {
            var fresh = new AlertState { Period = period, Day = day };
            foreach (var r in rows)
            {
                if (!Eligible(r)) continue;
                var level = LevelOf(r.Fraction);
                if (level > 0) fresh.Levels[r.Id] = level;
            }
            state = fresh;
            return null;
        }

        state.Levels ??= new Dictionary<string, int>();
        if (period == Period.Today && state.Day.Date != day) state.Levels.Clear();
        state.Day = day;

        BudgetAlert? best = null;
        foreach (var r in rows)
        {
            if (!Eligible(r)) continue;
            var fraction = r.Fraction;
            state.Levels.TryGetValue(r.Id, out var had);
            if (fraction < Rearm)
            {
                if (had != 0) state.Levels.Remove(r.Id);
                continue;
            }
            var level = LevelOf(fraction);
            if (level <= had) continue;
            state.Levels[r.Id] = level;
            if (best == null || level > best.Level || (level == best.Level && fraction > best.Fraction))
                best = new BudgetAlert(r.Id, r.Name, r.Icon, r.ColorIndex, level, fraction);
        }
        return best;
    }
}

/// <summary>Keeps the alert state in alerts.json next to settings.json.</summary>
public static class AlertStore
{
    public static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.FilePath) ?? "", "alerts.json");

    public static AlertState? Load(string? path = null)
    {
        try
        {
            path ??= FilePath;
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<AlertState>(File.ReadAllText(path), Settings.Options);
            if (state != null) state.Levels ??= new Dictionary<string, int>();
            return state;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(AlertState? state, string? path = null)
    {
        if (state == null) return;
        path ??= FilePath;
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, Settings.Options));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
        }
    }
}
