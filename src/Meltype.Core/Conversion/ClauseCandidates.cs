// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text;
using Meltype.Config;
using Meltype.Dictionary;
using Meltype.Engines;
using Meltype.Libraries.Chars;
using Meltype.Notation;
using static Meltype.Libraries.Chars.TextChars;

namespace Meltype.Conversion;

internal static class ClauseCandidates
{
    internal static Clause WithTypedCandidates(CompositionTextState text, ConversionEnv env, Clause clause) =>
        MoveEmojiLast(env, WithoutHiddenEmoji(env, AddRawCandidates(text, env, AddTranslations(env, AddOldKana(clause)))));

    /// <summary>変換エンジンの答えが絵文字でも、出さない設定なら除く。ほかに候補が無ければそのまま。</summary>
    private static Clause WithoutHiddenEmoji(ConversionEnv env, Clause clause)
    {
        if (env.Settings.EmojiCandidates) return clause;
        var built = clause.Built.Where(c => !env.HidesEmoji(clause.Reading, c)).ToList();
        return built.Count == 0 || built.Count == clause.Built.Count ? clause : clause with { Built = built };
    }

    private static Clause AddTranslations(ConversionEnv env, Clause clause)
    {
        if (clause.IsEnglish || env.Sources.Translations is not { } dictionary) return clause;
        var words = dictionary.Lookup(clause.First, clause.Reading).Where(w => !clause.Built.Contains(w)).ToList();
        if (words.Count == 0) return clause;
        var learned = env.Sources.TranslationHistory?.Get(clause.Reading) ?? [];
        // learned は選んだ回数の多い順
        words = learned.Select(l => l.Word).Where(words.Contains).Concat(words.Where(w => !learned.Any(l => l.Word == w))).ToList();
        var translations = clause.Translations.Union(words);
        var built = clause.Built.ToList();
        var often = learned.FirstOrDefault(l => l.Count >= 2 && words.Contains(l.Word)).Word;
        if (often is not null)
        {
            // 英訳は何回選んでも最初の候補にしない
            built.Insert(Math.Min(1, built.Count), often);
            words.Remove(often);
        }
        built.AddRange(words);
        return clause with { Built = built, Translations = translations };
    }

    private static string? EnglishSplit(ConversionEnv env, string raw)
    {
        if (raw.Length <= 1) return null;
        var reading = env.Detector.ReadLeaningEnglish(env.LearnedLanguages, raw);
        var hasEnglish = false;
        var allEnglish = true;
        var words = reading.Words;
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var isEnglish = word.Kind switch
            {
                MeltCore.Detection.SpanKind.English or MeltCore.Detection.SpanKind.Verbatim => !word.IsLaughter,
                MeltCore.Detection.SpanKind.Japanese => raw.AsSpan(word.Start, word.End - word.Start).Equals(word.Surface, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            if (isEnglish) hasEnglish = true;
            else allEnglish = false;
            if (hasEnglish && !allEnglish) break;
        }
        if (!hasEnglish || allEnglish) return null;
        var typed = TypedText.Fragment(raw, env);
        if (typed.Pending.Length > 0) return null;
        var segments = env.Detector.SegmentLeaningEnglish(env.LearnedLanguages, typed.PreparedOf(TypedMarks.Read(typed)));
        if (!segments.Any(s => s.IsEnglish) || segments.All(s => s.IsEnglish)) return null;
        return string.Concat(segments.Select(s => s.IsEnglish ? s.Raw : s.Kana));
    }

    private static Clause AddRawCandidates(CompositionTextState text, ConversionEnv env, Clause clause)
    {
        var built = clause.Built.ToList();
        // 入力中の表示が半角の記号 (**・---) なら、変換しても幅を変えない
        if (text.Mode == DisplayMode.Auto && built.Count > 0 &&
            TypedText.Of(text, env).AsDisplayedHalfWidth(built[0], clause.Raw) is var shown && shown != built[0])
        {
            built.Remove(shown);
            built.Insert(0, shown);
        }
        if (built.Count > 0 && TextChars.SymbolsToHalfWidth(built[0]) is var half && half != built[0] && !built.Contains(half))
        {
            built.Add(half);
        }
        if (clause.Raw is { } raw && HasAsciiSymbol(raw))
        {
            // 英語を含む区切り (midika → 身近 の候補に midiか)
            if (IsAsciiLetters(raw) && EnglishSplit(env, raw) is { } split && !built.Contains(split)) built.Add(split);
            // /// で打った … を中点に戻した形 (それで・・・)
            if (built.Count > 0 && KeyReader.SlashesAsDots(built[0], raw) is { } dots && !built.Contains(dots)) built.Add(dots);
            if (!built.Contains(raw)) built.Add(raw);
            if (TextChars.ToFullWidth(raw) is var full && !built.Contains(full)) built.Add(full);
        }
        return clause with { Built = built };
    }

    /// <summary>raw に打ったままの記号 (半角の !〜~) があるか。</summary>
    private static bool HasAsciiSymbol(string raw)
    {
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] is >= '!' and <= '~') return true;
        }
        return false;
    }

    /// <summary>raw が英字だけか。</summary>
    private static bool IsAsciiLetters(string raw)
    {
        for (var i = 0; i < raw.Length; i++)
        {
            if (!char.IsAsciiLetter(raw[i])) return false;
        }
        return true;
    }

    private static Clause AddOldKana(Clause clause)
    {
        if (clause.IsEnglish || clause.Raw is not { } raw) return clause;
        var lower = raw.ToLowerInvariant();
        if (!lower.Contains("wi") && !lower.Contains("we")) return clause;
        if (!clause.Reading.Contains("うぃ") && !clause.Reading.Contains("うぇ")) return clause;
        static string Old(string text) => text.Replace("うぃ", "ゐ").Replace("うぇ", "ゑ").Replace("ウィ", "ヰ").Replace("ウェ", "ヱ");
        var added = new List<string>();
        foreach (var candidate in clause.Built.Concat([clause.Reading, KanaChars.ToKatakana(clause.Reading)]))
        {
            var old = Old(candidate);
            if (old != candidate && !clause.Built.Contains(old) && !added.Contains(old)) added.Add(old);
        }
        return clause with { Built = [.. clause.Built, .. added] };
    }

    internal static Clause Prefer(Clause clause, string text) => clause with { Built = [text, .. clause.Built.Where(c => c != text)] };

    internal static Clause AddCandidates(ConversionEnv env, Clause clause)
    {
        if (clause.Engine is not { } engine) return clause;
        var chosen = clause.Built;
        var added = JapaneseCandidates(env, clause.Reading, engine, null, ConversionUse.Standalone);
        var built = new List<string>(chosen.Count + added.Count);
        built.AddRange(chosen);
        for (var i = 0; i < added.Count; i++)
        {
            if (!chosen.Contains(added[i])) built.Add(added[i]);
        }
        return clause with { Built = built };
    }

    internal static List<string> JapaneseCandidates(ConversionEnv env, string reading, string? inContext, string? before, ConversionUse use)
    {
        // inContext が無いときは、この変換が最初の候補になるので、文と同じ用途 (use) で頼む
        var standalone = inContext is null ? EngineClauses.Convert(env, reading, before, use) : EngineClauses.Standalone(env, reading);
        return CandidateList(env, reading, inContext, standalone);
    }

    /// <summary>入力中 (Composition の TypingCandidates) にも呼ぶので、変換エンジンに頼まない。</summary>
    internal static List<string> CandidateList(ConversionEnv env, string reading, string? inContext, string? standalone)
    {
        var katakana = KanaChars.ToKatakana(reading);
        return DistinctShown(env, reading, english: false, [inContext, .. env.Sources.UserDictionary?.Lookup(reading) ?? [], standalone, .. env.Sources.Candidates?.LookupWords(reading) ?? [],
            reading, katakana, KanaChars.ToHalfWidthKatakana(katakana),
            // 英語の綴り (でぷろい → deploy) は、日本語の候補の順を変えないように後ろに出す
            .. env.Sources.Candidates?.EnglishSpellings(katakana) ?? [], .. EmojiBlock(env, reading)]);
    }

    /// <summary>「，．」の設定では、打った 、 の候補と、変換エンジンが返す ， の候補が、入力欄で同じ ， になる。</summary>
    private static List<string> DistinctShown(ConversionEnv env, string reading, bool english, IEnumerable<string?> candidates)
    {
        var style = env.Settings.Punctuation;
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c)) continue;
            // 候補の文字列自体は保持し、表示後の文字列で重複だけを除く (選択・学習は元の候補を比べる)
            if (shown.Add(Shown(reading, c, english, style))) result.Add(c);
        }
        return result;
    }

    /// <summary>
    /// 候補 1 語の、入力欄に書く文字。候補は 1 語なので、区間 (<see cref="ComposedText"/>) を作らずに
    /// <see cref="NotationRules.Write"/> と同じ文字にする: 読みのままの候補の打った 、。 だけが、設定の句読点になる。
    /// </summary>
    private static string Shown(string reading, string candidate, bool english, PunctuationStyle punctuation)
    {
        if (english || candidate != reading)
        {
            _ = Punctuation.Marks(punctuation);
            return candidate;
        }
        return Punctuation.Rewrite(candidate, punctuation);
    }

    /// <summary>いちばんよく使う絵文字を一覧の最後に置き、変換してすぐ ↑ を押すと選べるようにする (えがお → 😊: issue #133)。</summary>
    private static List<string> EmojiBlock(ConversionEnv env, string reading)
    {
        if (env.Sources.Candidates?.LookupEmoji(reading) is not { Count: > 0 } emoji) return [];
        // いちばんよく使う絵文字が最初なので、逆順にして最後に置く
        var reversed = new List<string>(emoji.Count);
        for (var i = emoji.Count - 1; i >= 0; i--)
        {
            if (!env.HidesEmoji(reading, emoji[i])) reversed.Add(emoji[i]);
        }
        return reversed;
    }

    private static Clause MoveEmojiLast(ConversionEnv env, Clause clause)
    {
        // 変換エンジンが最初の候補に絵文字を返すことがある。今選んでいる候補なので動かさない
        var emoji = EmojiBlock(env, clause.Reading);
        var block = new List<string>();
        for (var i = 0; i < emoji.Count; i++)
        {
            if (ContainsFrom(clause.Built, 1, emoji[i])) block.Add(emoji[i]);
        }
        if (block.Count == 0) return clause;
        var built = new List<string>(clause.Built.Count);
        for (var i = 0; i < clause.Built.Count; i++)
        {
            if (!block.Contains(clause.Built[i])) built.Add(clause.Built[i]);
        }
        built.AddRange(block);
        return clause with { Built = built };
    }

    /// <summary>texts の from 番目から text があるか。</summary>
    private static bool ContainsFrom(IReadOnlyList<string> texts, int from, string text)
    {
        for (var i = from; i < texts.Count; i++)
        {
            if (texts[i] == text) return true;
        }
        return false;
    }

    /// <param name="shown">入力中に見せる形 (<see cref="TypedEnglish"/>)</param>
    internal static List<string> EnglishCandidates(ConversionEnv env, string raw, string shown)
    {
        var canonical = env.Detector.ProperNouns.Canonical(raw.ToLowerInvariant());
        var capitalized = raw.Length > 0 ? char.ToUpperInvariant(raw[0]) + raw[1..] : raw;
        // 短縮語をひらいて見せたときは、ほかのひらいた形も打ったままの短縮語より前に出す
        var expanded = EnglishAbbreviations.Expand(raw) is var forms && forms.Contains(shown) ? forms : [];
        return Distinct([shown, .. expanded, raw, canonical, capitalized, raw.ToUpperInvariant(), TextChars.ToFullWidth(raw)]);
    }

    public static string? Form(Clause clause, DisplayMode mode)
    {
        var source = mode.IsKana() ? clause.IsEnglish ? clause.Kana : clause.Reading : clause.IsEnglish ? clause.Reading : clause.Raw;
        return source is null ? null : TextComposer.Form(mode, source);
    }

    public static CandidateNote WidthNote(IReadOnlyList<string> candidates, string candidate)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            var other = candidates[i];
            if (ReferenceEquals(candidate, other)) continue;
            var note = WidthAgainst(candidate, other);
            if (note != CandidateNote.None) return note;
        }
        return CandidateNote.None;
    }

    private static CandidateNote WidthAgainst(string candidate, string other)
    {
        if (candidate.Length != other.Length) return CandidateNote.None;
        var (full, half) = (false, false);
        for (var i = 0; i < candidate.Length; i++)
        {
            if (candidate[i] == other[i]) continue;
            if (HalfWidth(candidate[i]) == other[i]) full = true;
            else if (HalfWidth(other[i]) == candidate[i]) half = true;
            else return CandidateNote.None;
        }
        return full == half ? CandidateNote.None : full ? CandidateNote.FullWidth : CandidateNote.HalfWidth;
    }

    /// <summary>かなの候補には半角カタカナの候補が必ずあるので、かな (ア → ｱ) を半角にすると、注記がすべての候補に付く。</summary>
    internal static char HalfWidth(char c) => c switch
    {
        '。' => '｡',
        '、' => '､',
        '・' => '･',
        '「' => '｢',
        '」' => '｣',
        >= '！' and <= '～' => (char)(c - 0xFEE0),
        '　' => ' ',
        _ => c,
    };

    internal static string? RomajiReading(ConversionEnv env, string raw)
    {
        // 大文字だけで打った語は、最後の n を ん と読む (TEN → てん: issue #833)。英文の中の pen を日本語にしないように、小文字の語の最後の n は ん と読まない
        return env.Detector.Romaji.TryConvertFragment(raw, final: IsUpperOnly(raw), out var kana) && kana.Length > 0 ? kana : null;
    }

    /// <summary>raw が大文字の英字だけか。</summary>
    private static bool IsUpperOnly(string raw)
    {
        for (var i = 0; i < raw.Length; i++)
        {
            if (!char.IsAsciiLetterUpper(raw[i])) return false;
        }
        return true;
    }

    /// <summary>
    /// 区切りを動かすときも kana (<see cref="Clause.English.RomajiKana"/>) で読み直すので、同じ読みに揃える (issue #2679)。
    /// 最後の n が ん かは、語だけでは決まらず、文の中で続けて打った字で決まる (kendesita の ken → けん)。
    /// 大文字だけで打った語 (TEN) の kana は英字のままなので、語だけで読む。
    /// </summary>
    internal static string? EnglishReading(ConversionEnv env, string raw, string? kana) =>
        kana is { Length: > 0 } && IsKanaOnly(kana) ? kana : RomajiReading(env, raw);

    /// <summary>text がかなだけか。</summary>
    private static bool IsKanaOnly(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!KanaChars.IsKana(text[i])) return false;
        }
        return true;
    }

    internal static List<string> Distinct(params string?[] candidates)
    {
        var list = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrEmpty(candidate) && !list.Contains(candidate)) list.Add(candidate);
        }
        return list;
    }

    private static int DictionaryWordsEnd(ConversionEnv env, IReadOnlyList<string> candidates, string reading)
    {
        var kana = IndexOf(candidates, reading);
        // 読みより後ろに回した辞書の語 (記号の 、 など) は数えない
        var limit = kana < 0 ? candidates.Count : kana;
        return Math.Max(0, Math.Max(LastIndexOf(candidates, env.Sources.UserDictionary?.Lookup(reading), limit),
            LastIndexOf(candidates, env.Sources.Candidates?.LookupWords(reading), limit)));
    }

    /// <summary>words のうち candidates にある位置で、limit より前の最も後ろの位置。無ければ -1。</summary>
    private static int LastIndexOf(IReadOnlyList<string> candidates, IReadOnlyList<string>? words, int limit)
    {
        if (words is null) return -1;
        var last = -1;
        for (var i = 0; i < words.Count; i++)
        {
            var index = IndexOf(candidates, words[i]);
            if (index < limit && index > last) last = index;
        }
        return last;
    }

    internal static IReadOnlyList<string> WithEngineCandidates(ConversionEnv env, Clause clause, IReadOnlyList<string> candidates)
    {
        var reading = clause.IsEnglish ? EnglishReading(env, clause.Reading, clause.Kana) : clause.Reading;
        if (reading is null) return candidates;
        // 変換エンジンの一覧は Mozc の順。先に入れると、次の語が一覧の後ろか、一覧の中の順位まで下がる:
        // 辞書の語 (saiki → PSYQUI が 58 件中 51 番目: issue #1681)、学習した語が最初の候補になったときの Zenzai の答え
        var anchor = clause.IsEnglish ? IndexOf(candidates, reading)
            : new[] { DictionaryWordsEnd(env, candidates, reading), clause.Leading - 1, clause.Engine is { } answer ? IndexOf(candidates, answer) : -1 }.Max();
        if (anchor < 0) return candidates;
        var engine = clause is Clause.Japanese { EngineCandidates: { } own } ? own : AnswerCandidates(env.Conversion.Convert(reading, null, ConversionUse.Standalone, env.WaitsForAnswers));
        // 変換エンジンの答えは、控えた位置 (anchor) の後ろに入れる
        var merged = new List<string?>(candidates.Count + engine.Count);
        for (var i = 0; i <= anchor && i < candidates.Count; i++) merged.Add(candidates[i]);
        for (var i = 0; i < engine.Count; i++)
        {
            if (!env.HidesEmoji(reading, engine[i])) merged.Add(NormalizeHalfWidth(engine[i], reading));
        }
        for (var i = anchor + 1; i < candidates.Count; i++) merged.Add(candidates[i]);
        return DistinctShown(env, clause.Reading, clause.IsEnglish, merged);
    }

    /// <summary>をとる → を取る・を撮る</summary>
    internal static IReadOnlyList<string> AnswerCandidates(IReadOnlyList<ConversionClause>? answer)
    {
        if (answer is not [.., { Candidates: { } last }]) return [];
        var head = new StringBuilder();
        for (var i = 0; i < answer.Count - 1; i++) head.Append(answer[i].Text);
        var prefix = head.ToString();
        var candidates = new string[last.Count];
        for (var i = 0; i < candidates.Length; i++) candidates[i] = prefix + last[i];
        return candidates;
    }

    private static int IndexOf(IReadOnlyList<string> candidates, string text)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i] == text) return i;
        }
        return -1;
    }
}
