// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Chars;

namespace Meltype.Engines;

/// <summary>
/// 文節 1 つ分の変換結果。Reading はその文節の読み (ひらがな)。
/// Zenzai は、この文字列が Zenzai の答えか (変換ボックスに「Zenzai」と出す。issue #1152)。
/// </summary>
public sealed record ConversionClause(string Reading, string Text, bool Zenzai = false)
{
    /// <summary>Mozc がユーザー辞書の語を含む候補にした文節 (活用した形も含む)。</summary>
    public bool UserWord { get; init; }
    /// <summary>この変換で文節と一緒に受け取った候補 (変換エンジンが返さなければ null)。入力中の文節の候補に使う。</summary>
    public IReadOnlyList<string>? Candidates { get; init; }
}

/// <summary>
/// ひらがな → 漢字かな混じりの変換。Meltype 自身は変換の辞書を持たず、変換エンジン (<see cref="IConversionEngine"/>) に頼む。
/// 答えるまでの時間の上限は変換エンジンが決める (Meltype.MozcZenzaiEngine は、間に合わない Zenzai をあきらめて Mozc の答えにする)。呼ぶ側は待つか、終わったかを見るだけ。
/// 入力スレッドからは Meltype.Core の ConversionService が呼び、答えを控える。テストの偽物の変換エンジンはこの型だけを実装する。
/// </summary>
public interface IKanjiConverter
{
    /// <summary>
    /// 文の変換: 文節に区切った、いちばん良い答え。before はキャレットの前の確定済みの文字列そのまま (文脈にするだけで、結果には含めない)。変換できなければ null。
    /// cancel は答えが要らなくなった (読みが変わった) とき。取り消したら null か <see cref="OperationCanceledException"/>。
    /// </summary>
    Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel);

    /// <summary>
    /// 辞書を引くだけの安い変換 (文節に区切り、文節ごとの候補つき)。英日の区切りの 2 番目以降の案と、文節の候補に足す「その読みだけの変換」に使う。
    /// 案ごと・文節ごとに <see cref="ConvertAsync"/> を頼むと、その数だけ推論を待つ (CPU のみで、文節に分かれた文の変換 1 回あたり中央値 98 ミリ秒増えた)。
    /// </summary>
    Task<IReadOnlyList<ConversionClause>?> LookupAsync(string hiragana, string? before, CancellationToken cancel) => ConvertAsync(hiragana, before, cancel);

    /// <summary>同じ要求への答えが変わりうるたびに変わる値 (ユーザー辞書を入れ替えた・Zenzai が答えられるようになった・休み始めた)。答えの控えは、この値が同じ間だけ使う。</summary>
    int Generation => 0;

    /// <summary>答えられなかった要求に、今なら答えられる (Mozc・Zenzai が起動した)。<see cref="Generation"/> も変わりうる。どのスレッドからも呼ぶ。</summary>
    event Action? Changed { add { } remove { } }
}

/// <summary>
/// 差し替えられる変換エンジンの単位。Meltype.Core は、作るところ (MeltypeRuntime.CreateConverter) 以外ではこの型だけを使う。
/// 実装は Meltype.Base だけを参照するプロジェクトに置く (Meltype.MozcZenzaiEngine)。
/// </summary>
public interface IConversionEngine : IKanjiConverter
{
    /// <summary>
    /// ユーザー辞書を words の語で入れ替える。Pos は Mozc のユーザー辞書の品詞名 (Mozc の src/data/rules/user_pos.def。userdict.txt の 3 列目と同じ)。
    /// 入れ替えて変換に使えるようになったら true。応答を待つので、入力スレッドでは呼ばない。
    /// </summary>
    bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words);

    /// <summary>文字列 (漢字かな混じり) の読み (ひらがな)。再変換で呼ぶ。分からなければ null。キャッシュせず、応答を待つ。</summary>
    string? Reading(string text);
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

