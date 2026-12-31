// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;
using System.Text;
using System.Text.Json;
using Meltype.Engine.Lexicon;

namespace Meltype.DevTools;

/// <summary>
/// WordDictionary.EngineFixNames (dictionaries/special/cheap-zenzai-clone.txt・zenzai-guesses-wrong.txt)
/// の各エントリが、補正なしでも正しく変換されるようになったか（卒業候補か）を検査する。
/// </summary>
internal static class EngineFixGraduation
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed record ExampleCase(string Source, string Input, string Expected, bool SingleWord);

    internal sealed record ExampleOutcome(string Source, string Input, string Expected, string Actual, bool Ok, bool SingleWord);

    internal sealed record CandidateEntry(
        string File,
        string Surface,
        string Readings,
        bool Graduated,
        bool SingleWordOnly,
        IReadOnlyList<ExampleOutcome> Examples);

    internal sealed record Report(
        IReadOnlyList<string> Notes,
        int CheckedCount,
        IReadOnlyList<CandidateEntry> Candidates);

    public static void Run(Henkan henkan, string[] args)
    {
        if (args.Length > 0 && args[0] == "--merge")
        {
            RunMerge(args[1..]);
            return;
        }

        string? targetFile = null;
        string dictionariesDir = "dictionaries";
        string casesDir = Path.Combine("src", "Meltype.Core.Tests", "Typing", "ConversionCases");
        string? jsonOut = null;
        string? mdOut = null;
        var writeSummary = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--file": targetFile = args[++i]; break;
                case "--dictionaries": dictionariesDir = args[++i]; break;
                case "--cases": casesDir = args[++i]; break;
                case "--json": jsonOut = args[++i]; break;
                case "--md": mdOut = args[++i]; break;
                case "--no-summary": writeSummary = false; break;
                default: throw new ArgumentException($"未知のオプションです: {args[i]}");
            }
        }

        var tsvRows = LoadConversionCases(casesDir);
        var files = targetFile is not null
            ? new[] { Path.GetFileName(targetFile) }
            : Libraries.Lexicon.WordDictionary.EngineFixNames.ToArray();

        var notes = new List<string>();
        var candidates = new List<CandidateEntry>();
        var checkedCount = 0;

        foreach (var fileName in files)
        {
            var fullPath = Path.Combine(dictionariesDir, "special", fileName);
            if (!File.Exists(fullPath))
            {
                notes.Add($"辞書ファイルが見つかりませんでした: {fullPath}");
                continue;
            }

            var isZenzai = string.Equals(fileName, "zenzai-guesses-wrong.txt", StringComparison.Ordinal);
            if (isZenzai)
            {
                if (!henkan.HasZenzai)
                {
                    notes.Add($"{fileName}: Zenzai が設定されていないためスキップしました。");
                    continue;
                }
                if (henkan.StartZenzai() is { } err)
                {
                    notes.Add($"{fileName}: Zenzai を起動できなかったためスキップしました ({err})。");
                    continue;
                }
            }

            var entries = ParseEntries(fullPath);
            foreach (var entry in entries)
            {
                checkedCount++;
                var examples = ResolveExamples(entry, tsvRows);
                var outcomes = new List<ExampleOutcome>(examples.Count);
                foreach (var ex in examples)
                {
                    var (actual, ok) = EvaluateExample(henkan, ex, useZenzai: isZenzai);
                    outcomes.Add(new ExampleOutcome(ex.Source, ex.Input, ex.Expected, actual, ok, ex.SingleWord));
                }

                if (outcomes.Count > 0 && outcomes.All(o => o.Ok))
                {
                    candidates.Add(new CandidateEntry(
                        File: $"dictionaries/special/{fileName}",
                        Surface: entry.Surface,
                        Readings: string.Join(", ", entry.Readings.Select(r => r.Reading)),
                        Graduated: true,
                        SingleWordOnly: outcomes.All(o => o.SingleWord),
                        Examples: outcomes));
                }
            }
        }

        var report = new Report(notes, checkedCount, candidates);
        WriteOutputs(report, jsonOut, mdOut, writeSummary);
    }

    private static void RunMerge(string[] args)
    {
        var inputs = new List<string>();
        string? jsonOut = null;
        string? mdOut = null;
        var writeSummary = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": jsonOut = args[++i]; break;
                case "--md": mdOut = args[++i]; break;
                case "--no-summary": writeSummary = false; break;
                default: inputs.Add(args[i]); break;
            }
        }

        var notes = new List<string>();
        var candidates = new List<CandidateEntry>();
        var checkedCount = 0;

        foreach (var path in inputs)
        {
            if (!File.Exists(path)) continue;
            var doc = JsonSerializer.Deserialize<Report>(File.ReadAllText(path), Json);
            if (doc is null) continue;
            notes.AddRange(doc.Notes);
            checkedCount += doc.CheckedCount;
            candidates.AddRange(doc.Candidates);
        }

        WriteOutputs(new Report(notes, checkedCount, candidates), jsonOut, mdOut, writeSummary);
    }

    private static List<WordEntry> ParseEntries(string path)
    {
        var list = new List<WordEntry>();
        foreach (var line in File.ReadLines(path))
        {
            var entry = WordDictionaryFile.ParseLine(line);
            if (entry is not null) list.Add(entry);
        }
        return list;
    }

    private static List<(string Source, string Typed, string Expected)> LoadConversionCases(string casesDir)
    {
        var rows = new List<(string, string, string)>();
        if (!Directory.Exists(casesDir)) return rows;
        foreach (var file in Directory.EnumerateFiles(casesDir, "*.tsv", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (file.EndsWith(".skip.tsv", StringComparison.Ordinal)) continue;
            var rel = Path.GetRelativePath(casesDir, file).Replace('\\', '/');
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                var typed = line[..tab].Trim();
                var expected = line[(tab + 1)..].Trim();
                if (typed.Length > 0 && expected.Length > 0)
                    rows.Add((rel, typed, expected));
            }
        }
        return rows;
    }

    private static List<ExampleCase> ResolveExamples(WordEntry entry, IReadOnlyList<(string Source, string Typed, string Expected)> tsvRows)
    {
        var matched = tsvRows
            .Where(r => r.Expected.Contains(entry.Surface, StringComparison.Ordinal))
            .Select(r => new ExampleCase(r.Source, r.Typed, r.Expected, SingleWord: false))
            .ToList();
        if (matched.Count > 0) return matched;

        return entry.Readings
            .Where(r => !r.Flags.HasFlag(WordFlags.Rare) && !r.Flags.HasFlag(WordFlags.Shortened) && !r.Flags.HasFlag(WordFlags.Misspelled))
            .Select(r => new ExampleCase("単語単体での確認", r.Reading, entry.Surface, SingleWord: true))
            .ToList();
    }

    private static (string Actual, bool Ok) EvaluateExample(Henkan henkan, ExampleCase ex, bool useZenzai)
    {
        if (ex.SingleWord || IsKanaOnly(ex.Input))
        {
            var reading = ToHiragana(ex.Input);
            var converter = useZenzai
                ? new Conversion.Engines.EngineConverter(henkan.Detector.Engine, () => henkan.ZenzaiEngine, budget: Henkan.Budget)
                : henkan.Engine;
            var clauses = converter?.ConvertAsync(reading, null, CancellationToken.None).GetAwaiter().GetResult();
            var actual = clauses is null ? "" : string.Concat(clauses.Select(c => c.Text));
            return (actual, string.Equals(actual, ex.Expected, StringComparison.Ordinal));
        }

        var k = henkan.Keyboard(zenzai: useZenzai);
        k.Type(ex.Input + "\n");
        var entered = k.Host.Document;

        var s = henkan.Keyboard(zenzai: useZenzai);
        s.Type(ex.Input + " ");
        var view = s.Host.View;
        var converted = view is { Converting: true }
            ? s.Host.Document + string.Concat(view.Clauses ?? [view.Text])
            : s.Host.Document.TrimEnd();

        var actualText = entered == converted ? entered : $"Enter: {entered} / Space: {converted}";
        var ok = string.Equals(entered, ex.Expected, StringComparison.Ordinal) ||
            string.Equals(converted, ex.Expected, StringComparison.Ordinal);
        return (actualText, ok);
    }

    private static bool IsKanaOnly(string text) =>
        text.Length > 0 && text.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー' or >= 'ァ' and <= 'ヺ');

    private static string ToHiragana(string text) =>
        new(text.Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c).ToArray());

    private static string FormatMarkdown(Report report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## EngineFixNames 卒業候補チェック");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"検査対象: {report.CheckedCount} 語 / 卒業候補: {report.Candidates.Count} 語");
        sb.AppendLine();
        foreach (var note in report.Notes)
            sb.AppendLine(CultureInfo.InvariantCulture, $"> {note}");
        if (report.Notes.Count > 0) sb.AppendLine();

        if (report.Candidates.Count == 0)
        {
            sb.AppendLine("卒業候補の語はありませんでした。");
            return sb.ToString();
        }

        sb.AppendLine("| ファイル | 表記 | 読み | 検証に使った例文 | 補正なしでの変換結果 |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var c in report.Candidates)
        {
            var exampleDesc = c.SingleWordOnly
                ? "単語単体での確認"
                : string.Join("<br>", c.Examples.Select(e => $"`{EscapeCell(e.Source)}` (`{EscapeCell(e.Input)}`)"));
            var actualDesc = string.Join("<br>", c.Examples.Select(e => EscapeCell(e.Actual)));
            sb.AppendLine(CultureInfo.InvariantCulture, $"| `{EscapeCell(c.File)}` | {EscapeCell(c.Surface)} | {EscapeCell(c.Readings)} | {exampleDesc} | {actualDesc} |");
        }
        return sb.ToString();
    }

    private static string EscapeCell(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    private static void WriteOutputs(Report report, string? jsonOut, string? mdOut, bool writeSummary)
    {
        var json = JsonSerializer.Serialize(report, Json);
        var md = FormatMarkdown(report);

        if (jsonOut is not null)
        {
            if (Path.GetDirectoryName(jsonOut) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(jsonOut, json, new UTF8Encoding(false));
        }
        if (mdOut is not null)
        {
            if (Path.GetDirectoryName(mdOut) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.WriteAllText(mdOut, md, new UTF8Encoding(false));
        }
        if (writeSummary && Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summaryPath)
        {
            File.AppendAllText(summaryPath, md + "\n", new UTF8Encoding(false));
        }
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine(md);
    }
}
