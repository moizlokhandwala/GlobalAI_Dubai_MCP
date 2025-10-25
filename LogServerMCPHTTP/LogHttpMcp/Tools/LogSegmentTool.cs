using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;

namespace LogHttpMcp.Tools;

[McpServerToolType]
public class LogSegmentTool
{
    // Single tool: read_segment
    [McpServerTool(Name = "read_segment"),
    Description("Read a file segment by line range (1-based, inclusive). Optionally filter by keywords. Optimized to stream and stop early.")]
    public static object ReadSegment(
        [Description("Full path to the file")] string path,
        [Description("1-based start line (default 1)")] int? startLine = null,
        [Description("1-based end line (inclusive). If null, reads to EOF")] int? endLine = null,
        [Description("Optional keywords to match (any)")] string[]? keywords = null,
        [Description("Case-insensitive search (default true)")] bool ignoreCase = true,
        [Description("Maximum matching lines to return (default 1000)")] int maxHits = 1000,
        [Description("Treat keywords as regex (default false)")] bool regex = false
    )
    {
        var sw = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new { error = $"File not found: {path}" };

        int start = Math.Max(1, startLine ?? 1);
        long? end = endLine.HasValue ? Math.Max(start, endLine.Value) : null;

        // Prepare keyword matching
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
        int linesScanned = 0;
        long bytesRead = 0;

        // Read active logs safely
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 128 * 1024);

        string? line;
        int current = 0;

        // Fast-skip lines before 'start'
        while (current < start - 1 && (line = sr.ReadLine()) is not null)
        {
            current++;
            bytesRead += line.Length + 1; // approx incl. newline
        }

        // Capture [start..end]; stop when maxHits or end reached
        while ((line = sr.ReadLine()) is not null)
        {
            current++;
            bytesRead += line.Length + 1;
            if (current < start) continue;
            if (end.HasValue && current > end.Value) break;

            bool keep = true;
            if (rx is not null) keep = rx.Any(r => r.IsMatch(line));
            else if (kws is not null)
            {
                var src = ignoreCase ? line.ToLowerInvariant() : line;
                keep = kws.Any(k => src.Contains(k));
            }

            linesScanned++;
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
                stats = new { linesScanned, bytesRead, elapsedMs = sw.ElapsedMilliseconds },
                note = "Streamed once; skipped to start, early-stopped at end/maxHits."
            },
            content = string.Join("\n", results)
        };
    }
}
