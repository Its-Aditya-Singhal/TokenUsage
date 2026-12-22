using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace TokenUsage;

/// <summary>
/// Reports changed log files without polling. Changes are batched: the first one is reported after a
/// short delay, then at most once per latency. A watcher error or a root appearing asks for a full scan (null).
/// </summary>
public sealed class LogWatcher : IDisposable
{
    const int LeadingMs = 40;

    readonly string[] roots;
    readonly TimeSpan latency;
    readonly Action<IReadOnlySet<string>?> onChange;
    readonly object gate = new();
    readonly List<FileSystemWatcher> watchers = new();
    readonly HashSet<string> pending = new(StringComparer.OrdinalIgnoreCase);
    Timer? timer;
    bool started;
    bool disposed;
    bool armed;
    bool full;
    bool rewatch;
    DateTime lastFire = DateTime.MinValue;

    /// <param name="onChange">Gets the changed .jsonl paths, or null when a full scan is needed. Called on a pool thread.</param>
    public LogWatcher(IReadOnlyList<string> roots, TimeSpan latency, Action<IReadOnlySet<string>?> onChange)
    {
        this.roots = new string[roots.Count];
        for (var i = 0; i < roots.Count; i++) this.roots[i] = roots[i];
        this.latency = latency;
        this.onChange = onChange;
    }

    public void Start()
    {
        lock (gate)
        {
            if (started || disposed) return;
            started = true;
            timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        }
        Rewatch();
    }

    public void Dispose()
    {
        List<FileSystemWatcher> old;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            timer?.Dispose();
            timer = null;
            old = new List<FileSystemWatcher>(watchers);
            watchers.Clear();
            pending.Clear();
        }
        Close(old);
    }

    // MARK: watchers

    static void Close(List<FileSystemWatcher> list)
    {
        foreach (var w in list)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
    }

    /// <summary>Replaces every watcher. Done outside the lock so a busy handler can never block the swap.</summary>
    void Rewatch()
    {
        List<FileSystemWatcher> old;
        lock (gate)
        {
            if (disposed) return;
            old = new List<FileSystemWatcher>(watchers);
            watchers.Clear();
        }
        Close(old);

        var fresh = new List<FileSystemWatcher>();
        foreach (var root in roots)
        {
            try
            {
                var w = Create(root);
                if (w != null) fresh.Add(w);
            }
            catch { }
        }

        var drop = false;
        lock (gate)
        {
            if (disposed) drop = true;
            else watchers.AddRange(fresh);
        }
        if (drop) Close(fresh);
    }

    FileSystemWatcher? Create(string root)
    {
        string abs;
        try { abs = Path.GetFullPath(root); }
        catch { return null; }

        if (Directory.Exists(abs))
        {
            var w = new FileSystemWatcher(abs, "*.jsonl")
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                               | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            w.Created += OnFile;
            w.Changed += OnFile;
            w.Deleted += OnFile;
            w.Renamed += OnRenamed;
            w.Error += OnError;
            w.EnableRaisingEvents = true;
            return w;
        }

        // The folder does not exist yet: wait for it (or the first missing piece of its path) to appear.
        var child = abs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(child);
        while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
        {
            child = parent;
            parent = Path.GetDirectoryName(child);
        }
        if (string.IsNullOrEmpty(parent)) return null;
        var name = Path.GetFileName(child);
        if (string.IsNullOrEmpty(name)) return null;

        var pw = new FileSystemWatcher(parent, name)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.DirectoryName,
        };
        pw.Created += OnAppeared;
        pw.Renamed += OnAppeared;
        pw.Error += OnError;
        pw.EnableRaisingEvents = true;
        return pw;
    }

    // MARK: events

    void OnFile(object sender, FileSystemEventArgs e) => Note(e.FullPath);

    void OnRenamed(object sender, RenamedEventArgs e)
    {
        Note(e.OldFullPath);
        Note(e.FullPath);
    }

    void OnAppeared(object sender, FileSystemEventArgs e)
    {
        lock (gate)
        {
            if (disposed) return;
            full = true;
            rewatch = true;
        }
        Schedule();
    }

    void OnError(object sender, ErrorEventArgs e)
    {
        // Events were lost (buffer overflow) or the folder went away: rescan everything and watch again.
        lock (gate)
        {
            if (disposed) return;
            full = true;
            rewatch = true;
        }
        Schedule();
    }

    void Note(string path)
    {
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return;
        lock (gate)
        {
            if (disposed) return;
            pending.Add(path);
        }
        Schedule();
    }

    // MARK: throttle

    void Schedule()
    {
        lock (gate)
        {
            if (disposed || armed || timer == null) return;
            var since = DateTime.UtcNow - lastFire;
            var wait = since >= latency ? TimeSpan.FromMilliseconds(LeadingMs) : latency - since;
            if (wait < TimeSpan.FromMilliseconds(LeadingMs)) wait = TimeSpan.FromMilliseconds(LeadingMs);
            armed = true;
            try { timer.Change(wait, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { armed = false; }
        }
    }

    void OnTimer(object? state)
    {
        HashSet<string>? batch;
        bool again;
        lock (gate)
        {
            armed = false;
            if (disposed) return;
            again = rewatch;
            batch = full ? null : new HashSet<string>(pending, StringComparer.OrdinalIgnoreCase);
            if (batch != null && batch.Count == 0) return;
            pending.Clear();
            full = false;
            rewatch = false;
            lastFire = DateTime.UtcNow;
        }
        if (again) Rewatch();
        try { onChange(batch); }
        catch { }
    }
}
