using System.Text.RegularExpressions;

namespace RimworldLogServer.Services;

public sealed class LogEntry
{
    public int Line { get; set; }
    public string Level { get; set; } = "info";   // error / warning / info
    public string? Time { get; set; }
    public string? Category { get; set; }
    public string Headline { get; set; } = "";
    public List<string> Detail { get; set; } = new();
}

public sealed class LogFile
{
    public string Path { get; set; } = "";
    public string Format { get; set; } = "unknown"; // rimdoctor / unity
    public int TotalLines { get; set; }
    public List<LogEntry> Entries { get; } = new();
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
}

public static class LogParser
{
    private static readonly Regex RimDoctor = new(
        @"^(?<t>\d{1,2}:\d{2}:\d{2})\s+\[(?<lvl>[IWED])\]\s+(?<cat>\S+)\s+(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex UnityException = new(
        @"^Exception in (?<ctx>.+?):\s*(?<ex>[A-Za-z_][\w.]*(?:Exception|Error))\s*:\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex BareException = new(
        @"^(?<ex>[A-Za-z_][\w.]*(?:Exception|Error))\s*:\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex StackFrame = new(@"^\s+(at |in |\()", RegexOptions.Compiled);

    private static readonly string[] ErrorLeads =
    {
        "Error in ", "XML error", "Config error", "Could not ", "Failed to ", "Exception loading",
        "Exception drawing", "Exception ticking", "Exception rendering", "Cannot ", "Patch Failed",
        "Error while ", "Error: "
    };

    private static readonly string[] WarningLeads =
    {
        "Warning", "does not match", "Stub!", "PatchAll warning", "skipped", "Duplicate", "deprecated"
    };

    public static LogFile Parse(string path, int maxEntries = 200000)
    {
        var log = new LogFile { Path = path, Format = "unity" };
        if (!File.Exists(path)) return log;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        ParseInto(log, reader, maxEntries);
        return log;
    }

    /// <summary>解析一段日志文本（用于增量读取的新片段）。</summary>
    public static LogFile ParseText(string text, string label)
    {
        var log = new LogFile { Path = label, Format = "unity" };
        ParseInto(log, new StringReader(text), 200000);
        return log;
    }

    private static void ParseInto(LogFile log, TextReader reader, int maxEntries)
    {
        string? line;
        int lineNo = 0;
        LogEntry? current = null;

        void Flush()
        {
            if (current == null) return;
            if (log.Entries.Count < maxEntries) log.Entries.Add(current);
            if (current.Level == "error") log.ErrorCount++;
            else if (current.Level == "warning") log.WarningCount++;
            current = null;
        }

        while ((line = reader.ReadLine()) != null)
        {
            lineNo++;
            if (line.Length == 0) { Flush(); continue; }

            var m = RimDoctor.Match(line);
            if (m.Success)
            {
                Flush();
                log.Format = "rimdoctor";
                var lvl = m.Groups["lvl"].Value switch
                {
                    "E" => "error",
                    "W" => "warning",
                    "D" => "info",
                    _ => "info"
                };
                current = new LogEntry
                {
                    Line = lineNo,
                    Level = lvl,
                    Time = m.Groups["t"].Value,
                    Category = m.Groups["cat"].Value,
                    Headline = m.Groups["msg"].Value.Trim()
                };
                continue;
            }

            if ((StackFrame.IsMatch(line) || line.StartsWith("\t") || line.StartsWith("[Ref ")))
            {
                if (current != null && current.Detail.Count < 40) current.Detail.Add(line.TrimEnd());
                continue;
            }

            var ue = UnityException.Match(line);
            if (ue.Success)
            {
                Flush();
                current = new LogEntry
                {
                    Line = lineNo,
                    Level = "error",
                    Category = "Unity",
                    Headline = $"{ue.Groups["ex"].Value}: {ue.Groups["msg"].Value}  [in {ue.Groups["ctx"].Value}]"
                };
                continue;
            }

            var be = BareException.Match(line);
            if (be.Success)
            {
                Flush();
                current = new LogEntry
                {
                    Line = lineNo,
                    Level = "error",
                    Headline = $"{be.Groups["ex"].Value}: {be.Groups["msg"].Value}"
                };
                continue;
            }

            if (StartsWithAny(line, ErrorLeads))
            {
                Flush();
                current = new LogEntry { Line = lineNo, Level = "error", Headline = line.Trim() };
                continue;
            }

            if (StartsWithAny(line, WarningLeads) || line.StartsWith("W "))
            {
                Flush();
                current = new LogEntry { Line = lineNo, Level = "warning", Headline = line.Trim() };
                continue;
            }

            if (current != null && current.Detail.Count < 40 && line.StartsWith(" "))
            {
                current.Detail.Add(line.TrimEnd());
                continue;
            }

            Flush();
            log.Entries.Add(new LogEntry { Line = lineNo, Level = "info", Headline = line.Trim() });
        }

        Flush();
        log.TotalLines = lineNo;
        if (log.Entries.Any(e => e.Category != null && e.Category != "Unity")) log.Format = "rimdoctor";
    }

    private static bool StartsWithAny(string s, string[] leads)
    {
        foreach (var l in leads)
            if (s.StartsWith(l, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
