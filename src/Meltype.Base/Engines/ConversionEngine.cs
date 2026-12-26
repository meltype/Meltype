// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Chars;

namespace Meltype.Engines;

/// <summary>
/// 文節 1 つ分の変換結果。Reading はその文節の読み (ひらがな)。
/// Zenzai は、この文節の Zenzai の答え (変換ボックスと候補に「Zenzai」と出す。issue #1152)。学習などで Text を変えても残す。Zenzai が答えなければ null。
/// </summary>
public sealed record ConversionClause(string Reading, string Text, string? Zenzai = null)
{
    /// <summary>Mozc がユーザー辞書の語 (活用した形も含む) か、変換エンジンの補正の語句 (Meltype.Core の Dictionary.EngineFixes) を含む候補にした文節。</summary>
    public bool UserWord { get; init; }
    /// <summary>この変換で文節と一緒に受け取った候補 (変換エンジンが返さなければ null)。入力中の文節の候補に使う。</summary>
    public IReadOnlyList<string>? Candidates { get; init; }

    /// <summary>
    /// 文節を、打った句読点 (読みの 、。) だけの文節とほかの文節に分ける。変換エンジンの答えは句読点で分けて返し (Mozc は自分で分けるので、分けるのは読み全体で 1 つの文節の Zenzai の答えなど)、
    /// 変換エンジンが答えないときのかなも同じく分ける。読みと文字の句読点が合わない文節・ユーザー辞書の語 (読みに 、。 を入れて登録した語) は分けない。
    /// </summary>
    public IEnumerable<ConversionClause> SplitAtMarks()
    {
        if (UserWord || !Reading.Any(IsMark)) return [this];
        var (readings, texts) = (Runs(Reading), Runs(Text));
        return readings.Count > 1 && readings.Where(Marks).SequenceEqual(texts.Where(Marks)) && readings.Select(Marks).SequenceEqual(texts.Select(Marks))
            ? readings.Zip(texts, (reading, text) => this with { Reading = reading, Text = text, Zenzai = Zenzai == Text ? text : null, Candidates = null })
            : [this];

        static List<string> Runs(string text) => [.. System.Text.RegularExpressions.Regex.Matches(text, "[、。]+|[^、。]+").Select(m => m.Value)];
        static bool Marks(string run) => IsMark(run[0]);
        static bool IsMark(char c) => c is '、' or '。';
    }
}

/// <summary>
/// 変換エンジン: ひらがな → 漢字かな混じりの変換と、その逆変換・ユーザー辞書。Meltype 自身は変換の辞書を持たず、変換エンジンに頼む。
/// 実装は Meltype.Base だけを参照するプロジェクトに置き (Meltype.MozcZenzaiEngine)、精度を上げた別の実装と差し替えられるようにする。
/// Meltype.Core では ConversionService だけが変換エンジンを持ち、答えを控える。具体的な型を使うのは作るところ (MeltypeRuntime) と、変換エンジンの学習データを開くところ (LearningData) だけ。
/// 答えるまでの時間の上限は変換エンジンが決める (Meltype.MozcZenzaiEngine は、間に合わない Zenzai をあきらめて Mozc の答えにする)。呼ぶ側は待つか、終わったかを見るだけ。
/// </summary>
public interface IConversionEngine
{
    /// <summary>
    /// 文の変換: 文節に区切った、いちばん良い答え。変換できなければ null。
    /// before は読みの前の文字列 (キャレットの前の確定済みの文字列と、変換ボックスで読みより前の文字)。after は読みの後ろの文字列のうち、打つたびに変わらない部分
    /// (読みのすぐ後ろに打った記号と、キャレットの後ろの文字)。どちらも文脈にするだけで、結果には含めない。
    /// after に変換ボックスでまだ打っている後ろの文字を入れないのは、打つたびに要求が変わり、前の打鍵で頼んだ答えの控えを使えなくなるため。
    /// cancel は答えが要らなくなった (読みが変わった) とき。取り消したら null か <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, string? after, CancellationToken cancel);

    /// <summary>
    /// 辞書を引くだけの安い変換 (文節に区切り、文節ごとの候補つき)。英日の区切りの 2 番目以降の案と、文節の候補に足す「その読みだけの変換」に使う。
    /// 案ごと・文節ごとに <see cref="ConvertAsync"/> を頼むと、その数だけ推論を待つ (CPU のみで、文節に分かれた文の変換 1 回あたり中央値 98 ミリ秒増えた)。
    /// </summary>
    Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, string? after, CancellationToken cancel) => ConvertAsync(hiragana, before, after, cancel);

    /// <summary>同じ要求への答えが変わりうるたびに変わる値 (ユーザー辞書を入れ替えた・Zenzai が答えられるようになった・休み始めた)。答えの控えは、この値が同じ間だけ使う。</summary>
    int Generation => 0;

    /// <summary>答えられなかった要求に、今なら答えられる (Mozc・Zenzai が起動した)。<see cref="Generation"/> も変わりうる。どのスレッドからも呼ぶ。</summary>
    event Action? Changed { add { } remove { } }

    /// <summary>
    /// ユーザー辞書を words の語で入れ替える。Pos は Mozc のユーザー辞書の品詞名 (Mozc の src/data/rules/user_pos.def。userdict.txt の 3 列目と同じ)。
    /// 入れ替えて変換に使えるようになったら true。応答を待つので、入力スレッドでは呼ばない。
    /// </summary>
    bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words);

    /// <summary>文字列 (漢字かな混じり) の読み (ひらがな)。再変換で呼ぶ。分からなければ null。キャッシュせず、応答を待つ。</summary>
    string? Reading(string text);

    /// <summary>
    /// ユーザーが変換エンジンの答え・候補の文節 (読み reading) で text を選んで確定した。次から同じ読みの答えにするかは変換エンジンが決める。
    /// 覚えた答えが変われば <see cref="Generation"/> を変える。
    /// </summary>
    void Learn(string reading, string text) { }

    /// <summary>読み reading で覚えたことを忘れる (ユーザーが Meltype の足した候補 (ユーティリティ変換・補助辞書の語) を選んで確定した)。</summary>
    void Forget(string reading) { }
}

/// <summary>キャレットの前の確定済みの文字列から、変換エンジンが文脈に使う部分を取り出す。</summary>
public static class EngineContext
{
    /// <summary>
    /// Zenzai の文脈: 改行を除いた、文をまたぐ文章 (最大 100 文字)。英語もそのまま渡す (GitHub + にわたるこうじ → に渡る工事)。無ければ null。
    /// ニューラルモデルは前の文までの長い文脈ほど強い (文脈の無い きょう → 強 が、「昨日」だけで 今日 になる)。
    /// </summary>
    public static string? Passage(string? before)
    {
        var text = before?.Replace("\r", "").Replace("\n", "").Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > 100 ? text[^100..] : text;
    }
}

