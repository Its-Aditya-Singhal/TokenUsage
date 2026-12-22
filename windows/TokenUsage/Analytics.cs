using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TokenUsage;

public sealed class UsageRow
{
    public string Id = "";
    public string Name = "";
    public string Icon = "cpu";
    public int ColorIndex;
    public ModelUsage Usage;
    /// <summary>Display currency.</summary>
    public double Spent;
    public double Budget;
    /// <summary>Effective USD/MTok rates used for the estimate.</summary>
    public Rates Rates = Rates.Zero;
    public int Requests => Usage.Requests;

    public double Left => Budget - Spent;
    public double Fraction => Budget > 0 ? Spent / Budget : 0;
    public bool HasRates => !Rates.IsZero;

    public bool SameAs(UsageRow o) =>
        Id == o.Id && Name == o.Name && Icon == o.Icon && ColorIndex == o.ColorIndex && Spent == o.Spent
        && Budget == o.Budget && Requests == o.Requests && Usage.Total.Total == o.Usage.Total.Total;
}

/// <summary>One bar of the spend chart. Times are local, money is in the display currency.</summary>
public sealed class Slot
{
    public DateTime Start;
    public DateTime End;
    public double Spent;
    public double Tokens;
    /// <summary>Spend per model id.</summary>
    public Dictionary<string, double> ByModel = new();
}

public sealed class ProjectUsage
{
    /// <summary>Project path; "" when the log named none.</summary>
    public string Id = "";
    public string Name = "";
    public double Spent;
    public double Tokens;
    public int Requests;
}

public enum ForecastKind { EndOfDay, Per30Days, PerDay }

public readonly record struct Forecast(ForecastKind Kind, double Value);

/// <summary>Everything the Insights panel and the hover card show about one period. Money is in the display currency.</summary>
public sealed class Insights
{
    public Period Period;
    public double Spent;
    public double Budget;
    public double Tokens;
    public int Requests;
    /// <summary>Hours of today, or days of the week/month, oldest first. Future hours of today are included, empty.</summary>
    public List<Slot> Slots = new();
    /// <summary>Spend in the comparable stretch before this period; null when the logs do not reach back that far.</summary>
    public double? Previous;
    public Forecast? Forecast;
    /// <summary>Same forecast per model id.</summary>
    public Dictionary<string, double> ForecastByModel = new();
    /// <summary>Highest spend first.</summary>
    public List<ProjectUsage> Projects = new();
    /// <summary>What caching saved against sending the same tokens uncached. 0 when nothing was saved.</summary>
    public double CacheSaved;
    /// <summary>Share of prompt tokens served from cache, 0..1.</summary>
    public double CacheHitRate;
    public double LastHour;
    /// <summary>UTC time of the newest record per model id.</summary>
    public Dictionary<string, DateTime> LastActivity = new();
    /// <summary>False in Manual mode, which has totals but no times: hide the chart, the delta and the forecast.</summary>
    public bool HasHistory = true;

    /// <summary>Bars for one model, for the hover card.</summary>
    public double[] History(string model) =>
        Slots.Select(s => s.ByModel.TryGetValue(model, out var v) ? v : 0).ToArray();
}

/// <summary>The bars of one period as UTC tick edges, computed once so records are placed by binary search.</summary>
internal sealed class SlotFrame
{
    public readonly TimeZoneInfo Zone;
    public readonly DateTime NowUtc;
    /// <summary>Wall-clock time in the zone.</summary>
    public readonly DateTime NowWall;
    /// <summary>Wall-clock date of today.</summary>
    public readonly DateTime Today;
    /// <summary>Start of every slot, then the end of the last one. UTC ticks.</summary>
    public readonly long[] Edges;

    public int Count => Edges.Length - 1;

    public SlotFrame(Period period, DateTime now, TimeZoneInfo zone)
    {
        Zone = zone;
        NowUtc = ToUtc(now, zone);
        NowWall = TimeZoneInfo.ConvertTimeFromUtc(NowUtc, zone);
        Today = NowWall.Date;
        if (period == Period.Today)
        {
            var s = WallToUtc(Today, zone).Ticks;
            var e = WallToUtc(Today.AddDays(1), zone).Ticks;
            var n = (int)Math.Ceiling((double)(e - s) / TimeSpan.TicksPerHour - 1e-9);
            if (n < 1) n = 1;
            Edges = new long[n + 1];
            for (var i = 0; i < n; i++) Edges[i] = s + i * TimeSpan.TicksPerHour;
            Edges[n] = e;
        }
        else
        {
            var n = period.Days();
            Edges = new long[n + 1];
            for (var i = 0; i <= n; i++) Edges[i] = WallToUtc(Today.AddDays(i - (n - 1)), zone).Ticks;
        }
    }

    public static DateTime ToUtc(DateTime t, TimeZoneInfo zone)
    {
        if (t.Kind == DateTimeKind.Utc) return t;
        if (t.Kind == DateTimeKind.Local && zone.Equals(TimeZoneInfo.Local)) return t.ToUniversalTime();
        return WallToUtc(t, zone);
    }

    /// <summary>
    /// A wall-clock time to UTC. A time that does not exist (the hour skipped on a spring-forward day) lands just after
    /// the gap; one that happens twice takes the first occurrence.
    /// </summary>
    public static DateTime WallToUtc(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        TimeSpan offset;
        if (zone.IsInvalidTime(wall)) offset = zone.BaseUtcOffset;
        else if (zone.IsAmbiguousTime(wall)) offset = zone.GetAmbiguousTimeOffsets(wall).Max();
        else offset = zone.GetUtcOffset(wall);
        return DateTime.SpecifyKind(wall - offset, DateTimeKind.Utc);
    }

    public DateTime Wall(long utcTicks) =>
        TimeZoneInfo.ConvertTimeFromUtc(new DateTime(utcTicks, DateTimeKind.Utc), Zone);

    public int SlotOf(long t)
    {
        var n = Count;
        if (t >= Edges[n]) return n - 1;
        var i = Array.BinarySearch(Edges, t);
        if (i < 0) i = ~i - 1;
        return i < 0 ? 0 : (i >= n ? n - 1 : i);
    }
}

public static class Analytics
{
    sealed class Acc
    {
        public readonly ModelPricing P;
        public readonly Rates Std;
        public readonly Rates Lng;
        public readonly double Threshold;
        public ModelUsage Usage;
        public double Spent;
        public double[]? Slots;
        public double[]? DayTotal;
        public double[]? DayAfter;
        public long LastTicks;

        public Acc(ModelPricing m)
        {
            P = m;
            Std = m.Rates;
            Lng = m.LongRates ?? m.Rates;
            Threshold = m.LongThreshold ?? double.PositiveInfinity;
        }
    }

    sealed class ProjAcc
    {
        public readonly string Path;
        public double Spent;
        public double Tokens;
        public int Requests;
        public ProjAcc(string path) { Path = path; }
    }

    /// <summary>
    /// Live mode. <paramref name="now"/> is a wall-clock time in <paramref name="zone"/> (local when null), or UTC.
    /// Only visible models known to the settings count, with the same per-request long-context pricing as the rows.
    /// </summary>
    public static Insights Compute(IReadOnlyList<UsageRecord> records, Settings settings, DateTime now,
                                   TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var period = settings.Period;
        var f = new SlotFrame(period, now, tz);
        var n = f.Count;
        var fx = settings.Rate;
        double days = period.Days();
        var periodStart = f.Edges[0];
        var nowT = f.NowUtc.Ticks;
        var hourAgo = nowT - TimeSpan.TicksPerHour;

        // Today looks back over 14 whole days, split at the current time of day; a week looks back one more week.
        long[]? dayEdges = null;
        long[]? bound = null;
        var lookStart = periodStart;
        long prevStart = 0;
        if (period == Period.Today)
        {
            dayEdges = new long[16];
            for (var j = 0; j < 16; j++) dayEdges[j] = SlotFrame.WallToUtc(f.Today.AddDays(j - 14), tz).Ticks;
            bound = new long[15];
            for (var k = 1; k <= 14; k++)
            {
                var b = SlotFrame.WallToUtc(f.NowWall.AddDays(-k), tz).Ticks;
                bound[k] = Math.Min(Math.Max(b, dayEdges[14 - k]), dayEdges[15 - k]);
            }
            lookStart = dayEdges[0];
        }
        else if (period == Period.Week)
        {
            prevStart = SlotFrame.WallToUtc(f.Today.AddDays(-(n - 1) - 7), tz).Ticks;
            lookStart = prevStart;
        }
        var lowest = Math.Min(lookStart, hourAgo);

        var accs = new Dictionary<string, Acc>();
        var seen = new HashSet<string>();
        foreach (var m in settings.Models)
        {
            if (!seen.Add(m.Id)) continue;
            if (m.Visible) accs[m.Id] = new Acc(m);
        }

        var projects = new Dictionary<string, ProjAcc>(StringComparer.OrdinalIgnoreCase);
        var slotSpent = new double[n];
        var slotTokens = new double[n];
        var dayTotal = dayEdges != null ? new double[15] : null;
        var dayAfter = dayEdges != null ? new double[15] : null;
        double prev = 0, lastHour = 0, savedRaw = 0, cacheRead = 0, promptAll = 0;
        var minT = long.MaxValue;

        Acc? cur = null;
        string? curModel = null;
        ProjAcc? curProj = null;
        string? curProjKey = null;

        for (var idx = 0; idx < records.Count; idx++)
        {
            var r = records[idx];
            if (!ReferenceEquals(r.Model, curModel))
            {
                accs.TryGetValue(r.Model, out cur);
                curModel = r.Model;
            }
            if (cur == null) continue;

            var t = r.Date.Kind == DateTimeKind.Local ? r.Date.ToUniversalTime().Ticks : r.Date.Ticks;
            if (t > cur.LastTicks) cur.LastTicks = t;
            if (t < minT) minT = t;
            if (t < lowest) continue;

            var tok = r.Tokens;
            var lng = tok.Prompt > cur.Threshold;
            var rates = lng ? cur.Lng : cur.Std;
            var c = tok.Cost(rates) * fx;
            if (t > hourAgo && t <= nowT) lastHour += c;

            if (t >= periodStart)
            {
                var i = f.SlotOf(t);
                if (lng) cur.Usage.Long += tok; else cur.Usage.Standard += tok;
                cur.Usage.Requests++;
                cur.Slots ??= new double[n];
                cur.Slots[i] += c;
                slotSpent[i] += c;
                slotTokens[i] += tok.Total;

                var actual = tok.Input * rates.Input + tok.CacheWrite5m * rates.CacheWrite5m
                             + tok.CacheWrite1h * rates.CacheWrite1h + tok.CacheRead * rates.CacheRead;
                savedRaw += tok.Prompt * rates.Input - actual;
                cacheRead += tok.CacheRead;
                promptAll += tok.Prompt;

                var key = r.Project ?? "";
                if (!ReferenceEquals(key, curProjKey))
                {
                    if (!projects.TryGetValue(key, out curProj))
                    {
                        curProj = new ProjAcc(key);
                        projects[key] = curProj;
                    }
                    curProjKey = key;
                }
                curProj!.Spent += c;
                curProj.Tokens += tok.Total;
                curProj.Requests++;
            }
            else if (t < lookStart)
            {
                continue;
            }
            else if (dayEdges != null)
            {
                var j = Array.BinarySearch(dayEdges, 0, 15, t);
                if (j < 0) j = ~j - 1;
                if (j > 13) j = 13;
                var k = 14 - j;
                var after = t >= bound![k];
                dayTotal![k] += c;
                if (after) dayAfter![k] += c;
                else if (k == 1) prev += c;
                cur.DayTotal ??= new double[15];
                cur.DayAfter ??= new double[15];
                cur.DayTotal[k] += c;
                if (after) cur.DayAfter[k] += c;
            }
            else if (period == Period.Week)
            {
                prev += c;
            }
        }

        var ins = new Insights { Period = period };
        var used = new List<Acc>();
        foreach (var a in accs.Values)
        {
            if (a.Usage.Total.Total <= 0) continue;
            used.Add(a);
            a.Spent = a.P.Cost(a.Usage) * fx;
            ins.Spent += a.Spent;
            ins.Budget += a.P.MonthlyBudget * days / 30 * fx;
            ins.Tokens += a.Usage.Total.Total;
            ins.Requests += a.Usage.Requests;
        }
        if (period != Period.Month && minT < periodStart) ins.Previous = prev;

        for (var i = 0; i < n; i++)
        {
            var slot = new Slot
            {
                Start = f.Wall(f.Edges[i]),
                End = f.Wall(f.Edges[i + 1]),
                Spent = slotSpent[i],
                Tokens = slotTokens[i],
            };
            foreach (var a in used)
                if (a.Slots != null && a.Slots[i] > 0) slot.ByModel[a.P.Id] = a.Slots[i];
            ins.Slots.Add(slot);
        }

        if (ins.Spent > 0)
        {
            if (period == Period.Today)
            {
                if (AverageAfter(dayTotal!, dayAfter!) is double avg)
                    ins.Forecast = new Forecast(ForecastKind.EndOfDay, ins.Spent + avg);
                foreach (var a in used)
                {
                    if (a.Spent <= 0 || a.DayTotal == null) continue;
                    if (AverageAfter(a.DayTotal, a.DayAfter!) is double am)
                        ins.ForecastByModel[a.P.Id] = a.Spent + am;
                }
            }
            else
            {
                ins.Forecast = Pace(ins.Spent, n - FirstActive(slotSpent), period);
                foreach (var a in used)
                {
                    if (a.Spent <= 0 || a.Slots == null) continue;
                    ins.ForecastByModel[a.P.Id] = Pace(a.Spent, n - FirstActive(a.Slots), period).Value;
                }
            }
        }

        ins.Projects = BuildProjects(projects.Values);
        ins.CacheSaved = Math.Max(0, savedRaw) * fx / 1_000_000;
        ins.CacheHitRate = promptAll > 0 ? cacheRead / promptAll : 0;
        ins.LastHour = lastHour;
        foreach (var a in accs.Values)
            if (a.LastTicks > 0) ins.LastActivity[a.P.Id] = new DateTime(a.LastTicks, DateTimeKind.Utc);
        return ins;
    }

    /// <summary>Mean spend after this time of day over the previous days that had any spend; null with no such day.</summary>
    static double? AverageAfter(double[] total, double[] after)
    {
        double sum = 0;
        var count = 0;
        for (var k = 1; k <= 14; k++)
        {
            if (total[k] <= 0) continue;
            sum += after[k];
            count++;
        }
        return count == 0 ? null : sum / count;
    }

    static int FirstActive(double[] spent)
    {
        for (var i = 0; i < spent.Length; i++) if (spent[i] > 0) return i;
        return 0;
    }

    /// <summary>Week: per 30 days; month: per day. Over the days since the first active one.</summary>
    static Forecast Pace(double spent, int elapsedDays, Period period)
    {
        var d = Math.Max(1, elapsedDays);
        return period == Period.Week
            ? new Forecast(ForecastKind.Per30Days, spent / d * 30)
            : new Forecast(ForecastKind.PerDay, spent / d);
    }

    // MARK: projects

    static readonly string DefaultHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string[] DefaultTemps = BuildTemps();

    static string[] BuildTemps()
    {
        var list = new List<string> { "/tmp", "/private/tmp", "/private/var/folders", "/var/folders" };
        foreach (var t in new[] { Path.GetTempPath(), Environment.GetEnvironmentVariable("TEMP"), Environment.GetEnvironmentVariable("TMP") })
            if (!string.IsNullOrWhiteSpace(t)) list.Add(t);
        return list.ToArray();
    }

    static string Norm(string p)
    {
        var s = p.Trim().Replace('\\', '/');
        var t = s.TrimEnd('/');
        return t.Length == 0 && s.Length > 0 ? "/" : t;
    }

    static bool IsUnder(string path, string root)
    {
        var r = Norm(root);
        if (r.Length == 0 || r == "/") return false;
        return path.Equals(r, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    const string WindowsTemp = "/appdata/local/temp";

    /// <summary>Last path component; the home folder is "Home", temp folders "Temporary", no path "Unknown". Either separator works.</summary>
    public static string ProjectName(string path, string? home = null, IReadOnlyList<string>? tempRoots = null)
    {
        var p = Norm(path ?? "");
        if (p.Length == 0) return "Unknown";
        var h = Norm(home ?? DefaultHome);
        if (h.Length > 0 && p.Equals(h, StringComparison.OrdinalIgnoreCase)) return "Home";
        foreach (var root in tempRoots ?? DefaultTemps)
            if (IsUnder(p, root)) return "Temporary";
        var w = p.IndexOf(WindowsTemp, StringComparison.OrdinalIgnoreCase);
        if (w >= 0 && (w + WindowsTemp.Length == p.Length || p[w + WindowsTemp.Length] == '/')) return "Temporary";
        var i = p.LastIndexOf('/');
        var last = i < 0 ? p : p[(i + 1)..];
        return last.Length == 0 ? p : last;
    }

    static string WithParent(string path, string name)
    {
        var p = Norm(path);
        var i = p.LastIndexOf('/');
        if (i <= 0) return name;
        var parent = p[..i];
        var j = parent.LastIndexOf('/');
        var pn = j < 0 ? parent : parent[(j + 1)..];
        return pn.Length == 0 ? name : pn + "/" + name;
    }

    static List<ProjectUsage> BuildProjects(IEnumerable<ProjAcc> all)
    {
        var list = new List<ProjectUsage>();
        ProjectUsage? temp = null;
        foreach (var p in all.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            var name = ProjectName(p.Path);
            if (name == "Temporary")
            {
                temp ??= new ProjectUsage { Id = p.Path, Name = name };
                temp.Spent += p.Spent;
                temp.Tokens += p.Tokens;
                temp.Requests += p.Requests;
                continue;
            }
            list.Add(new ProjectUsage { Id = p.Path, Name = name, Spent = p.Spent, Tokens = p.Tokens, Requests = p.Requests });
        }
        if (temp != null) list.Add(temp);

        foreach (var g in list.Where(x => x.Name != "Home" && x.Name != "Temporary" && x.Name != "Unknown")
                     .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Where(grp => grp.Count() > 1).ToList())
            foreach (var x in g) x.Name = WithParent(x.Id, x.Name);

        return list.OrderByDescending(x => x.Spent).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
    }

    // MARK: demo and manual

    static readonly string[] DemoProjects = { "web-app", "api-server", "mobile", "data-pipeline", "docs" };
    static readonly double[] DemoShares = { 0.34, 0.27, 0.18, 0.13, 0.08 };

    static double Gauss(double x, double mean, double width)
    {
        var z = (x - mean) / width;
        return Math.Exp(-z * z);
    }

    /// <summary>Quiet nights, a morning hump and an afternoon hump.</summary>
    static double HourShape(double h) =>
        0.03 + Gauss(h, 10.5, 1.8) + 0.85 * Gauss(h, 15.5, 2.0) + 0.12 * Gauss(h, 21, 1.5);

    static double DayShape(DayOfWeek d) => d == DayOfWeek.Saturday ? 0.35 : d == DayOfWeek.Sunday ? 0.3 : 1.0;

    /// <summary>Stable pseudo-random 0..1 from a name and an index (string.GetHashCode differs per run).</summary>
    static double Hash01(string id, int i)
    {
        unchecked
        {
            var h = 2166136261u;
            foreach (var ch in id) { h ^= ch; h *= 16777619u; }
            h ^= (uint)(i + 1) * 2654435761u;
            h *= 16777619u;
            h ^= h >> 15;
            return (h & 0xFFFFFF) / (double)0x1000000;
        }
    }

    /// <summary>Demo mode: a deterministic made-up history whose totals equal the rows' totals.</summary>
    public static Insights Spread(IReadOnlyList<UsageRow> rows, Period period, DateTime now, TimeZoneInfo? zone = null)
    {
        var f = new SlotFrame(period, now, zone ?? TimeZoneInfo.Local);
        var n = f.Count;
        var nowT = f.NowUtc.Ticks;
        var ins = new Insights
        {
            Period = period,
            Spent = rows.Sum(r => r.Spent),
            Budget = rows.Sum(r => r.Budget),
            Tokens = rows.Sum(r => r.Usage.Total.Total),
            Requests = rows.Sum(r => r.Requests),
        };

        var shape = new double[n];
        var full = new double[n];
        for (var i = 0; i < n; i++)
        {
            var start = f.Wall(f.Edges[i]);
            full[i] = period == Period.Today ? HourShape(start.Hour + start.Minute / 60.0) : DayShape(start.DayOfWeek);
            shape[i] = f.Edges[i] <= nowT ? full[i] : 0;
            ins.Slots.Add(new Slot { Start = start, End = f.Wall(f.Edges[i + 1]) });
        }
        var shapeSum = shape.Sum();
        var ratio = shapeSum > 0 ? full.Sum() / shapeSum : 1;

        foreach (var row in rows)
        {
            var w = new double[n];
            double sum = 0;
            for (var i = 0; i < n; i++)
            {
                if (shape[i] <= 0) continue;
                w[i] = shape[i] * (0.55 + Hash01(row.Id, i));
                sum += w[i];
            }
            if (sum <= 0) continue;
            var tokens = row.Usage.Total.Total;
            for (var i = 0; i < n; i++)
            {
                if (w[i] <= 0) continue;
                var share = w[i] / sum;
                var slot = ins.Slots[i];
                var spent = row.Spent * share;
                if (spent > 0) slot.ByModel[row.Id] = spent;
                slot.Spent += spent;
                slot.Tokens += tokens * share;
            }
        }

        if (ins.Spent > 0)
        {
            if (period == Period.Today)
            {
                ins.Previous = ins.Spent * 0.86;
                ins.Forecast = new Forecast(ForecastKind.EndOfDay, ins.Spent * ratio);
                foreach (var row in rows) if (row.Spent > 0) ins.ForecastByModel[row.Id] = row.Spent * ratio;
            }
            else if (period == Period.Week)
            {
                ins.Previous = ins.Spent * 1.12;
                ins.Forecast = new Forecast(ForecastKind.Per30Days, ins.Spent / n * 30);
                foreach (var row in rows) if (row.Spent > 0) ins.ForecastByModel[row.Id] = row.Spent / n * 30;
            }
            else
            {
                ins.Forecast = new Forecast(ForecastKind.PerDay, ins.Spent / n);
                foreach (var row in rows) if (row.Spent > 0) ins.ForecastByModel[row.Id] = row.Spent / n;
            }
        }

        var left = ins.Requests;
        for (var i = 0; i < DemoProjects.Length; i++)
        {
            var req = i == DemoProjects.Length - 1 ? left : Math.Min(left, (int)Math.Round(ins.Requests * DemoShares[i]));
            left -= req;
            ins.Projects.Add(new ProjectUsage
            {
                Id = DemoProjects[i], Name = DemoProjects[i], Spent = ins.Spent * DemoShares[i],
                Tokens = ins.Tokens * DemoShares[i], Requests = req,
            });
        }

        ins.CacheHitRate = 0.82;
        ins.CacheSaved = ins.Spent * 0.55;

        var hourStart = nowT - TimeSpan.TicksPerHour;
        for (var i = 0; i < n; i++)
        {
            long s = f.Edges[i], e = f.Edges[i + 1];
            var lo = Math.Max(s, hourStart);
            var hi = Math.Min(e, nowT);
            if (hi > lo && e > s) ins.LastHour += ins.Slots[i].Spent * (hi - lo) / (e - s);
        }

        var nowUtc = new DateTime(nowT, DateTimeKind.Utc);
        for (var i = 0; i < rows.Count; i++)
            ins.LastActivity[rows[i].Id] = i == 0 ? nowUtc : nowUtc.AddMinutes(-(30 + 25 * i));
        return ins;
    }

    /// <summary>Manual mode: totals only.</summary>
    public static Insights Flat(IReadOnlyList<UsageRow> rows, Period period) => new()
    {
        Period = period,
        HasHistory = false,
        Spent = rows.Sum(r => r.Spent),
        Budget = rows.Sum(r => r.Budget),
        Tokens = rows.Sum(r => r.Usage.Total.Total),
        Requests = rows.Sum(r => r.Requests),
    };
}
