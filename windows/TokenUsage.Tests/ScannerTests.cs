using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace TokenUsage.Tests;

/// <summary>Scans made-up logs in a temp folder. The real profile is never read: the roots are injected.</summary>
public sealed class ScannerTests : IDisposable
{
    readonly string dir = T.TempDir();
    readonly string claude;
    readonly string codex;

    public ScannerTests()
    {
        claude = Path.Combine(dir, "claude", "projects");
        codex = Path.Combine(dir, "codex", "sessions");
        Directory.CreateDirectory(claude);
        Directory.CreateDirectory(codex);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    LogScanner Scanner() => new(new[] { claude }, new[] { codex });

    static string Stamp(int minutesAgo) =>
        DateTime.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    static string Line(string msgId, string model, int output, int minutesAgo = 5, string? cwd = null, string req = "r1")
    {
        var cw = cwd == null ? "" : $"\"cwd\":{Quote(cwd)},";
        return "{\"type\":\"assistant\"," + cw + $"\"timestamp\":\"{Stamp(minutesAgo)}\",\"requestId\":\"{req}\","
               + $"\"message\":{{\"id\":\"{msgId}\",\"model\":\"{model}\",\"usage\":{{\"input_tokens\":10,\"output_tokens\":{output},"
               + "\"cache_read_input_tokens\":0,\"cache_creation_input_tokens\":0}}}\n";
    }

    static string UserLine(string cwd) =>
        "{\"type\":\"user\",\"cwd\":" + Quote(cwd) + ",\"message\":{\"content\":\"hello\"}}\n";

    static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    string Project(string name) => Path.Combine(claude, name);

    string WriteClaude(string name, string text)
    {
        var folder = Project("p1");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".jsonl");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public async Task Reads_records_and_reports_unchanged_rescans()
    {
        WriteClaude("a", Line("m1", "claude-opus-5-5-20260101", 100) + Line("m2", "claude-opus-5-5", 200));
        var s = Scanner();
        var first = await s.ScanAsync();
        Assert.True(first.Changed);
        Assert.Equal(1, first.Files);
        Assert.Equal(2, first.Records.Count);
        // Dated model names are normalized.
        Assert.All(first.Records, r => Assert.Equal("claude-opus-5-5", r.Model));

        var second = await s.ScanAsync();
        Assert.False(second.Changed);
        Assert.Equal(2, second.Records.Count);
    }

    [Fact]
    public async Task An_appended_line_is_added_without_losing_the_rest()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        var s = Scanner();
        Assert.Single((await s.ScanAsync()).Records);

        File.AppendAllText(path, Line("m2", "claude-opus-5-5", 300));
        var again = await s.ScanAsync();
        Assert.True(again.Changed);
        Assert.Equal(2, again.Records.Count);
        Assert.Equal(new[] { 100.0, 300.0 }, again.Records.Select(r => r.Tokens.Output).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task A_result_already_handed_out_is_never_changed_by_a_later_scan()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        var s = Scanner();
        var first = await s.ScanAsync();
        File.AppendAllText(path, Line("m2", "claude-opus-5-5", 300));
        await s.ScanAsync();
        Assert.Single(first.Records);
    }

    [Fact]
    public async Task A_half_written_last_line_waits_for_its_newline()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        var s = Scanner();
        await s.ScanAsync();

        var whole = Line("m2", "claude-opus-5-5", 300);
        var cut = whole.Substring(0, whole.Length / 2);
        File.AppendAllText(path, cut);
        Assert.Single((await s.ScanAsync()).Records);

        File.AppendAllText(path, whole.Substring(cut.Length));
        Assert.Equal(2, (await s.ScanAsync()).Records.Count);
    }

    [Fact]
    public async Task The_same_response_logged_twice_counts_once_with_the_larger_copy()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 50));
        WriteClaude("b", Line("m1", "claude-opus-5-5", 80));
        var s = Scanner();
        var r = await s.ScanAsync();
        Assert.Single(r.Records);
        Assert.Equal(80, r.Records[0].Tokens.Output);

        // A fuller copy arriving later replaces the shorter one in place.
        File.AppendAllText(path, Line("m1", "claude-opus-5-5", 120));
        var after = await s.ScanAsync();
        Assert.Single(after.Records);
        Assert.Equal(120, after.Records[0].Tokens.Output);
    }

    [Fact]
    public async Task A_replaced_file_is_read_again_from_the_start()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 100) + Line("m2", "claude-opus-5-5", 100));
        var s = Scanner();
        Assert.Equal(2, (await s.ScanAsync()).Records.Count);

        File.Delete(path);
        File.WriteAllText(path, Line("n1", "claude-opus-5-5", 7), new UTF8Encoding(false));
        var after = await s.ScanAsync();
        Assert.True(after.Changed);
        Assert.Single(after.Records);
        Assert.Equal("c:n1:r1", after.Records[0].Key);
    }

    [Fact]
    public async Task A_deleted_file_drops_its_records()
    {
        var a = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        WriteClaude("b", Line("m2", "claude-opus-5-5", 100));
        var s = Scanner();
        Assert.Equal(2, (await s.ScanAsync()).Records.Count);

        File.Delete(a);
        var full = await s.ScanAsync();
        Assert.Single(full.Records);
        Assert.Equal(1, full.Files);
    }

    [Fact]
    public async Task A_subset_scan_reads_only_the_named_files_and_notices_deletion()
    {
        var a = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        var b = WriteClaude("b", Line("m2", "claude-opus-5-5", 100));
        var s = Scanner();
        await s.ScanAsync();

        File.AppendAllText(a, Line("m3", "claude-opus-5-5", 5));
        File.AppendAllText(b, Line("m4", "claude-opus-5-5", 5));
        var one = await s.ScanAsync(new HashSet<string> { a });
        Assert.Equal(3, one.Records.Count);

        File.Delete(b);
        var gone = await s.ScanAsync(new HashSet<string> { b });
        Assert.Equal(2, gone.Records.Count);
        Assert.Equal(1, gone.Files);

        // A path outside every known root is ignored.
        var outside = Path.Combine(dir, "elsewhere.jsonl");
        File.WriteAllText(outside, Line("x1", "claude-opus-5-5", 1));
        var same = await s.ScanAsync(new HashSet<string> { outside });
        Assert.Equal(2, same.Records.Count);

        // A folder is expanded.
        File.AppendAllText(a, Line("m5", "claude-opus-5-5", 5));
        var folder = await s.ScanAsync(new HashSet<string> { Project("p1") });
        Assert.Equal(3, folder.Records.Count);
    }

    [Fact]
    public async Task A_file_still_open_for_writing_can_be_read()
    {
        var folder = Project("p1");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "live.jsonl");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        var bytes = Encoding.UTF8.GetBytes(Line("m1", "claude-opus-5-5", 100));
        writer.Write(bytes, 0, bytes.Length);
        writer.Flush();

        var r = await Scanner().ScanAsync();
        Assert.Single(r.Records);
    }

    [Fact]
    public async Task Old_files_outside_the_window_are_skipped()
    {
        var path = WriteClaude("old", Line("m1", "claude-opus-5-5", 100));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-60));
        var r = await Scanner().ScanAsync();
        Assert.Empty(r.Records);
        Assert.Equal(0, r.Files);
    }

    [Fact]
    public async Task Project_comes_from_the_first_working_directory_and_is_shared_between_records()
    {
        var cwd = Path.Combine(dir, "work", "shop-app");
        var text = UserLine(cwd + Path.DirectorySeparatorChar + ".claude" + Path.DirectorySeparatorChar + "worktrees" + Path.DirectorySeparatorChar + "x")
                   + Line("m1", "claude-opus-5-5", 100) + Line("m2", "claude-opus-5-5", 100, cwd: "/some/other");
        WriteClaude("a", text);
        var r = await Scanner().ScanAsync();
        Assert.Equal(2, r.Records.Count);
        Assert.All(r.Records, x => Assert.Equal(cwd, x.Project));
        Assert.Same(r.Records[0].Project, r.Records[1].Project);
        Assert.Same(r.Records[0].Model, r.Records[1].Model);
    }

    [Fact]
    public async Task A_project_found_late_is_given_to_earlier_records()
    {
        var path = WriteClaude("a", Line("m1", "claude-opus-5-5", 100));
        var s = Scanner();
        Assert.Equal("", (await s.ScanAsync()).Records[0].Project);

        File.AppendAllText(path, Line("m2", "claude-opus-5-5", 100, cwd: "/work/api"));
        var r = await s.ScanAsync();
        Assert.All(r.Records, x => Assert.Equal("/work/api", x.Project));
    }

    [Fact]
    public async Task Codex_carries_the_model_across_appended_lines_and_reads_the_project()
    {
        var path = Path.Combine(codex, "2026", "rollout.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string Usage(string id, int output) =>
            "{\"type\":\"token_usage_record\",\"timestamp\":\"" + Stamp(3) + "\",\"payload\":{\"response_id\":\"" + id
            + "\",\"usage\":{\"input_tokens\":100,\"cached_input_tokens\":40,\"output_tokens\":" + output + "}}}\n";
        var meta = "{\"type\":\"session_meta\",\"payload\":{\"cwd\":\"/work/cli\"}}\n"
                   + "{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6.3-astra\"}}\n";
        File.WriteAllText(path, meta + Usage("r1", 10));

        var s = Scanner();
        var first = await s.ScanAsync();
        Assert.Single(first.Records);
        Assert.Equal("gpt-6.3-astra", first.Records[0].Model);
        Assert.Equal("/work/cli", first.Records[0].Project);
        Assert.Equal(40, first.Records[0].Tokens.CacheRead);
        Assert.Equal(60, first.Records[0].Tokens.Input);

        // The appended line has no turn_context of its own: the model is remembered.
        File.AppendAllText(path, Usage("r2", 20));
        var second = await s.ScanAsync();
        Assert.Equal(2, second.Records.Count);
        Assert.All(second.Records, x => Assert.Equal("gpt-6.3-astra", x.Model));
        Assert.All(second.Records, x => Assert.Equal("/work/cli", x.Project));
    }

    [Fact]
    public void Roots_are_listed_whether_or_not_they_exist()
    {
        Assert.NotEmpty(LogScanner.Roots);
        var s = new LogScanner(new[] { Path.Combine(dir, "nope") }, Array.Empty<string>());
        Assert.Equal(new[] { Path.Combine(dir, "nope") }, s.ScanRoots.ToArray());
    }
}
