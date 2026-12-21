using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace TokenUsage;

public readonly record struct UsageRecord(string Key, DateTime Date, string Model, TokenBucket Tokens);

public sealed record ScanResult(List<UsageRecord> Records, int Files, TimeSpan Duration, bool Changed);

/// <summary>
/// Reads token usage from local Claude Code and Codex logs.
/// Logs are append-only, so a file that grew is parsed only from where the last scan stopped.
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
    }

    readonly record struct LogFile(string Path, Kind Kind, DateTime Mtime, long Size, DateTime Created);

    readonly object gate = new();
    readonly Dictionary<string, CachedFile> cache = new(StringComparer.OrdinalIgnoreCase);
    List<UsageRecord> lastRecords = new();
    bool hasScanned;
    static readonly TimeSpan Window = TimeSpan.FromDays(31);

    static readonly byte[][] ClaudeMarkers = { Encoding.UTF8.GetBytes("\"usage\"") };
    static readonly byte[][] CodexMarkers =
    {
        Encoding.UTF8.GetBytes("token_usage_record"),
        Encoding.UTF8.GetBytes("\"turn_context\""),
        Encoding.UTF8.GetBytes("\"session_meta\""),
    };

    public Task<ScanResult> ScanAsync() => Task.Run(Scan);

    ScanResult Scan()
    {
        lock (gate)
        {
            var sw = Stopwatch.StartNew();
            var cutoff = DateTime.UtcNow - Window;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = !hasScanned;

            var files = LogFiles(cutoff);
            foreach (var f in files)
            {
                seen.Add(f.Path);
                if (cache.TryGetValue(f.Path, out var c) && c.Created == f.Created && f.Size >= c.Offset)
                {
                    if (c.Mtime == f.Mtime && c.Size == f.Size) continue;
                    // Same file, grown: parse only the appended bytes.
                    Parse(f, c);
                }
                else
                {
                    c = new CachedFile { Created = f.Created };
                    Parse(f, c);
                    cache[f.Path] = c;
                }
                changed = true;
            }
            if (cache.Count != seen.Count)
            {
                var stale = new List<string>();
                foreach (var k in cache.Keys) if (!seen.Contains(k)) stale.Add(k);
                foreach (var k in stale) cache.Remove(k);
                changed = true;
            }

            if (changed)
            {
                var merged = new Dictionary<string, UsageRecord>(lastRecords.Count + 256);
                foreach (var c in cache.Values)
                {
                    foreach (var r in c.Records)
                    {
                        if (r.Date < cutoff) continue;
                        // The same response is often logged more than once; keep the most complete copy.
                        if (merged.TryGetValue(r.Key, out var old) && old.Tokens.Total >= r.Tokens.Total) continue;
                        merged[r.Key] = r;
                    }
                }
                lastRecords = new List<UsageRecord>(merged.Values);
                hasScanned = true;
            }
            return new ScanResult(lastRecords, files.Count, sw.Elapsed, changed);
        }
    }

    void Parse(LogFile f, CachedFile c)
    {
        try
        {
            if (f.Kind == Kind.Claude)
            {
                c.Offset = ForEachLine(f.Path, c.Offset, ClaudeMarkers, line =>
                {
                    if (!TryParse(line, out var doc)) return false;
                    using (doc)
                    {
                        var r = ClaudeRecord(doc!.RootElement);
                        if (r != null) c.Records.Add(r.Value);
                    }
                    return true;
                });
            }
            else
            {
                var model = c.CodexModel;
                c.Offset = ForEachLine(f.Path, c.Offset, CodexMarkers, line =>
                {
                    if (!TryParse(line, out var doc)) return false;
                    using (doc)
                    {
                        var r = CodexRecord(doc!.RootElement, ref model);
                        if (r != null) c.Records.Add(r.Value);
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

    static List<LogFile> LogFiles(DateTime cutoff)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var claudeRoots = new List<string>
        {
            Path.Combine(home, ".claude", "projects"),
            Path.Combine(home, ".config", "claude", "projects"),
        };
        var configDirs = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configDirs))
            foreach (var d in configDirs.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                claudeRoots.Add(Path.Combine(d.Trim(), "projects"));

        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome)) codexHome = Path.Combine(home, ".codex");
        var codexRoots = new[] { Path.Combine(codexHome, "sessions"), Path.Combine(codexHome, "archived_sessions") };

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
    static UsageRecord? CodexRecord(JsonElement root, ref string? current)
    {
        if (!Obj(root, "payload", out var p)) return null;
        switch (Str(root, "type"))
        {
            case "turn_context":
            case "session_meta":
            {
                var m = Str(p, "model");
                if (!string.IsNullOrEmpty(m)) current = m;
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
    static long ForEachLine(string path, long from, byte[][] markers, Func<ReadOnlyMemory<byte>, bool> body)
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
