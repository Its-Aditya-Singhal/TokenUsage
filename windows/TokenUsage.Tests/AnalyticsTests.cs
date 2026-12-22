using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TokenUsage.Tests;

public class SlotTests
{
    static readonly TimeZoneInfo Zone = T.NewYork();

    static Insights Run(Period p, DateTime now, IReadOnlyList<UsageRecord> records, params ModelPricing[] models) =>
        Analytics.Compute(records, T.Config(p, models), now, Zone);

    [Fact]
    public void Today_has_24_hourly_slots_on_a_normal_day()
    {
        var ins = Run(Period.Today, T.Ny(2025, 6, 10, 12), new List<UsageRecord>(), T.Model("m"));
        Assert.Equal(24, ins.Slots.Count);
        Assert.Equal(new DateTime(2025, 6, 10, 0, 0, 0), ins.Slots[0].Start);
        Assert.Equal(new DateTime(2025, 6, 11, 0, 0, 0), ins.Slots[23].End);
    }

    [Fact]
    public void Spring_forward_day_has_23_slots_and_skips_two_oclock()
    {
        var m = T.Model("m");
        var at = T.Ny(2025, 3, 9, 3, 30);
        var ins = Run(Period.Today, T.Ny(2025, 3, 9, 12), new List<UsageRecord> { T.Rec("a", at, "m") }, m);
        Assert.Equal(23, ins.Slots.Count);
        Assert.Equal(3, ins.Slots[2].Start.Hour);
        Assert.Equal(1.0, ins.Slots[2].Spent, 6);
        Assert.Equal(1.0, ins.Slots.Sum(s => s.Spent), 6);
    }

    [Fact]
    public void Fall_back_day_has_25_slots_and_keeps_both_one_oclocks_apart()
    {
        var m = T.Model("m");
        // 01:30 happens twice: 05:30 UTC (EDT) and 06:30 UTC (EST).
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Utc(2025, 11, 2, 5, 30), "m"),
            T.Rec("b", T.Utc(2025, 11, 2, 6, 30), "m", 2_000_000),
        };
        var ins = Run(Period.Today, T.Ny(2025, 11, 2, 12), records, m);
        Assert.Equal(25, ins.Slots.Count);
        Assert.Equal(1.0, ins.Slots[1].Spent, 6);
        Assert.Equal(2.0, ins.Slots[2].Spent, 6);
    }

    [Fact]
    public void Week_has_7_slots_and_month_30()
    {
        var now = T.Ny(2025, 6, 10, 12);
        Assert.Equal(7, Run(Period.Week, now, new List<UsageRecord>(), T.Model("m")).Slots.Count);
        Assert.Equal(30, Run(Period.Month, now, new List<UsageRecord>(), T.Model("m")).Slots.Count);
    }

    [Fact]
    public void Slots_split_spend_by_model()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 10, 9, 10), "m1"),
            T.Rec("b", T.Ny(2025, 6, 10, 9, 40), "m2", 3_000_000),
        };
        var ins = Run(Period.Today, T.Ny(2025, 6, 10, 12), records, T.Model("m1"), T.Model("m2"));
        Assert.Equal(1.0, ins.Slots[9].ByModel["m1"], 6);
        Assert.Equal(3.0, ins.Slots[9].ByModel["m2"], 6);
        Assert.Equal(new[] { 0.0, 3.0 }, ins.History("m2").Skip(8).Take(2).ToArray());
    }
}

public class PreviousAndForecastTests
{
    static readonly TimeZoneInfo Zone = T.NewYork();
    static readonly DateTime Noon = T.Ny(2025, 6, 10, 12);

    static Insights Run(Period p, DateTime now, IReadOnlyList<UsageRecord> records, params ModelPricing[] models) =>
        Analytics.Compute(records, T.Config(p, models), now, Zone);

    [Fact]
    public void Today_previous_is_yesterday_up_to_the_same_time_of_day()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 9, 9), "m", 2_000_000),
            T.Rec("b", T.Ny(2025, 6, 9, 15), "m", 5_000_000),
            T.Rec("c", T.Ny(2025, 6, 10, 10), "m"),
        };
        var ins = Run(Period.Today, Noon, records, T.Model("m"));
        Assert.Equal(1.0, ins.Spent, 6);
        Assert.Equal(2.0, ins.Previous!.Value, 6);
        var f = ins.Forecast;
        Assert.NotNull(f);
        Assert.Equal(ForecastKind.EndOfDay, f!.Value.Kind);
        Assert.Equal(6.0, f.Value.Value, 6);
    }

    [Fact]
    public void Today_forecast_averages_the_rest_of_the_day_over_active_days()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 9, 15), "m", 4_000_000),
            T.Rec("b", T.Ny(2025, 6, 8, 15), "m", 6_000_000),
            T.Rec("c", T.Ny(2025, 6, 10, 10), "m", 3_000_000),
        };
        var ins = Run(Period.Today, Noon, records, T.Model("m"));
        Assert.Equal(8.0, ins.Forecast!.Value.Value, 6);
        Assert.Equal(8.0, ins.ForecastByModel["m"], 6);
    }

    [Fact]
    public void Today_forecast_is_null_without_earlier_active_days()
    {
        var ins = Run(Period.Today, Noon, new List<UsageRecord> { T.Rec("c", T.Ny(2025, 6, 10, 10), "m") }, T.Model("m"));
        Assert.Null(ins.Forecast);
        Assert.Null(ins.Previous);
    }

    [Fact]
    public void Week_previous_and_pace()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 1, 10), "m", 2_000_000),   // the 7 days before the week
            T.Rec("b", T.Ny(2025, 6, 8, 10), "m", 3_000_000),
            T.Rec("c", T.Ny(2025, 6, 10, 10), "m", 3_000_000),
        };
        var ins = Run(Period.Week, Noon, records, T.Model("m"));
        Assert.Equal(6.0, ins.Spent, 6);
        Assert.Equal(2.0, ins.Previous!.Value, 6);
        Assert.Equal(ForecastKind.Per30Days, ins.Forecast!.Value.Kind);
        // First active day is the 8th: three days so far.
        Assert.Equal(6.0 / 3 * 30, ins.Forecast!.Value.Value, 6);
    }

    [Fact]
    public void Month_has_no_previous_and_forecasts_per_day()
    {
        var records = new List<UsageRecord> { T.Rec("a", T.Ny(2025, 6, 9, 10), "m", 4_000_000) };
        var ins = Run(Period.Month, Noon, records, T.Model("m"));
        Assert.Null(ins.Previous);
        Assert.Equal(ForecastKind.PerDay, ins.Forecast!.Value.Kind);
        Assert.Equal(2.0, ins.Forecast!.Value.Value, 6);
    }
}

public class VisibilityAndTotalsTests
{
    static readonly TimeZoneInfo Zone = T.NewYork();
    static readonly DateTime Noon = T.Ny(2025, 6, 10, 12);

    [Fact]
    public void Hidden_and_unknown_models_are_left_out_everywhere()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 10, 9), "shown"),
            T.Rec("b", T.Ny(2025, 6, 10, 9), "hidden", 5_000_000),
            T.Rec("c", T.Ny(2025, 6, 10, 9), "unknown", 7_000_000),
        };
        var s = T.Config(Period.Today, T.Model("shown"), T.Model("hidden", visible: false));
        var ins = Analytics.Compute(records, s, Noon, Zone);
        Assert.Equal(1.0, ins.Spent, 6);
        Assert.Equal(1, ins.Requests);
        Assert.True(ins.LastActivity.ContainsKey("shown"));
        Assert.False(ins.LastActivity.ContainsKey("hidden"));
        Assert.False(ins.LastActivity.ContainsKey("unknown"));
    }

    [Fact]
    public void Totals_equal_the_rows_with_long_context_pricing()
    {
        var m = T.Model("m", budget: 300);
        m.LongThreshold = 100_000;
        m.LongRates = new Rates(2, 2, 2, 2, 2);
        var small = new TokenBucket { Input = 50_000, Output = 500_000 };
        var large = new TokenBucket { Input = 150_000, Output = 500_000 };
        var records = new List<UsageRecord>
        {
            T.Rec("a", T.Ny(2025, 6, 10, 8), "m", small),
            T.Rec("b", T.Ny(2025, 6, 10, 9), "m", large),
        };
        var s = T.Config(Period.Week, m);
        var ins = Analytics.Compute(records, s, Noon, Zone);

        // What the rows hold: standard and long requests are priced apart.
        var usage = new ModelUsage { Standard = small, Long = large, Requests = 2 };
        var rowSpent = m.Cost(usage);
        Assert.Equal(rowSpent, ins.Spent, 9);
        Assert.Equal(rowSpent, ins.Slots.Sum(x => x.Spent), 9);
        Assert.Equal(rowSpent, ins.Projects.Sum(x => x.Spent), 9);
        Assert.Equal(300.0 * 7 / 30, ins.Budget, 9);
        Assert.Equal(small.Total + large.Total, ins.Tokens, 6);
    }

    [Fact]
    public void Display_currency_scales_everything()
    {
        var s = T.Config(Period.Today, T.Model("m"));
        s.Currency = "EUR";
        s.Fx["EUR"] = 0.5;
        var ins = Analytics.Compute(new List<UsageRecord> { T.Rec("a", T.Ny(2025, 6, 10, 9), "m", 4_000_000) }, s, Noon, Zone);
        Assert.Equal(2.0, ins.Spent, 9);
        Assert.Equal(2.0, ins.Slots[9].Spent, 9);
    }

    [Fact]
    public void Last_hour_and_last_activity()
    {
        var records = new List<UsageRecord>
        {
            T.Rec("a", Noon.AddMinutes(-30), "m"),
            T.Rec("b", Noon.AddHours(-3), "m"),
        };
        var ins = Analytics.Compute(records, T.Config(Period.Today, T.Model("m")), Noon, Zone);
        Assert.Equal(1.0, ins.LastHour, 6);
        Assert.Equal(Noon.AddMinutes(-30), ins.LastActivity["m"]);
    }

    [Fact]
    public void Cache_savings_and_hit_rate()
    {
        var m = new ModelPricing("m", "m", "cpu", 0, new Rates(3, 3.75, 6, 0.30, 15));
        var read = new TokenBucket { Input = 1000, CacheRead = 9000 };
        var ins = Analytics.Compute(new List<UsageRecord> { T.Rec("a", T.Ny(2025, 6, 10, 9), "m", read) },
            T.Config(Period.Today, m), Noon, Zone);
        Assert.Equal(0.0243, ins.CacheSaved, 6);
        Assert.Equal(0.9, ins.CacheHitRate, 6);
    }

    [Fact]
    public void Cache_savings_never_go_negative()
    {
        var m = new ModelPricing("m", "m", "cpu", 0, new Rates(3, 3.75, 6, 0.30, 15));
        var write = new TokenBucket { CacheWrite5m = 10_000 };
        var ins = Analytics.Compute(new List<UsageRecord> { T.Rec("a", T.Ny(2025, 6, 10, 9), "m", write) },
            T.Config(Period.Today, m), Noon, Zone);
        Assert.Equal(0.0, ins.CacheSaved, 9);
        Assert.Equal(0.0, ins.CacheHitRate, 9);
    }
}

public class SpreadTests
{
    static readonly TimeZoneInfo Zone = T.NewYork();
    static readonly DateTime Now = T.Ny(2025, 6, 10, 14, 20);

    static List<UsageRow> Rows() => new()
    {
        new UsageRow { Id = "a", Name = "A", Spent = 12.5, Budget = 30, Rates = new Rates(1, 1, 1, 1, 1),
                       Usage = new ModelUsage { Standard = new TokenBucket { Output = 5_000_000 }, Requests = 41 } },
        new UsageRow { Id = "b", Name = "B", Spent = 4.25, Budget = 20, Rates = new Rates(1, 1, 1, 1, 1),
                       Usage = new ModelUsage { Standard = new TokenBucket { Output = 1_000_000 }, Requests = 7 } },
    };

    [Theory]
    [InlineData(Period.Today)]
    [InlineData(Period.Week)]
    [InlineData(Period.Month)]
    public void Totals_match_the_rows(Period p)
    {
        var rows = Rows();
        var ins = Analytics.Spread(rows, p, Now, Zone);
        Assert.Equal(16.75, ins.Spent, 6);
        Assert.Equal(16.75, ins.Slots.Sum(s => s.Spent), 6);
        Assert.Equal(16.75, ins.Projects.Sum(x => x.Spent), 6);
        Assert.Equal(48, ins.Requests);
        Assert.Equal(48, ins.Projects.Sum(x => x.Requests));
        Assert.Equal(6_000_000.0, ins.Slots.Sum(s => s.Tokens), 3);
        Assert.Equal(5, ins.Projects.Count);
    }

    [Fact]
    public void Same_input_gives_the_same_picture()
    {
        var a = Analytics.Spread(Rows(), Period.Today, Now, Zone);
        var b = Analytics.Spread(Rows(), Period.Today, Now, Zone);
        Assert.Equal(a.Slots.Select(s => s.Spent), b.Slots.Select(s => s.Spent));
        Assert.Equal(a.Forecast, b.Forecast);
        Assert.Equal(a.Previous, b.Previous);
    }

    [Fact]
    public void Nothing_is_spent_in_the_future()
    {
        var ins = Analytics.Spread(Rows(), Period.Today, Now, Zone);
        var nowWall = TimeZoneInfo.ConvertTimeFromUtc(Now, Zone);
        foreach (var slot in ins.Slots.Where(x => x.Start > nowWall)) Assert.Equal(0.0, slot.Spent);
        Assert.Contains(ins.Slots, s => s.Spent > 0);
    }

    [Fact]
    public void Newest_model_was_active_just_now()
    {
        var ins = Analytics.Spread(Rows(), Period.Today, Now, Zone);
        Assert.Equal(Now, ins.LastActivity["a"]);
        Assert.True(ins.LastActivity["b"] < Now);
        Assert.NotNull(ins.Forecast);
        Assert.NotNull(ins.Previous);
    }

    [Fact]
    public void Flat_has_totals_and_no_history()
    {
        var ins = Analytics.Flat(Rows(), Period.Week);
        Assert.False(ins.HasHistory);
        Assert.Equal(16.75, ins.Spent, 6);
        Assert.Equal(48, ins.Requests);
        Assert.Empty(ins.Slots);
    }
}
