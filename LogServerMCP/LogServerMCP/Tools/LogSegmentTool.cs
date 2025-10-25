using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;

namespace LogMcpServer.Tools;

[McpServerToolType]
public class LogSegmentTool
{
    /// <summary>
    /// Reads a segment of a UTF-8 text file between startLine and endLine (1-based, inclusive).
    /// If 'keywords' are provided, only lines containing any keyword are returned.
    /// Designed for large files: streams once, inspects only the requested range, and stops at endLine.
    /// Returns timing and counters so the LLM/client can reason about optimization automatically.
    /// </summary>
    [McpServerTool,
    Description("Read a file segment by line range (1-based, inclusive). Optionally filter by keywords. Optimized to stream and stop early.")]
    public static object ReadSegment(
        [Description("Full path to the file")] string path,
        [Description("1-based start line (default 1)")] int? startLine = null,
        [Description("1-based end line (inclusive). If null, reads to EOF")] int? endLine = null,
        [Description("Optional keywords to match (any). If empty or null, returns all lines in range.")] string[]? keywords = null,
        [Description("Case-insensitive search (default true)")] bool ignoreCase = true,
        [Description("Maximum matching lines to return (default 1000)")] int maxHits = 1000,
        [Description("Treat keywords as regex patterns (default false)")] bool regex = false
    )
    {
        var sw = Stopwatch.StartNew();
        var stats = new Stats();

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new { error = $"File not found: {path}" };

        int start = Math.Max(1, startLine ?? 1);
        long? end = endLine.HasValue ? Math.Max(start, endLine.Value) : null;

        // Pre-compile regexes or normalize keywords
        Regex[]? rx = null;
        string[]? kws = null;
        if (keywords is { Length: > 0 })
        {
            if (regex)
            {
                var opt = ignoreCase ? RegexOptions.IgnoreCase | RegexOptions.Compiled : RegexOptions.Compiled;
                rx = keywords.Select(k => new Regex(k, opt)).ToArray();
            }
            else
            {
                kws = ignoreCase
                    ? keywords.Select(k => k.ToLowerInvariant()).ToArray()
                    : keywords;
            }
        }

        var results = new List<string>(Math.Min(maxHits, 2000));

        // Stream with read-share (logs are often appended while we read)
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 128 * 1024);

        string? line;
        int current = 0;

        // Fast-skip lines before 'start' without buffering them in memory.
        while (current < start - 1 && (line = sr.ReadLine()) is not null)
        {
            current++;
            stats.BytesRead += line.Length + 1; // approx (+ newline)
        }

        // Now capture [start..end] lines; stop early once we pass 'end' or reach maxHits.
        while ((line = sr.ReadLine()) is not null)
        {
            current++;
            stats.BytesRead += line.Length + 1;
            if (current < start) continue;
            if (end.HasValue && current > end.Value) break;

            bool keep = true;
            if (rx is not null)
            {
                keep = rx.Any(r => r.IsMatch(line));
            }
            else if (kws is not null)
            {
                var source = ignoreCase ? line.ToLowerInvariant() : line;
                keep = kws.Any(k => source.Contains(k));
            }

            stats.LinesScanned++;
            if (keep)
            {
                results.Add(line);
                if (results.Count >= Math.Max(1, maxHits)) break;
            }
        }

        sw.Stop();

        return new
        {
            summary = new
            {
                path,
                startLine = start,
                endLine = end ?? current,
                matches = results.Count,
                stats = new { stats.LinesScanned, stats.BytesRead, elapsedMs = sw.ElapsedMilliseconds },
                note = "Streamed file once, skipped lines before the range, and stopped at end or maxHits."
            },
            content = string.Join("\n", results)
        };
    }

    private class Stats
    {
        public int LinesScanned;
        public long BytesRead;
    }
}
