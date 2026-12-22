using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TokenUsage.Tests;

public class ProjectTests
{
    static readonly string[] NoTemp = Array.Empty<string>();

    [Theory]
    [InlineData(@"C:\Users\sam\work\shop-app", "shop-app")]
    [InlineData(@"C:\Users\sam\work\shop-app\", "shop-app")]
    [InlineData("/home/sam/work/api-server", "api-server")]
    [InlineData("D:/code/mixed\\separators", "separators")]
    [InlineData("/", "/")]
    public void Name_is_the_last_component_for_either_separator(string path, string name)
    {
        Assert.Equal(name, Analytics.ProjectName(path, @"C:\Users\sam", NoTemp));
    }

    [Fact]
    public void Home_temp_and_empty_have_their_own_names()
    {
        Assert.Equal("Home", Analytics.ProjectName(@"c:\users\SAM\", @"C:\Users\sam", NoTemp));
        Assert.Equal("Home", Analytics.ProjectName("/home/sam", "/home/sam", NoTemp));
        Assert.Equal("Temporary", Analytics.ProjectName("/tmp/scratch", "/home/sam", new[] { "/tmp" }));
        Assert.Equal("Temporary", Analytics.ProjectName(@"C:\Users\sam\AppData\Local\Temp\x1", @"C:\Users\sam", NoTemp));
        Assert.Equal("Temporary", Analytics.ProjectName(@"C:\Users\sam\AppData\Local\Temp", @"C:\Users\sam", NoTemp));
        Assert.Equal("Unknown", Analytics.ProjectName("", "/home/sam", NoTemp));
        Assert.Equal("sam-tmp", Analytics.ProjectName("/home/sam-tmp", "/home/sam", new[] { "/home/sam" + "x" }));
    }

    [Fact]
    public void Worktree_folders_belong_to_their_project()
    {
        Assert.Equal("/home/sam/app", LogScanner.CleanProject("/home/sam/app/.claude/worktrees/feature-1"));
        Assert.Equal(@"C:\work\app", LogScanner.CleanProject(@"C:\work\app\.claude\worktrees\x"));
        Assert.Equal(@"C:\work\app", LogScanner.CleanProject(@"C:\work\app\"));
        Assert.Equal("/home/sam/app", LogScanner.CleanProject("/home/sam/app/.CLAUDE/Worktrees/a/b"));
    }

    [Fact]
    public void Compute_groups_projects_and_names_clashes_with_their_parent()
    {
        var now = T.Ny(2025, 6, 10, 12);
        var at = T.Ny(2025, 6, 10, 9);
        var records = new List<UsageRecord>
        {
            T.Rec("1", at, "m", 1_000_000, "/w/a/web"),
            T.Rec("2", at, "m", 2_000_000, "/w/b/web"),
            T.Rec("3", at, "m", 4_000_000, "/tmp/one"),
            T.Rec("4", at, "m", 8_000_000, "/tmp/two"),
            T.Rec("5", at, "m", 16_000_000, ""),
            T.Rec("6", at, "m", 1_000_000, "/W/A/WEB"),
        };
        var ins = Analytics.Compute(records, T.Config(Period.Today, T.Model("m")), now, T.NewYork());

        Assert.Equal(new[] { "Unknown", "Temporary", "a/web", "b/web" }, ins.Projects.Select(p => p.Name).ToArray());
        var temp = ins.Projects.Single(p => p.Name == "Temporary");
        Assert.Equal(12.0, temp.Spent, 6);
        Assert.Equal(2, temp.Requests);
        // Same folder written in another case is one project.
        Assert.Equal(2.0, ins.Projects.Single(p => p.Name == "a/web").Spent, 6);
        Assert.Equal(ins.Spent, ins.Projects.Sum(p => p.Spent), 6);
        Assert.Equal(ins.Spent, ins.Slots.Sum(s => s.Spent), 6);
    }
}
