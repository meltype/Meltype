// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;
using Meltype.Learning;
using Meltype.Libraries.Lexicon;

namespace Meltype.Tests;

public static class EnglishPredictionTests
{
    [Fact]
    public static void SplitLists_MatchCombinedLookupsAndRankedPredictions()
    {
        var combined = PackedWordSet.FromLines(DictionarySource.ReadEmbedded("english-words.generated.txt") + WordDictionary.JudgingTexts.Spellings);
        var priority = PackedWordSet.FromWords(DictionarySource.LoadEnglish(null));
        var checker = BuiltInWordChecker.Shared;
        string[] inputs = ["", "a", "app", "apple", "zoom", "decis", "git", "github", "kube", "kubernetes", "typescript", "typ", "GIT", "Type", "xyzxyzxyz", "a-b"];
        var extra = PackedWordSet.FromLines(WordDictionary.JudgingTexts.Spellings);
        var prefixes = new HashSet<string>(inputs, StringComparer.Ordinal);
        for (var i = 0; i < extra.Count; i++)
        {
            var word = extra.Word(i);
            for (var length = 1; length <= word.Length; length++) prefixes.Add(word[..length].ToString());
        }
        foreach (var raw in prefixes)
        {
            var lower = raw.ToLowerInvariant();
            Assert.Equal(combined.Contains(lower), checker.IsWord(lower));
            Assert.Equal(combined.Contains(lower), checker.IsWord(lower.AsSpan()));
            Assert.Equal(combined.HasPrefix(lower), checker.HasPrefix(lower));
            var expected = lower.Length < Predictor.MinEnglishLength || !raw.All(char.IsAsciiLetter)
                ? [] : Matches(priority, lower).Concat(Matches(combined, lower)).Distinct(StringComparer.Ordinal)
                    .Take(Predictor.MaxPredictions).Select(word => raw.All(char.IsAsciiLetterUpper) ? word.ToUpperInvariant()
                        : char.IsAsciiLetterUpper(raw[0]) ? char.ToUpperInvariant(word[0]) + word[1..] : word).ToArray();
            Assert.Equal(expected, Predictor.PredictEnglish(raw));
        }

        static IEnumerable<string> Matches(PackedWordSet words, string prefix)
        {
            var matches = new List<string>();
            for (var i = words.LowerBound(prefix); i < words.Count; i++)
            {
                var word = words.Word(i);
                if (!word.StartsWith(prefix, StringComparison.Ordinal)) break;
                if (word.Length > prefix.Length && !word.ContainsAnyExceptInRange('a', 'z')) matches.Add(word.ToString());
            }
            return matches.OrderBy(word => word.Length).ThenBy(word => word, StringComparer.Ordinal);
        }
    }
}
