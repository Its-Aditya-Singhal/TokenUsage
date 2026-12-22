using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Xunit;

namespace TokenUsage.Tests;

/// <summary>These use real file system events, so they wait generously. Quick when the machine is quiet.</summary>
public sealed class WatcherTests : IDisposable
{
    readonly string dir = T.TempDir();
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    sealed class Sink
    {
        readonly object gate = new();
        public readonly List<IReadOnlySet<string>?> Calls = new();
        public readonly ManualResetEventSlim Signal = new(false);

        public void Add(IReadOnlySet<string>? paths)
        {
            lock (gate) Calls.Add(paths);
            Signal.Set();
        }

        public bool Wait(Func<List<IReadOnlySet<string>?>, bool> done)
        {
            var end = DateTime.UtcNow + Patience;
            while (DateTime.UtcNow < end)
            {
                lock (gate) if (done(Calls)) return true;
                Signal.Wait(200);
                Signal.Reset();
            }
            lock (gate) return done(Calls);
        }
    }

    static bool Has(List<IReadOnlySet<string>?> calls, string path)
    {
        foreach (var c in calls)
            if (c != null && c.Contains(path)) return true;
        return false;
    }

    [Fact]
    public void Reports_a_changed_file_under_an_existing_root()
    {
        var root = Path.Combine(dir, "projects");
        Directory.CreateDirectory(Path.Combine(root, "p1"));
        var sink = new Sink();
        using var watcher = new LogWatcher(new[] { root }, TimeSpan.FromMilliseconds(100), sink.Add);
        watcher.Start();
        watcher.Start();

        var file = Path.Combine(root, "p1", "a.jsonl");
        File.WriteAllText(file, "{}\n");
        File.WriteAllText(Path.Combine(root, "p1", "ignored.txt"), "x");
        Assert.True(sink.Wait(c => Has(c, file)));
        foreach (var c in sink.Calls)
            if (c != null) Assert.DoesNotContain(c, p => p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_root_that_does_not_exist_yet_is_picked_up_when_it_appears()
    {
        var root = Path.Combine(dir, "later", "deeper", "projects");
        var sink = new Sink();
        using var watcher = new LogWatcher(new[] { root }, TimeSpan.FromMilliseconds(100), sink.Add);
        watcher.Start();

        Directory.CreateDirectory(Path.Combine(root, "p1"));
        // Its appearance asks for a full scan (null)...
        Assert.True(sink.Wait(c => c.Contains(null)));

        // ...and files created afterwards are watched.
        var file = Path.Combine(root, "p1", "a.jsonl");
        Thread.Sleep(500);
        File.WriteAllText(file, "{}\n");
        Assert.True(sink.Wait(c => Has(c, file) || c.FindAll(x => x == null).Count > 1));
    }

    [Fact]
    public void Dispose_stops_the_callbacks()
    {
        var root = Path.Combine(dir, "projects");
        Directory.CreateDirectory(root);
        var sink = new Sink();
        var watcher = new LogWatcher(new[] { root }, TimeSpan.FromMilliseconds(50), sink.Add);
        watcher.Start();
        watcher.Dispose();
        watcher.Dispose();
        File.WriteAllText(Path.Combine(root, "a.jsonl"), "{}\n");
        Thread.Sleep(600);
        Assert.Empty(sink.Calls);
    }
}
