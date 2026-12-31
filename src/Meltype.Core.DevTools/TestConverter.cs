// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Engines;

namespace Meltype.DevTools;

/// <summary>
/// 偽の変換エンジンの土台。文節に区切った答え (ConvertClauses) が無ければ、読み全体の答え (Convert) を 1 つの文節にして返す。
/// 偽物は、答えやすい方を書く。
/// </summary>
internal abstract class TestConverter : IConversionEngine
{
    public virtual string? Convert(string hiragana, string? before) => null;

    public virtual IReadOnlyList<ConversionClause>? ConvertClauses(string hiragana, string? before) => null;

    /// <summary>文全体の候補 (よい順)。返すなら <see cref="HasSentences"/> も true にする。</summary>
    public virtual IReadOnlyList<IReadOnlyList<ConversionClause>>? SentencesOf(string hiragana) => null;

    public virtual bool HasSentences => false;

    Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> IConversionEngine.SentencesAsync(string hiragana, string? before, int max, CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<IReadOnlyList<ConversionClause>>?>(SentencesOf(hiragana)?.Take(max).ToList());

    public virtual int Generation => 0;

    // 偽物は逆変換しない・ユーザー辞書を持たない (再変換の読みは TypingHarness の選んだ文字が持つ。SelectionReadings)
    public string? Reading(string text) => null;

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;

    // 偽物は同期で答える (変換サービスはすぐ控えるので、打っている間にも答えが見える)
    Task<IReadOnlyList<ConversionClause>?> IConversionEngine.ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
        Task.FromResult<IReadOnlyList<ConversionClause>?>(Answer(hiragana, before));

    /// <summary>
    /// 読み全体の答え。無ければ、英数字の混ざった読み (githubにぷっしゅ) を、英数字の部分はそのままの文節、かなの部分はその部分だけの答えにする
    /// (偽物にはかなの読みの答えだけを書く)。どのかなの部分にも答えが無ければ null。
    /// </summary>
    private IReadOnlyList<ConversionClause>? Answer(string hiragana, string? before)
    {
        if (Whole(hiragana, before) is { } whole) return whole;
        var runs = System.Text.RegularExpressions.Regex.Matches(hiragana, "[A-Za-z0-9]+|[^A-Za-z0-9]+").Select(m => m.Value).ToList();
        if (runs.Count < 2) return null;
        var result = new List<ConversionClause>();
        var answered = false;
        foreach (var run in runs)
        {
            if (char.IsAsciiLetterOrDigit(run[0]))
            {
                result.Add(new ConversionClause(run, run));
                continue;
            }
            var part = Whole(run, before + string.Concat(result.Select(c => c.Text)));
            answered |= part is not null;
            result.AddRange(part ?? [new ConversionClause(run, run)]);
        }
        return answered ? result : null;
    }

    private IReadOnlyList<ConversionClause>? Whole(string hiragana, string? before) =>
        ConvertClauses(hiragana, before) ?? (Convert(hiragana, before) is { } text ? [new ConversionClause(hiragana, text)] : null);
}

/// <summary>同期で答える偽の変換エンジン (変換サービスはすぐ控えるので、打っている間にも答えが見える)。Lookup は、書かなければ Convert と同じ。</summary>
internal abstract class SyncConverter : IConversionEngine
{
    public abstract IReadOnlyList<ConversionClause>? Convert(string hiragana, string? before);

    public virtual IReadOnlyList<ConversionClause>? Lookup(string hiragana, string? before) => Convert(hiragana, before);

    public virtual int Generation => 0;

    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) => Task.FromResult(Convert(hiragana, before));

    public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) => Task.FromResult(Lookup(hiragana, before));

    public string? Reading(string text) => null;

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;
}

/// <summary>
/// 変換エンジン inner の逆変換を、TypingHarness の入力欄で選んだ文字の読み (テストが決める) に替える。選んだ文字でなければ null。
/// アプリでは、選んだ文字の読みは変換エンジンの逆変換。
/// </summary>
internal sealed class SelectionReadings(IConversionEngine inner, Func<Composition.ReconversionSelection?> selection) : IConversionEngine
{
    public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) => inner.ConvertAsync(hiragana, before, cancel);

    public Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) => inner.LookupAsync(hiragana, before, cancel);

    public int Generation => inner.Generation;

    public event Action? Changed
    {
        add => inner.Changed += value;
        remove => inner.Changed -= value;
    }

    public string? Reading(string text) => selection() is { } selected && selected.Text == text ? selected.Reading : null;

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => inner.SetUserDictionary(words);

    public bool HasSentences => inner.HasSentences;

    public Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> SentencesAsync(string hiragana, string? before, int max, CancellationToken cancel) =>
        inner.SentencesAsync(hiragana, before, max, cancel);
}

/// <summary>
/// 変換エンジン inner の答えの文節に、文節の読みの候補の一覧 more を持たせる (more が空ならその文節は inner の候補のまま)。
/// inner が答えない読みも、more に候補があれば、かなのままの 1 文節に候補を持たせて答える。
/// </summary>
internal sealed class MoreCandidatesConverter(IConversionEngine inner, Func<string, IReadOnlyList<string>> more) : IConversionEngine
{
    public async Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel) =>
        With(hiragana, await inner.ConvertAsync(hiragana, before, cancel).ConfigureAwait(false));

    public async Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) =>
        With(hiragana, await inner.LookupAsync(hiragana, before, cancel).ConfigureAwait(false));

    public int Generation => inner.Generation;

    public event Action? Changed
    {
        add => inner.Changed += value;
        remove => inner.Changed -= value;
    }

    public string? Reading(string text) => inner.Reading(text);

    public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => inner.SetUserDictionary(words);

    public bool HasSentences => inner.HasSentences;

    public Task<IReadOnlyList<IReadOnlyList<ConversionClause>>?> SentencesAsync(string hiragana, string? before, int max, CancellationToken cancel) =>
        inner.SentencesAsync(hiragana, before, max, cancel);

    private List<ConversionClause>? With(string hiragana, IReadOnlyList<ConversionClause>? answer) =>
        answer?.Select(c => more(c.Reading) is { Count: > 0 } found ? c with { Candidates = found } : c).ToList()
        ?? (more(hiragana) is { Count: > 0 } only ? [new ConversionClause(hiragana, hiragana) { Candidates = only }] : null);
}

/// <summary>テストから変換エンジンを呼ぶ。</summary>
internal static class ConverterCalls
{
    /// <summary>アプリと同じ変換エンジン (Zenzai なし)。付属語・活用のように、語のつながりで決まる変換は、偽の変換エンジンでは確かめられない。</summary>
    public static Conversion.Engines.EngineConverter Engine() => new(Detection.CompositionDetector.CreateDefault().Engine);

    /// <summary>答えるまで待った文の変換。</summary>
    public static IReadOnlyList<ConversionClause>? Convert(this IConversionEngine converter, string hiragana, string? before) =>
        converter.ConvertAsync(hiragana, before, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>答えるまで待った辞書を引く変換。</summary>
    public static IReadOnlyList<ConversionClause>? Lookup(this IConversionEngine converter, string hiragana, string? before) =>
        converter.LookupAsync(hiragana, before, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>文節をつなげた文字列。変換できなければ null。</summary>
    public static string? ConvertText(this IConversionEngine converter, string hiragana, string? before) =>
        converter.Convert(hiragana, before) is { Count: > 0 } clauses ? string.Concat(clauses.Select(c => c.Text)) : null;
}
