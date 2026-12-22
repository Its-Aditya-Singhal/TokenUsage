using System;
using System.IO;
using System.Linq;
using Xunit;

namespace TokenUsage.Tests;

public class SettingsTests
{
    // A settings.json as 1.0 wrote it: no catalogVersion, zero-rate models that were saved before prices existed.
    const string Version1 = @"{
  ""ringDisplay"": ""moneyAndPercent"",
  ""mode"": ""live"",
  ""period"": ""week"",
  ""currency"": ""EUR"",
  ""fx"": { ""USD"": 1, ""EUR"": 0.9 },
  ""demoMultiplier"": 7,
  ""models"": [
    { ""id"": ""claude-sonnet-5-5"", ""name"": ""sonnet"", ""icon"": ""cpu"", ""colorIndex"": 5,
      ""rates"": { ""input"": 0, ""cacheWrite5m"": 0, ""cacheWrite1h"": 0, ""cacheRead"": 0, ""output"": 0 },
      ""monthlyBudget"": 250, ""visible"": false },
    { ""id"": ""my-own-model"", ""name"": ""Mine"", ""icon"": ""cpu"", ""colorIndex"": 3,
      ""rates"": { ""input"": 9, ""cacheWrite5m"": 9, ""cacheWrite1h"": 9, ""cacheRead"": 1, ""output"": 30 },
      ""monthlyBudget"": 42, ""visible"": true },
    { ""id"": ""claude-opus-4-1"", ""name"": ""old opus"", ""icon"": ""cpu"", ""colorIndex"": 1,
      ""rates"": { ""input"": 0, ""cacheWrite5m"": 0, ""cacheWrite1h"": 0, ""cacheRead"": 0, ""output"": 0 },
      ""monthlyBudget"": 60, ""visible"": true }
  ],
  ""manualTokens"": { ""claude-sonnet-5-5"": { ""input"": 1000, ""output"": 2000 } },
  ""alerts"": false,
  ""welcomed"": true
}";

    static string Write(string dir, string text)
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Loading_1_0_settings_keeps_everything_the_user_set()
    {
        var dir = T.TempDir();
        try
        {
            var s = Settings.Load(Write(dir, Version1));

            Assert.Equal("EUR", s.Currency);
            Assert.Equal(Period.Week, s.Period);
            Assert.Equal(RingDisplay.MoneyAndPercent, s.RingDisplay);
            Assert.Equal(7, s.DemoMultiplier);
            Assert.False(s.Alerts);
            Assert.True(s.Welcomed);
            Assert.Equal(0.9, s.Fx["EUR"]);
            Assert.Equal(1000, s.ManualTokens["claude-sonnet-5-5"].Input);
            Assert.Equal(2000, s.ManualTokens["claude-sonnet-5-5"].Output);

            var sonnet = s.Models.Single(m => m.Id == "claude-sonnet-5-5");
            Assert.Equal(250, sonnet.MonthlyBudget);
            Assert.False(sonnet.Visible);
            Assert.Equal(5, sonnet.ColorIndex);
            Assert.False(sonnet.Rates.IsZero);
            Assert.Equal("Claude Sonnet 5.5", sonnet.Name);

            var mine = s.Models.Single(m => m.Id == "my-own-model");
            Assert.Equal("Mine", mine.Name);
            Assert.Equal(9, mine.Rates.Input);
            Assert.Equal(42, mine.MonthlyBudget);

            var old = s.Models.Single(m => m.Id == "claude-opus-4-1");
            Assert.False(old.Rates.IsZero);
            Assert.Equal(60, old.MonthlyBudget);

            Assert.Equal(Catalog.Version, s.CatalogVersion);
            Assert.Contains(s.Models, m => m.Id == "claude-opus-5-6");
            Assert.Equal(1, s.Models.Count(m => m.Id == "claude-opus-5-5"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Upgrading_twice_changes_nothing_and_a_hand_edited_price_is_never_overwritten()
    {
        var dir = T.TempDir();
        try
        {
            var path = Write(dir, Version1);
            var once = Settings.Load(path);
            once.Models.Single(m => m.Id == "claude-sonnet-5-5").Rates.Input = 77;
            once.Save(path);
            var twice = Settings.Load(path);
            Assert.True(once.SameAs(twice));
            Assert.Equal(77, twice.Models.Single(m => m.Id == "claude-sonnet-5-5").Rates.Input);
            Assert.True(twice.SameAs(Catalog.Upgrade(twice.Clone())));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Save_leaves_no_temp_file_and_creates_the_folder()
    {
        var dir = T.TempDir();
        try
        {
            var path = Path.Combine(dir, "nested", "settings.json");
            new Settings().Save(path);
            new Settings { Currency = "GBP" }.Save(path);
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Equal("GBP", Settings.Load(path).Currency);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_unreadable_file_is_kept_aside_and_defaults_are_used()
    {
        var dir = T.TempDir();
        try
        {
            var path = Write(dir, "{ this is not json");
            var s = Settings.Load(path);
            Assert.Equal("USD", s.Currency);
            Assert.True(File.Exists(path + ".bad"));
            Assert.Equal("{ this is not json", File.ReadAllText(path + ".bad"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Known_returns_a_fresh_copy_and_null_for_strangers()
    {
        var a = Catalog.Known("claude-opus-4-1");
        var b = Catalog.Known("claude-opus-4-1");
        Assert.NotNull(a);
        Assert.NotSame(a, b);
        a!.Rates.Input = 12345;
        Assert.NotEqual(12345, b!.Rates.Input);
        Assert.NotNull(Catalog.Known("claude-opus-5-6-20260101"));
        Assert.Null(Catalog.Known("never-heard-of-it"));
        Assert.False(Catalog.Unknown("claude-sonnet-4-5", 3).Rates.IsZero);
        Assert.True(Catalog.Unknown("never-heard-of-it", 3).Rates.IsZero);
    }

    [Fact]
    public void Formatting_helpers()
    {
        Assert.Null(Fmt.Change(5, null));
        Assert.Null(Fmt.Change(5, 0));
        Assert.Equal("No change", Fmt.Change(5, 5));
        Assert.Equal("vs yesterday by now", Fmt.ChangeLabel(Period.Today));
        Assert.Equal("", Fmt.ChangeLabel(Period.Month));
        Assert.Equal("$0", Fmt.MoneyAxis(0, "$"));
        Assert.Equal("$1.2K", Fmt.MoneyAxis(1234, "$"));
        Assert.Equal("Just now", Fmt.Ago(DateTime.UtcNow.AddSeconds(-5), DateTime.UtcNow));
        Assert.Equal("5 min ago", Fmt.Ago(DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow));
    }
}
