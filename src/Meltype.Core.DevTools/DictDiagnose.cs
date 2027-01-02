// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using System.Text.Json;

namespace Meltype.DevTools;

/// <summary>
/// 辞書 PR で追加された語・読み・綴りを一括計測し、JSON で出力する (--diagnose-dict)。
/// ベース側と PR 側でそれぞれ 1 回ずつ呼び出し、bots/github/dict-review.ts が Before/After 表と警告を生成する。
/// </summary>
internal static class DictDiagnose
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    internal sealed record ReadingInput(string Text, bool Rare, bool Shortened, bool Misspelled);

    internal sealed record SpellingInput(string Text, bool Rare);

    internal sealed record EntryInput(
        string File,
        string Surface,
        IReadOnlyList<ReadingInput> Readings,
        IReadOnlyList<SpellingInput> Spellings);

    internal sealed record ReadingMeasurement(
        string Reading,
        string EngineFirst,
        IReadOnlyList<string> EngineCandidates,
        string? ZenzaiFirst,
        string? ZenzaiError);

    internal sealed record SpellingMeasurement(
        string Spelling,
        string Typed,
        string Committed,
        string? Converted);

    internal sealed record EntryMeasurement(
        string File,
        string Surface,
        IReadOnlyList<ReadingMeasurement> Readings,
        IReadOnlyList<SpellingMeasurement> Spellings);

    public static void Run(Henkan henkan, string inputPath, string outputPath)
    {
        var entries = JsonSerializer.Deserialize<List<EntryInput>>(File.ReadAllText(inputPath), Json) ?? [];
        var hasZenzai = henkan.HasZenzai;
        string? zenzaiStartupError = null;
        if (hasZenzai)
        {
            zenzaiStartupError = henkan.StartZenzai();
        }

        var engineOnly = henkan.Engine;
        var engineWithZenzai = hasZenzai && zenzaiStartupError is null
            ? new Conversion.Engines.EngineConverter(henkan.Detector.Engine, () => henkan.ZenzaiEngine, budget: Henkan.Budget)
            : null;

        var results = new List<EntryMeasurement>(entries.Count);
        foreach (var entry in entries)
        {
            var readingResults = new List<ReadingMeasurement>(entry.Readings.Count);
            foreach (var r in entry.Readings)
            {
                var clauses = engineOnly?.ConvertAsync(r.Text, null, CancellationToken.None).GetAwaiter().GetResult();
                var engineFirst = clauses is null ? "" : string.Concat(clauses.Select(c => c.Text));
                var candidates = clauses is { Count: 1 }
                    ? clauses[0].Candidates?.Take(9).ToList() ?? []
                    : clauses is not null
                        ? new List<string> { engineFirst }
                        : new List<string>();

                string? zenzaiFirst = null;
                string? zenzaiError = zenzaiStartupError;
                if (engineWithZenzai is not null)
                {
                    var zClauses = engineWithZenzai.ConvertAsync(r.Text, null, CancellationToken.None).GetAwaiter().GetResult();
                    if (henkan.ZenzaiFailure is { } fail)
                        zenzaiError = fail;
                    else
                        zenzaiFirst = zClauses is null ? "" : string.Concat(zClauses.Select(c => c.Text));
                }

                readingResults.Add(new ReadingMeasurement(r.Text, engineFirst, candidates, zenzaiFirst, zenzaiError));
            }

            var spellingResults = new List<SpellingMeasurement>(entry.Spellings.Count);
            foreach (var sp in entry.Spellings)
            {
                var lower = sp.Text.ToLowerInvariant();
                var typed = new string(lower.Where(c => c is >= ' ' and <= '~').ToArray());
                if (typed.Length == 0)
                {
                    spellingResults.Add(new SpellingMeasurement(sp.Text, "", "", null));
                    continue;
                }
                var run = Repro.Run(() => henkan.Keyboard(), typed, "enter", convert: engineOnly is not null);
                spellingResults.Add(new SpellingMeasurement(sp.Text, typed, run.Committed, run.Converted));
            }

            results.Add(new EntryMeasurement(entry.File, entry.Surface, readingResults, spellingResults));
        }

        if (Path.GetDirectoryName(outputPath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(new { entries = results }, Json), new UTF8Encoding(false));
    }
}
