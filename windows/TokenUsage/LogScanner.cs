using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace TokenUsage;

/// <param name="Project">Project path from the log's working directory; "" when unknown.</param>
public readonly record struct UsageRecord(string Key, DateTime Date, string Model, TokenBucket Tokens, string Project = "");

public sealed record ScanResult(List<UsageRecord> Records, int Files, TimeSpan Duration, bool Changed);

/// <summary>
/// Reads token usage from local Claude Code and Codex logs.
/// Logs are append-only, so a file that grew is parsed only from where the last scan stopped,
/// and only its new records are folded into the merged list.
/// </summary>
public sealed class LogScanner
{
    enum Kind { Claude, Codex }

    sealed class CachedFile
    {
        public DateTime Created;
        public DateTime Mtime;
        public long Size;
        /// <summary>Bytes consumed so far: everything up to and including the last complete line.</summary>
        public long Offset;
        public List<UsageRecord> Records = new();
        /// <summary>Codex: the model named by the latest turn_context, carried into appended lines.</summary>
        public string? CodexModel;
        /// <summary>The first working directory seen in the file, cleaned.</summary>
        public string? Project;
        /// <summary>Earlier records were given a project after the fact, so the merged list is stale.</summary>
        public bool Patched;
    }

    readonly record struct LogFile(string Path, Kind Kind, DateTime Mtime, long Size, DateTime Created);

    readonly object gate = new();
    readonly Dictionary<string, CachedFile> cache = new(StringComparer.OrdinalIgnoreCase);
    // The merged, de-duplicated records and where each key sits in the list.
    readonly List<UsageRecord> merged = new();
    readonly Dictionary<string, int> index = new();
    readonly Dictionary<string, string> projectNames = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> modelNames = new();
    List<UsageRecord> snapshot = new();
    bool hasScanned;
    DateTime lastPrune = DateTime.UtcNow;
    readonly TimeSpan window;
    readonly string[] claudeRoots;
    readonly string[] codexRoots;

    static readonly byte[][] ClaudeMarkers = { Encoding.UTF8.GetBytes("\"usage\"") };
    static readonly byte[] CwdMarker = Encoding.UTF8.GetBytes("\"cwd\"");
    static readonly byte[][] CodexMarkers =
    {
        Encoding.UTF8.GetBytes("token_usage_record"),
        Encoding.UTF8.GetBytes("\"turn_context\""),
        Encoding.UTF8.GetBytes("\"session_meta\""),
    };

    /// <summary>Tests pass their own folders; the app passes nothing and reads the default ones.</summary>
    public LogScanner(IEnumerable<string>? claudeRoots = null, IEnumerable<string>? codexRoots = null, TimeSpan? window = null)
    {
        this.claudeRoots = (claudeRoots ?? DefaultClaudeRoots()).ToArray();
        this.codexRoots = (codexRoots ?? DefaultCodexRoots()).ToArray();
        this.window = window ?? TimeSpan.FromDays(31);
    }

    /// <summary>The folders this scanner reads, whether or not they exist yet.</summary>
    public IReadOnlyList<string> ScanRoots => claudeRoots.Concat(codexRoots).ToList();

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static List<string> DefaultClaudeRoots()
    {
        var home = Home;
        var roots = new List<string>
        {
            Path.Combine(home, ".claude", "projects"),
            Path.Combine(home, ".config", "claude", "projects"),
        };
        var configDirs = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configDirs))
            foreach (var d in configDirs.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                roots.Add(Path.Combine(d.Trim(), "projects"));
        return roots;
    }

    static List<string> DefaultCodexRoots()
    {
        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome)) codexHome = Path.Combine(Home, ".codex");
        return new List<string> { Path.Combine(codexHome, "sessions"), Path.Combine(codexHome, "archived_sessions") };
    }

    /// <summary>Folders that hold logs, whether or not they exist yet.</summary>
    public static IReadOnlyList<string> Roots => DefaultClaudeRoots().Concat(DefaultCodexRoots()).ToList();

    /// <summary>The project folder for a working directory: a worktree under .claude/worktrees belongs to its parent project.</summary>
    public static string CleanProject(string cwd)
    {
        var s = cwd.Trim();
        var flat = s.Replace('\\', '/');
        var cut = flat.IndexOf("/.claude/worktrees", StringComparison.OrdinalIgnoreCase);
        if (cut >= 0) s = s.Substring(0, cut);
        return s.TrimEnd('/', '\\');
    }

    /// <param name="paths">Limits the scan to those files (folders are expanded); null looks at everything.</param>
    public Task<ScanResult> ScanAsync(IReadOnlySet<string>? paths = null) => Task.Run(() => Scan(paths));

    ScanResult Scan(IReadOnlySet<string>? paths)
    {
        lock (gate)
        {
            var sw = Stopwatch.StartNew();
            var now = DateTime.UtcNow;
            var cutoff = now - window;
            var changed = !hasScanned;
            var rebuild = !hasScanned;

            if (paths == null || !hasScanned)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in LogFiles(cutoff))
                {
                    seen.Add(f.Path);
                    Refresh(f, cutoff, ref changed, ref rebuild);
                }
                if (cache.Count != seen.Count)
                {
                    var stale = new List<string>();
                    foreach (var k in cache.Keys) if (!seen.Contains(k)) stale.Add(k);
                    foreach (var k in stale) cache.Remove(k);
                    rebuild = true;
                }
            }
            else
            {
                foreach (var p in paths) ScanPath(p, cutoff, ref changed, ref rebuild);
            }

            // Records fall out of the window with time even when no file changes.
            if (hasScanned && now - lastPrune > TimeSpan.FromHours(1)) rebuild = true;

            if (rebuild)
            {
                Rebuild(cutoff);
                lastPrune = now;
                changed = true;
            }
            if (changed) snapshot = new List<UsageRecord>(merged);
            hasScanned = true;
            return new ScanResult(snapshot, cache.Count, sw.Elapsed, changed);
        }
    }

    /// <summary>Looks at one file: new, grown, replaced or unchanged.</summary>
    void Refresh(LogFile f, DateTime cutoff, ref bool changed, ref bool rebuild)
    {
        if (cache.TryGetValue(f.Path, out var c))
        {
            if (c.Created == f.Created && f.Size >= c.Offset)
            {
                if (c.Mtime == f.Mtime && c.Size == f.Size) return;
                // Same file, grown: parse only the appended bytes and fold in just those records.
                var before = c.Records.Count;
                Parse(f, c);
                changed = true;
                if (c.Patched) { c.Patched = false; rebuild = true; }
                else for (var i = before; i < c.Records.Count; i++) Add(c.Records[i], cutoff);
            }
            else
            {
                // Replaced: what we kept no longer describes the file.
                c = new CachedFile { Created = f.Created };
                Parse(f, c);
                c.Patched = false;
                cache[f.Path] = c;
                changed = true;
                rebuild = true;
            }
        }
        else
        {
            c = new CachedFile { Created = f.Created };
            Parse(f, c);
            c.Patched = false;
            cache[f.Path] = c;
            changed = true;
            for (var i = 0; i < c.Records.Count; i++) Add(c.Records[i], cutoff);
        }
    }

    void ScanPath(string path, DateTime cutoff, ref bool changed, ref bool rebuild)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return; }

        if (Directory.Exists(full))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            try
            {
                foreach (var fi in new DirectoryInfo(full).EnumerateFiles("*.jsonl", options))
                    ScanFile(fi, cutoff, ref changed, ref rebuild);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return;
        }

        if (full.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            ScanFile(new FileInfo(full), cutoff, ref changed, ref rebuild);
            return;
        }

        // A folder that is gone: forget every file that lived in it.
        var prefix = Normalize(full) + "/";
        var gone = new List<string>();
        foreach (var k in cache.Keys)
            if (Normalize(k).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) gone.Add(k);
        foreach (var k in gone) cache.Remove(k);
        if (gone.Count > 0) { changed = true; rebuild = true; }
    }

    void ScanFile(FileInfo fi, DateTime cutoff, ref bool changed, ref bool rebuild)
    {
        var kind = KindOf(fi.FullName);
        if (kind == null) return;
        LogFile? file = null;
        try
        {
            // The file can disappear between these reads.
            if (fi.Exists && fi.LastWriteTimeUtc >= cutoff)
                file = new LogFile(fi.FullName, kind.Value, fi.LastWriteTimeUtc, fi.Length, fi.CreationTimeUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (file == null)
        {
            if (cache.Remove(fi.FullName)) { changed = true; rebuild = true; }
            return;
        }
        Refresh(file.Value, cutoff, ref changed, ref rebuild);
    }

    static string Normalize(string p) => p.Replace('\\', '/').TrimEnd('/');

    static bool IsUnder(string path, string root)
    {
        var r = Normalize(root);
        return r.Length > 0 && Normalize(path).StartsWith(r + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Which kind of log a path is, or null when it is outside every known root.</summary>
    Kind? KindOf(string path)
    {
        foreach (var r in claudeRoots) if (IsUnder(path, FullOrSelf(r))) return Kind.Claude;
        foreach (var r in codexRoots) if (IsUnder(path, FullOrSelf(r))) return Kind.Codex;
        return null;
    }

    static string FullOrSelf(string p)
    {
        try { return Path.GetFullPath(p); }
        catch { return p; }
    }

    // MARK: merging

    void Rebuild(DateTime cutoff)
    {
        merged.Clear();
        index.Clear();
        foreach (var c in cache.Values)
            for (var i = 0; i < c.Records.Count; i++) Add(c.Records[i], cutoff);
    }

    /// <summary>The same response is often logged more than once; keep the most complete copy.</summary>
    void Add(UsageRecord r, DateTime cutoff)
    {
        if (r.Date < cutoff) return;
        if (index.TryGetValue(r.Key, out var at))
        {
            if (merged[at].Tokens.Total >= r.Tokens.Total) return;
            merged[at] = r;
            return;
        }
        index[r.Key] = merged.Count;
        merged.Add(r);
    }

    string InternProject(string s)
    {
        if (projectNames.TryGetValue(s, out var v)) return v;
        projectNames[s] = s;
        return s;
    }

    string InternModel(string s)
    {
        if (modelNames.TryGetValue(s, out var v)) return v;
        modelNames[s] = s;
        return s;
    }

    /// <summary>Remembers the file's project and gives it to records read before it was known.</summary>
    void SetProject(CachedFile c, string cwd)
    {
        var clean = CleanProject(cwd);
        if (clean.Length == 0) return;
        c.Project = InternProject(clean);
        var patched = false;
        for (var i = 0; i < c.Records.Count; i++)
        {
            var r = c.Records[i];
            if (r.Project.Length != 0) continue;
            c.Records[i] = r with { Project = c.Project };
            patched = true;
        }
        if (patched) c.Patched = true;
    }

    UsageRecord Stamp(UsageRecord r, CachedFile c) =>
        r with { Model = InternModel(r.Model), Project = c.Project ?? "" };

    void Parse(LogFile f, CachedFile c)
    {
        try
        {
            if (f.Kind == Kind.Claude)
            {
                c.Offset = ForEachLine(f.Path, c.Offset, ClaudeMarkers, CwdMarker, () => c.Project == null, line =>
                {
                    if (!TryParse(line, out var doc)) return false;
                    using (doc)
                    {
                        var root = doc!.RootElement;
                        if (c.Project == null)
                        {
                            var cwd = Str(root, "cwd");
                            if (!string.IsNullOrEmpty(cwd)) SetProject(c, cwd);
                        }
                        var r = ClaudeRecord(root);
                        if (r != null) c.Records.Add(Stamp(r.Value, c));
                    }
                    return true;
                });
            }
            else
            {
                var model = c.CodexModel;
                string? cwd = null;
                c.Offset = ForEachLine(f.Path, c.Offset, CodexMarkers, null, null, line =>
                {
                    if (!TryParse(line, out var doc)) return false;
                    using (doc)
                    {
                        var r = CodexRecord(doc!.RootElement, ref model, ref cwd);
                        if (cwd != null && c.Project == null) SetProject(c, cwd);
                        if (r != null) c.Records.Add(Stamp(r.Value, c));
                    }
                    return true;
                });
                c.CodexModel = model;
            }
            c.Mtime = f.Mtime;
            c.Size = f.Size;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool TryParse(ReadOnlyMemory<byte> line, out JsonDocument? doc)
    {
        try
        {
            doc = JsonDocument.Parse(line);
            return true;
        }
        catch (JsonException)
        {
            doc = null;
            return false;
        }
    }

    // MARK: files

    List<LogFile> LogFiles(DateTime cutoff)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var outList = new List<LogFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Collect(IEnumerable<string> roots, Kind kind)
        {
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<FileInfo> files;
                try { files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", options); }
                catch { continue; }
                try
                {
                    foreach (var fi in files)
                    {
                        var mtime = fi.LastWriteTimeUtc;
                        if (mtime < cutoff) continue;
                        if (!seen.Add(fi.FullName)) continue;
                        outList.Add(new LogFile(fi.FullName, kind, mtime, fi.Length, fi.CreationTimeUtc));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        Collect(claudeRoots, Kind.Claude);
        Collect(codexRoots, Kind.Codex);
        return outList;
    }

    // MARK: parsing

    static DateTime? ParseDate(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String) return null;
        if (DateTime.TryParse(e.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)) return d;
        return null;
    }

    static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String
            ? e.GetString() : null;

    static double Num(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number
            ? e.GetDouble() : 0;

    static bool Obj(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object)
            return true;
        value = default;
        return false;
    }

    /// <summary>Claude Code: one line per assistant content block; message.usage holds the request's tokens.</summary>
    static UsageRecord? ClaudeRecord(JsonElement root)
    {
        if (Str(root, "type") != "assistant") return null;
        if (!Obj(root, "message", out var msg)) return null;
        var rawModel = Str(msg, "model");
        if (string.IsNullOrEmpty(rawModel) || rawModel.StartsWith("<")) return null;
        if (!Obj(msg, "usage", out var u)) return null;
        var when = ParseDate(root, "timestamp");
        if (when == null) return null;

        var t = new TokenBucket
        {
            Input = Num(u, "input_tokens"),
            CacheRead = Num(u, "cache_read_input_tokens"),
            Output = Num(u, "output_tokens"),
        };
        var creation = Num(u, "cache_creation_input_tokens");
        if (Obj(u, "cache_creation", out var cc))
        {
            t.CacheWrite5m = Num(cc, "ephemeral_5m_input_tokens");
            t.CacheWrite1h = Num(cc, "ephemeral_1h_input_tokens");
            var rest = creation - t.CacheWrite5m - t.CacheWrite1h;
            if (rest > 0) t.CacheWrite5m += rest;
        }
        else
        {
            t.CacheWrite5m = creation;
        }
        if (t.Total <= 0) return null;
        var id = Str(msg, "id") ?? Guid.NewGuid().ToString();
        return new UsageRecord($"c:{id}:{Str(root, "requestId") ?? ""}", when.Value, Catalog.Normalize(rawModel), t);
    }

    /// <summary>Codex: token_usage_record lines carry per-response usage. input_tokens includes cached tokens.</summary>
    static UsageRecord? CodexRecord(JsonElement root, ref string? current, ref string? cwd)
    {
        if (!Obj(root, "payload", out var p)) return null;
        switch (Str(root, "type"))
        {
            case "turn_context":
            case "session_meta":
            {
                var m = Str(p, "model");
                if (!string.IsNullOrEmpty(m)) current = m;
                var cw = Str(p, "cwd");
                if (!string.IsNullOrEmpty(cw)) cwd ??= cw;
                return null;
            }
            case "token_usage_record":
            {
                if (!Obj(p, "usage", out var u)) return null;
                var when = ParseDate(root, "timestamp");
                if (when == null) return null;
                var model = Str(p, "model") ?? current ?? "codex-unknown";
                var input = Num(u, "input_tokens");
                var cached = Num(u, "cached_input_tokens");
                var written = Num(u, "cache_write_input_tokens");
                var t = new TokenBucket
                {
                    CacheRead = cached,
                    CacheWrite5m = written,
                    Input = Math.Max(0, input - cached - written),
                    Output = Num(u, "output_tokens"),
                };
                if (t.Total <= 0) return null;
                var id = Str(p, "response_id") ?? Guid.NewGuid().ToString();
                return new UsageRecord($"x:{id}", when.Value, Catalog.Normalize(model), t);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Calls body for each line after `from` that contains any of the markers; body returns whether the line was valid JSON.
    /// Returns the offset just past the last complete line, where the next incremental parse should start.
    /// </summary>
    static long ForEachLine(string path, long from, byte[][] markers, byte[]? probe, Func<bool>? probing,
        Func<ReadOnlyMemory<byte>, bool> body)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        if (from > fs.Length) from = 0;
        fs.Seek(from, SeekOrigin.Begin);

        var pool = ArrayPool<byte>.Shared;
        var buf = pool.Rent(1 << 20);
        int len = 0;
        long consumed = from;

        // Returns null when the line has no marker, else whether it parsed.
        bool? Visit(int start, int count)
        {
            var span = new ReadOnlySpan<byte>(buf, start, count);
            foreach (var m in markers)
                if (span.IndexOf(new ReadOnlySpan<byte>(m)) >= 0) return body(new ReadOnlyMemory<byte>(buf, start, count));
            // Lines without usage still carry the working directory until the file's project is known.
            if (probe != null && probing != null && probing() && span.IndexOf(new ReadOnlySpan<byte>(probe)) >= 0)
                return body(new ReadOnlyMemory<byte>(buf, start, count));
            return null;
        }

        try
        {
            while (true)
            {
                if (len == buf.Length)
                {
                    // A single line longer than the buffer: grow it.
                    var bigger = pool.Rent(buf.Length * 2);
                    Buffer.BlockCopy(buf, 0, bigger, 0, len);
                    pool.Return(buf);
                    buf = bigger;
                }
                var n = fs.Read(buf, len, buf.Length - len);
                if (n <= 0) break;
                len += n;

                int start = 0;
                while (start < len)
                {
                    var nl = Array.IndexOf(buf, (byte)'\n', start, len - start);
                    if (nl < 0) break;
                    if (nl > start) Visit(start, nl - start);
                    start = nl + 1;
                }
                if (start > 0)
                {
                    consumed += start;
                    Buffer.BlockCopy(buf, start, buf, 0, len - start);
                    len -= start;
                }
            }
            // No trailing newline: the line may still be being written. Take it only if it is complete JSON.
            if (len > 0 && Visit(0, len) == true) consumed += len;
        }
        finally
        {
            pool.Return(buf);
        }
        return consumed;
    }
}
