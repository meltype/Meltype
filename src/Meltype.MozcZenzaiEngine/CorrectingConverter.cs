// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Frozen;
using Meltype.Config;
using Meltype.Engines;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using static Meltype.Libraries.Chars.TextChars;

namespace Meltype.MozcZenzaiEngine;

/// <summary>
/// Mozc と Zenzai の答え (<see cref="HybridConverter"/>) を直す変換エンジン。読みの形を Mozc に合わせて頼み、答えの文節ごとに、次の順で最初の文字を決める:
///   1. 文脈の手がかり辞書 (前後に 気温 があれば あつい → 暑い: <see cref="ContextRules"/>)
///   2. ユーザーが前に選び直した変換 (学習。conversions.json)
///   3. Mozc・Zenzai の誤変換の直し
/// 直した文節の候補は、直した文字の後ろに元の答えと候補を続ける。
/// </summary>
/// <param name="learning">学習を使うか (設定「学習する」)。OFF の間は覚えたものを当てない。</param>
internal sealed class CorrectingConverter(IConversionEngine inner, ConversionHistory history, ContextRules rules, Func<bool> learning) : IConversionEngine
{
    private readonly object _gate = new();
    private (int Inner, int History, bool Learning) _state;
    private int _generation;

    /// <summary>この変換エンジンが覚えた変換。設定アプリも一覧と消す操作のために開く。</summary>
    internal static ConversionHistory OpenHistory(string dataDirectory, LearningSaves? saves = null) => new(Path.Combine(dataDirectory, "conversions.json"), saves);

    public int Generation
    {
        get
        {
            var state = (inner.Generation, history.Version, learning());
            lock (_gate)
            {
                if (state != _state)
                {
                    _state = state;
                    _generation++;
                }
                return _generation;
            }
        }
    }

    public event Action? Changed
    {
        add => inner.Changed += value;
        remove => inner.Changed -= value;
    }

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => inner.SetUserDictionary(words);

    public string? Reading(string text) => inner.Reading(text);

    public void Learn(string reading, string text)
    {
        if (ConversionHistory.IsLearnableReading(reading)) history.Remember(reading, text);
    }

    public void Forget(string reading) => history.Forget(reading);

    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, string? after, CancellationToken cancel) =>
        AnswerAsync(inner.ConvertAsync, hiragana, before, after, cancel);

    public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, string? after, CancellationToken cancel) =>
        AnswerAsync(inner.LookupAsync, hiragana, before, after, cancel);

    private delegate Task<IReadOnlyList<ConversionClause>?> Ask(string hiragana, string? before, string? after, CancellationToken cancel);

    /// <summary>
    /// Mozc・Zenzai が答えない (起動中・知らない読み) ときも、かなのままの文節に文脈の手がかり・学習を当てる。何も変わらなければ答えない (null)。
    /// </summary>
    private async Task<IReadOnlyList<ConversionClause>?> AnswerAsync(Ask ask, string kana, string? before, string? after, CancellationToken cancel)
    {
        var shaped = await ShapedAsync(ask, kana, before, after, marks: true, cancel).ConfigureAwait(false);
        var parts = shaped is null ? [.. new ConversionClause(kana, kana).SplitAtMarks()] : await JoinSmallKanaAsync(ask, shaped, before, after, cancel).ConfigureAwait(false);
        var texts = parts.Select(p => NormalizeHalfWidth(p.Text, p.Reading)).ToList();
        var result = new List<ConversionClause>(parts.Count);
        var corrected = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            var text = texts[i];
            var others = string.Concat(texts.Where((_, k) => k != i));
            var preferred = await rules.ChooseAsync(part.Reading, Cue(before) + others + after, text, head => StandaloneAsync(head, cancel)).ConfigureAwait(false)
                ?? (learning() ? history.Get(part.Reading) : null);
            // 変換エンジンは、文節が「から」だけだと記号 (～) にしてしまう。記号だけの変換結果は、ひらがなの後ろに回す。
            // Mozc がユーザー辞書の語にした記号 (なかてん → ・) はそのまま
            preferred ??= IsSymbolOnly(text) && part.Reading.All(KanaChars.IsHiragana) && !part.UserWord ? part.Reading : null;
            // ワークアラウンド (Mozc の誤変換): 助詞だけの文節を、Mozc は漢字にする (いぬ|か → 犬化、ひる|か → 昼化、github|に → 二)。かなに戻す。
            // Zenzai を使わないとき (Android・Zenzai を OFF にしたとき・Zenzai が時間切れで Mozc の答えを使うとき) のためだけに残している。
            // Zenzai の答えの文節には当てない。当てると、Zenzai が文全体から選んだ正しい答えを壊す (一般|化 → 一般か、2|個 → に個)。
            // Mozc だけのときの 一般か・に個 は直らない。Zenzai を使わずに変換する場面が無くなったら消す
            preferred ??= part.Zenzai is null && MozcParticles.Contains(part.Reading) && text != part.Reading ? part.Reading : null;
            // カタカナの語の後ろの「っ」で始まる文節 (スパイダーマ + っ！) は、カタカナの「ッ」にする (スパイダーマッ！)。
            preferred ??= i > 0 && text.StartsWith('っ') && texts[i - 1] is [.., var last] && last is >= 'ァ' and <= 'ヺ' or 'ー' ? "ッ" + text[1..] : null;
            // 文頭・記号の後ろの「え、」「え？」(聞き返し) を、変換エンジンは 得 にしてしまう (得、知らん)。かなのまま
            preferred ??= IsInterjection(before ?? "", parts, texts, i) ? part.Reading : null;
            // がち (ガチで) を、変換エンジンは 勝ち にしてしまう (勝ちでやばい)。勝ち の読みは かち なので、がち は ガチ にする
            preferred ??= part.Reading.StartsWith("がち", StringComparison.Ordinal) && text.StartsWith("勝ち", StringComparison.Ordinal) ? "ガチ" + text["勝ち".Length..] : null;
            if (preferred is null || preferred == text)
            {
                result.Add(part with { Text = text });
                continue;
            }
            texts[i] = preferred;
            corrected = true;
            // 候補を返さない答え (句読点で分けた Zenzai の答え) は候補を作らない。呼ぶ側が読みだけの変換を頼んで候補にする
            result.Add(part with { Text = preferred, Candidates = part.Candidates is { } candidates ? [.. new[] { preferred, text }.Concat(candidates).Distinct()] : null });
        }
        return shaped is null && !corrected ? null : result;
    }

    /// <summary>
    /// 文脈の手がかりを探す読みの前の文字: 近くの 20 文字だけ。手がかりは同じ話題の近くの語 (気温 → 暑い) で、
    /// 入力欄の前のほうにある語まで見ると、別の話題の語でも当たる。
    /// </summary>
    private static string Cue(string? before) => before is null ? "" : before[^Math.Min(20, before.Length)..];

    /// <summary>読み kana だけを前後の文脈なしで変換した文字 (Mozc の辞書を引くだけ)。変換できなければかなのまま。</summary>
    private async Task<string?> StandaloneAsync(string kana, CancellationToken cancel) =>
        await inner.LookupAsync(kana, null, null, cancel).ConfigureAwait(false) is { Count: > 0 } clauses ? NormalizeHalfWidth(string.Concat(clauses.Select(c => c.Text)), kana) : kana;

    /// <summary>
    /// 読み kana を Mozc・Zenzai に頼み、答えの文節を Meltype の読みの区切りにする。
    /// 読みのすぐ後ろに打った ! ? (after の先頭) は、全角で付けて頼み、答えから外す。変換エンジンは文の終わりの ？ ！ で区切りを変える
    /// (ちがくない だけでは 土地学内、ちがくない？ なら 違くない？)。答えの最後が付けた記号で終わらなければ、付けずに頼み直す。Mozc は付けた記号の読みと答えを半角 (?) で返す。
    /// </summary>
    private static async Task<List<ConversionClause>?> ShapedAsync(Ask ask, string kana, string? before, string? after, bool marks, CancellationToken cancel)
    {
        if (marks && after is [var following and ('!' or '?'), ..])
        {
            var mark = (char)(following + 0xFEE0);
            if (await ShapedAsync(ask, kana + mark, before, after[1..], marks: false, cancel).ConfigureAwait(false) is [.. var init, var last] &&
                last.Reading is [.., var typed] && (typed == mark || typed == following) && last.Text is [.., var end] && (end == mark || end == following))
            {
                return last.Reading.Length == 1 ? init : [.. init, last with
                {
                    Reading = last.Reading[..^1], Text = last.Text[..^1],
                    Candidates = last.Candidates?.Where(c => c.EndsWith(mark) || c.EndsWith(following)).Select(c => c[..^1]).ToList(),
                }];
            }
        }
        var (reading, context) = Request(kana, before);
        var result = await ask(reading, context, after, cancel).ConfigureAwait(false);
        if (result is null) return null;
        return (reading.Length == kana.Length ? result : WithoutHead(result, reading[..^kana.Length]) as IReadOnlyList<ConversionClause>)?.SelectMany(c => c.SplitAtMarks()).ToList();
    }

    /// <summary>
    /// 読み kana を Mozc・Zenzai に頼むときの読みと前の文脈。前の文字の最後の英数字の語 (python + なら・2026 + ねん) は読みの頭に付けて、前の文脈からは除く。
    /// Mozc は前の文字列のうち最後の英数字の語しか文脈にせず、それも後ろのかなを付属語にしない (python + なら → 奈良) が、読みに入れれば付属語にする (pythonなら)。
    /// </summary>
    private static (string Reading, string? Before) Request(string kana, string? before)
    {
        var start = before?.Length ?? 0;
        while (start > 0 && char.IsAsciiLetterOrDigit(before![start - 1])) start--;
        return (before?[start..] + kana, before?[..start]);
    }

    /// <summary>
    /// 読みの頭に付けた語 head の分を、答えの文節から除く。head の途中で終わる文節は除き、head にまたがる文節は読みと候補から head を除く
    /// (Mozc は英字を全角にした候補も返すので、半角にそろえて比べる)。head で始まる候補が無い文節は、かなのまま。
    /// </summary>
    private static List<ConversionClause>? WithoutHead(IReadOnlyList<ConversionClause> clauses, string head)
    {
        var rest = head;
        var result = new List<ConversionClause>();
        foreach (var clause in clauses)
        {
            if (rest.Length == 0)
            {
                result.Add(clause);
                continue;
            }
            if (clause.Reading.Length <= rest.Length)
            {
                rest = rest[clause.Reading.Length..];
                continue;
            }
            var (prefix, reading) = (rest, clause.Reading[rest.Length..]);
            rest = "";
            bool StartsWithPrefix(string text) => text.Length > prefix.Length && NormalizeHalfWidth(text[..prefix.Length], prefix).Equals(prefix, StringComparison.OrdinalIgnoreCase);
            List<string> candidates = [.. new[] { clause.Text }.Concat(clause.Candidates ?? []).Where(StartsWithPrefix).Select(c => c[prefix.Length..]).Distinct()];
            result.Add(StartsWithPrefix(clause.Text) ? clause with { Reading = reading, Text = candidates[0], Candidates = candidates } : new ConversionClause(reading, reading));
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// 小書きのかな (ぃ ぇ ゃ …) で始まる文節は前の文節とつなげる。小書きのかなから始まる語は無いので、
    /// 変換エンジンの知らない語を区切り間違えたもの (こうぃ → 光|ぃ)。つなげた読みは、その文節だけで頼み直す
    /// (こうぃ → コウィ。wi で打っていれば こゐ も候補に出る)。
    /// </summary>
    private static async Task<List<ConversionClause>> JoinSmallKanaAsync(Ask ask, List<ConversionClause> parts, string? before, string? after, CancellationToken cancel)
    {
        if (!parts.Skip(1).Any(p => p.Reading.Length > 0 && KanaChars.IsSmallKana(p.Reading[0]))) return parts;
        var joined = new List<ConversionClause>();
        foreach (var part in parts)
        {
            if (joined.Count > 0 && part.Reading.Length > 0 && KanaChars.IsSmallKana(part.Reading[0]))
            {
                var reading = joined[^1].Reading + part.Reading;
                var answer = await ShapedAsync(ask, reading, before + string.Concat(joined.Take(joined.Count - 1).Select(c => c.Text)), after, marks: false, cancel).ConfigureAwait(false);
                var text = NormalizeHalfWidth(answer is { Count: > 0 } ? string.Concat(answer.Select(c => c.Text)) : reading, reading);
                // 変換しても漢字の後ろに小書きのかなが残る (光ぃ) なら、カタカナ (コウィ) にする。
                if (Enumerable.Range(1, Math.Max(0, text.Length - 1)).Any(i => KanaChars.IsSmallKana(text[i]) && !KanaChars.IsKana(text[i - 1]))) text = KanaChars.ToKatakana(reading);
                joined[^1] = new ConversionClause(reading, text);
            }
            else joined.Add(part);
        }
        return joined;
    }

    // 助詞だけの文節の読み (ワークアラウンド (Mozc の誤変換) で、かなに戻す読み)
    private static readonly FrozenSet<string> MozcParticles = ["は", "が", "を", "に", "で", "と", "も", "へ", "の", "や", "か", "から", "まで", "より"];

    private static readonly FrozenSet<char> SentencePunctuation = ['、', '。', '，', '．', ',', '.', '！', '？', '!', '?', '…', '‥', '「', '」', '(', ')', '（', '）', ' ', '　'];

    /// <summary>
    /// 文節が「え」だけ (後ろに記号が付いていてもよい) で、文の頭か記号の後ろにあり、後ろが記号か文の終わりか。
    /// こういう「え」は聞き返し・驚き (え、しらん) で、絵 や 得 ではない。texts は文節ごとの今の文字。
    /// </summary>
    private static bool IsInterjection(string before, List<ConversionClause> parts, List<string> texts, int i)
    {
        var reading = parts[i].Reading;
        if (reading.Length == 0 || reading[0] != 'え' || !reading.Skip(1).All(SentencePunctuation.Contains) || texts[i] == reading) return false;
        var previous = i > 0 ? texts[i - 1] : before;
        if (previous.Length > 0 && !SentencePunctuation.Contains(previous[^1])) return false;
        if (reading.Length > 1) return true;
        return i + 1 == parts.Count || texts[i + 1] is [var next, ..] && SentencePunctuation.Contains(next);
    }

    private static bool IsSymbolOnly(string text) => text.Length > 0 && !text.Any(char.IsLetterOrDigit);
}
