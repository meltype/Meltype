// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Config;
using Meltype.Detection;
using Meltype.Engine.Detection;

namespace Meltype.Tests;

public static class LanguageDetectorIncrementalTests
{
    private static LanguageDetector CreateDetector()
    {
        var romaji = LanguageEngine.LoadRomaji(null, RomajiTable.Standard);
        var lexicon = LanguageEngine.LoadLexicon(null, romaji);
        return new LanguageEngine(lexicon, romaji).Detector;
    }

    private static string FormatWords(KeyReading reading, string raw) =>
        string.Join("|", reading.Words.Select(w => $"{raw[w.Start..w.End]}:{w.Kind.ToString()[0]}({w.Surface})"));

    private static bool SameWords(KeyReading a, KeyReading b)
    {
        if (a.Cost != b.Cost || a.Words.Count != b.Words.Count) return false;
        for (int i = 0; i < a.Words.Count; i++)
        {
            var x = a.Words[i];
            var y = b.Words[i];
            if (x.Start != y.Start || x.End != y.End || x.Kind != y.Kind || x.Surface != y.Surface
                || x.Cost != y.Cost || x.Reading != y.Reading || x.IsHyphen != y.IsHyphen || x.IsLaughter != y.IsLaughter
                || !x.LoneNs.SequenceEqual(y.LoneNs))
                return false;
        }
        return true;
    }

    private static void AssertIncrementalMatchesFull(LanguageDetector inc, LanguageDetector fresh, string input, DetectionOptions? options = null, bool alsoBackspace = false)
    {
        inc.ReadWords("\t");
        for (int len = 1; len <= input.Length; len++)
        {
            var prefix = input[..len];
            var a = inc.ReadWords(prefix, options);
            fresh.ReadWords("\t");
            var b = fresh.ReadWords(prefix, options);
            if (!SameWords(a, b))
                Assert.Fail($"Mismatch at len={len} '{prefix}':\n  inc ({a.Cost}):  {FormatWords(a, prefix)}\n  full ({b.Cost}): {FormatWords(b, prefix)}");
        }
        if (!alsoBackspace) return;
        for (int len = input.Length - 1; len >= 1; len--)
        {
            var prefix = input[..len];
            var a = inc.ReadWords(prefix, options);
            fresh.ReadWords("\t");
            var b = fresh.ReadWords(prefix, options);
            if (!SameWords(a, b))
                Assert.Fail($"Mismatch on backspace len={len} '{prefix}':\n  inc ({a.Cost}):  {FormatWords(a, prefix)}\n  full ({b.Cost}): {FormatWords(b, prefix)}");
        }
    }

    [Fact]
    public static void IncrementalReadWords_MatchesFull_OnVerbatimTokenAcrossSplit()
    {
        var inc = CreateDetector();
        var fresh = CreateDetector();
        foreach (var input in new[]
        {
            "16bukyuufu,kurumanoki-wotenchouniwatasusiterunner.me",
            "kyouhananika,16bukyuufu,kurumanoki-wotenchouniwatasusiterunner.me",
            "kyouhaiitenkidesunemaa,I see, a man,kanntoukousinnetubinnohutayabeekangense",
            "jirasarerutanchounakyokuonnatsu anmgpt4obogowasha unix Python no reposuneawotsukauyakkyokudekyokuganagarete",
            "ZenzaiSystem.Collections.Generic rate8bit jirasarerumegaitai[]makesitey2kwo,kanojotoura",
            "avaloniawotsukaua-nboknotasukukagakumeta koreurisurukeirinhounqrsehonobonoxfceyonndakore.NETdeinclude,-v,hideminneseibikikorehaASP.NET",
            "verylongallletterfilenamewithoutanyspaceorpunctuationatallinthemiddle.txt",
        })
        {
            AssertIncrementalMatchesFull(inc, fresh, input, alsoBackspace: true);
        }
        AssertIncrementalMatchesFull(
            inc,
            fresh,
            "kurumanoki-wotenchouniwatasusiterunnera,kyouhamuzukashiikadainitorikundeiruga,sorehaASP.NET",
            new DetectionOptions { TextBefore = "昨日はGitHub " },
            alsoBackspace: true);
    }

    /// <summary>つなげて長い文にする入力。変換の例 (TSV) から選んで固定する (例を全部読むと、関係のない例を足しただけで文が変わる)。</summary>
    private static readonly ImmutableArray<string> Phrases =
    [
        "kyouhaiitenkidesune", "wordaruunix", "(2026-11-27t12:23:35z)", "kagaku", "Foo.Macro", "AsahiLinux", "texinfo", "5ko", "B.o.B", "teedeemo",
        "cosinenokyoku", "onkouwohakaru", "kosupa", "dissatisfaction", "sabanusi", "16bukyuufu", "kurumanoki-wotenchouniwatasu", "runner.me",
        "kanntoukousinnetubinnohutayabeekangense", "I see", "reposunewotukau", "rate8bit", "System.Collections.Generic", "avaloniawotsukau",
        "koredakore.NETde", "github", "tyoukaigi", "jikannganai", "unix", "Python", "hoge_fuga", "note-PC", "3.14nohanasi", "naniwositeruno",
    ];

    /// <summary>
    /// 打ち足しながらの判定は、全体を判定し直した結果と同じか、それよりコストが低い。
    /// 探索は経路を絞る近似 (WeightedSearch の BeamWidth・PruneMargin) なので、前半を決めてから探す打ち足しのほうが、良い経路を見つけることがある。
    /// </summary>
    [Fact]
    public static void IncrementalReadWords_IsNotWorseThanFull_OnConcatenatedPhrases()
    {
        var rng = new Random(42);
        var mismatches = new List<string>();
        int totalPrefixes = 0;
        var inc = CreateDetector();
        var fresh = CreateDetector();
        for (int s = 0; s < 12; s++)
        {
            var sb = new System.Text.StringBuilder();
            while (sb.Length < 140)
            {
                if (sb.Length > 0 && rng.Next(4) == 0) sb.Append(rng.Next(2) == 0 ? "," : " ");
                sb.Append(Phrases[rng.Next(Phrases.Length)]);
            }
            var sentence = sb.ToString();
            // Reset incremental cache by alternating with a non-matching sentinel
            inc.ReadWords("\t");
            for (int len = 1; len <= sentence.Length; len++)
            {
                totalPrefixes++;
                var prefix = sentence[..len];
                var a = inc.ReadWords(prefix);
                fresh.ReadWords("\t");
                var b = fresh.ReadWords(prefix);
                if (!SameWords(a, b) && a.Cost >= b.Cost)
                {
                    if (mismatches.Count < 25)
                        mismatches.Add($"[s={s},len={len}] {prefix}\n  inc ({a.Cost}):  {FormatWords(a, prefix)}\n  full ({b.Cost}): {FormatWords(b, prefix)}");
                    break;
                }
            }
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatched sentences out of 12 ({totalPrefixes} prefixes):\n" + string.Join("\n\n", mismatches));
    }
}
