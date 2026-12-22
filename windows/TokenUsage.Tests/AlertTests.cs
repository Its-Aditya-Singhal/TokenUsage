using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace TokenUsage.Tests;

public class AlertTests
{
    static readonly DateTime Now = new(2025, 6, 10, 12, 0, 0);

    static List<UsageRow> Rows(double fraction, string id = "m", double budget = 10, bool rates = true) => new()
    {
        new UsageRow
        {
            Id = id, Name = id.ToUpperInvariant(), Icon = "asterisk", ColorIndex = 2,
            Spent = fraction * budget, Budget = budget,
            Rates = rates ? new Rates(1, 1, 1, 1, 1) : Rates.Zero,
        },
    };

    static BudgetAlert? Step(ref AlertState? state, double fraction, Period p = Period.Today, DateTime? now = null) =>
        BudgetAlerts.Update(ref state, Rows(fraction), p, now ?? Now);

    [Fact]
    public void First_call_only_records_where_things_stand()
    {
        AlertState? state = null;
        Assert.Null(Step(ref state, 0.95));
        Assert.NotNull(state);
        Assert.Equal(80, state!.Levels["m"]);
        Assert.Null(Step(ref state, 0.96));
    }

    [Fact]
    public void Crossing_80_then_100_alerts_once_each()
    {
        AlertState? state = null;
        Assert.Null(Step(ref state, 0.10));
        var a = Step(ref state, 0.82);
        Assert.NotNull(a);
        Assert.Equal(80, a!.Level);
        Assert.Equal("M", a.Name);
        Assert.Equal(2, a.ColorIndex);
        Assert.Null(Step(ref state, 0.85));
        var b = Step(ref state, 1.05);
        Assert.Equal(100, b!.Level);
        Assert.Null(Step(ref state, 1.20));
    }

    [Fact]
    public void A_level_rearms_only_below_70_percent()
    {
        AlertState? state = null;
        Step(ref state, 0.10);
        Assert.NotNull(Step(ref state, 0.85));
        Assert.Null(Step(ref state, 0.75));
        Assert.Null(Step(ref state, 0.85));
        Assert.Null(Step(ref state, 0.65));
        Assert.NotNull(Step(ref state, 0.85));
    }

    [Fact]
    public void Jumping_straight_to_100_reports_100()
    {
        AlertState? state = null;
        Step(ref state, 0.10);
        Assert.Equal(100, Step(ref state, 1.3)!.Level);
    }

    [Fact]
    public void Switching_period_resets_silently()
    {
        AlertState? state = null;
        Step(ref state, 0.10, Period.Today);
        Assert.Null(Step(ref state, 0.9, Period.Week));
        Assert.Equal(Period.Week, state!.Period);
        Assert.Null(Step(ref state, 0.9, Period.Week));
    }

    [Fact]
    public void A_new_day_alerts_again_for_today()
    {
        AlertState? state = null;
        Step(ref state, 0.10);
        Assert.NotNull(Step(ref state, 0.9));
        Assert.Null(Step(ref state, 0.9));
        Assert.NotNull(Step(ref state, 0.9, Period.Today, Now.AddDays(1)));
    }

    [Fact]
    public void Rows_without_budget_or_rates_never_alert()
    {
        AlertState? state = null;
        BudgetAlerts.Update(ref state, Rows(0.1), Period.Today, Now);
        Assert.Null(BudgetAlerts.Update(ref state, Rows(2, budget: 0), Period.Today, Now));
        Assert.Null(BudgetAlerts.Update(ref state, Rows(2, rates: false), Period.Today, Now));
    }

    [Fact]
    public void The_most_serious_alert_wins_when_several_cross_together()
    {
        AlertState? state = null;
        var low = new List<UsageRow>(Rows(0.1, "a"));
        low.AddRange(Rows(0.1, "b"));
        BudgetAlerts.Update(ref state, low, Period.Today, Now);
        var high = new List<UsageRow>(Rows(0.85, "a"));
        high.AddRange(Rows(1.1, "b"));
        var alert = BudgetAlerts.Update(ref state, high, Period.Today, Now);
        Assert.Equal("b", alert!.Id);
        Assert.Equal(100, alert.Level);
    }

    [Fact]
    public void State_survives_a_round_trip_through_alerts_json()
    {
        var dir = T.TempDir();
        try
        {
            var path = Path.Combine(dir, "sub", "alerts.json");
            AlertState? state = null;
            Step(ref state, 0.9);
            AlertStore.Save(state, path);
            Assert.False(File.Exists(path + ".tmp"));
            var back = AlertStore.Load(path);
            Assert.NotNull(back);
            Assert.Equal(Period.Today, back!.Period);
            Assert.Equal(80, back.Levels["m"]);
            Assert.Equal(Now.Date, back.Day);
            Assert.Null(AlertStore.Load(Path.Combine(dir, "missing.json")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
