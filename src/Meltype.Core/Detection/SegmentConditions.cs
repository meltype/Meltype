// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Detection;

/// <summary>打った文字のほかに、日英の区切りを決めるもの。</summary>
internal sealed record SegmentConditions
{
    /// <summary>キャレットの前の文字 (打った文字を分けて区切るときは、その前の部分も含む)。</summary>
    public string Before { get; init; } = "";

    /// <summary>キャレットの後ろが英語 (sushi| is great)。</summary>
    public bool BeforeEnglish { get; init; }

    /// <summary>自動判定を使わない (設定 AutoDetection が OFF)。Shift で打った大文字始まりの語だけを英語にする。</summary>
    public bool Manual { get; init; }

    /// <summary>@ の後ろの名前を英字のまま守る (設定「@ の後ろを英語にする」)。false なら @ の後ろのローマ字も日本語と比べる。</summary>
    public bool EnglishMentions { get; init; } = true;

    /// <summary>打ち始めの / を ・ にした。/ から始まる語をコマンド (/repro) とみなさない。</summary>
    public bool SlashAsDot { get; init; }

    /// <summary>zh zj zk zl を矢印と読む (設定 ZSymbols)。false なら、z はほかの英字と同じ。</summary>
    public bool ZSymbols { get; init; } = true;

    /// <summary>キャレットの前が英語。打ち始めの記号 (hello の後ろの !) を半角のままにする。</summary>
    public bool AfterEnglish { get; init; }

    /// <summary>英単語のすぐ後ろの , . を句読点にする。false なら、英字だけの入力の , . は半角のまま。</summary>
    public bool PunctuateAfterEnglish { get; init; } = true;

    /// <summary>英語 / 日本語の学習。使わないなら null。</summary>
    public LanguageMemory? Learned { get; init; }

    /// <summary>SKY 配列のように打った単位の読みをそのまま使う (n 1 つで打った ん の再分割をしない)。</summary>
    public bool KeepUnitReadings { get; init; }
}
