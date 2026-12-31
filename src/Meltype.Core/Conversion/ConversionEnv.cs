// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Utility;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Rewriting;

namespace Meltype.Conversion;

/// <summary>
/// 文節を作る処理 (<see cref="EngineClauses"/>・<see cref="LiveConversion"/>・<see cref="Sentences"/>・<see cref="ClauseCandidates"/>) が使う、入力欄の状態でないもの
/// (判定器・変換サービス・辞書・学習データ・入力欄のアプリの設定・OS の値)。Composition の CompositionEnv がこれを継いで、出来事ごとに作る。
/// </summary>
internal record ConversionEnv(CompositionDetector Detector, ConversionService Conversion, ConversionSources Sources, Config.Settings Settings)
    : TextEnv(Detector, Settings, Sources.Languages)
{
    /// <summary>
    /// 変換エンジンの答えを後から受け取れるフロント (答えが届いたら Composition の CompositionController.RefreshConversion を呼ぶ) か。
    /// false なら答えるまで待つ (--repro・--self-test)。
    /// </summary>
    public bool LateResults { get; init; }

    /// <summary>変換した文を書き換える規則。null なら書き換えない。</summary>
    public IRewriter? Rewriter => Settings.KeigoMode ? KeigoRewriter.Instance : null;

    /// <summary>変換エンジンの答えを待つか (待つ上限は変換エンジンが決める)。待たないなら、答えていない読みはかなのまま。</summary>
    public bool WaitsForAnswers { get; init; } = true;

    /// <summary>打っている間に見せる答えの問い合わせ (<see cref="ConversionService.Live"/>)。null なら <see cref="WaitsForAnswers"/> に従う。</summary>
    public ConversionService.LiveQuery? LiveQuery { get; init; }

    public UtilitySources Utility { get; init; } = new();

    /// <summary>設定「絵文字・顔文字の候補」が OFF なので、読み reading の候補 text を出さないか。打ったままの文字と、ユーザー辞書に登録した語は出す。</summary>
    public bool HidesEmoji(string reading, string text) =>
        !Settings.EmojiCandidates && text != reading &&
        (EmojiChars.IsEmoji(text) || EmojiChars.IsMozcKaomoji(text) || (EmojiChars.IsKaomoji(text) && Sources.Candidates?.LookupEmoji(reading).Contains(text) == true)) &&
        Sources.UserDictionary?.Lookup(reading).Contains(text) != true;

    /// <summary>前に選んで覚えた絵文字も、出さない設定なら使わない。</summary>
    private string? Shown(string reading, string? learned) => learned is not null && HidesEmoji(reading, learned) ? null : learned;

    /// <summary>
    /// ユーザーが選び直して覚えた、読み reading の変換 (次から最初の候補にする)。無ければ null。
    /// text は reading を含む入力。語の一部の数字には使わない (<see cref="ConversionHistory.IsPartOfWord"/>)。
    /// </summary>
    public string? LearnedConversion(string reading, CompositionTextState text) =>
        ConversionHistory.IsPartOfWord(reading, text.TypedRaw) ? null : Shown(reading, Sources.History?.Get(reading));

    /// <summary>直前の文脈 (preceding) と直後の文脈 (following) に合う文脈学習の変換。無ければ null。</summary>
    public string? ContextualLearnedConversion(string reading, string preceding, string? engineText = null, string? following = null) =>
        Shown(reading, Sources.History?.GetContextual(reading, preceding, engineText, following, SurfaceCost));

    /// <summary>直前の文脈 (preceding) と直後の文脈 (following) に合う文脈学習の候補とスコア一覧 (スコア降順)。</summary>
    public IReadOnlyList<(string Text, double Score)> ContextualRankedConversions(string reading, string preceding, string? engineText = null, string? following = null) =>
        [.. (Sources.History?.RankContextual(reading, preceding, engineText, following, SurfaceCost) ?? []).Where(c => !HidesEmoji(reading, c.Text))];

    /// <summary>文脈学習を優先し、無ければ文脈なしの学習を返す。</summary>
    public string? LearnedConversion(string reading, string? preceding, string? engineText = null, string? following = null) =>
        Shown(reading, Sources.History?.Get(reading, preceding, engineText, following, SurfaceCost));

    private int? SurfaceCost(string word) => Detector.Engine.Converter.Dictionary.MinSurfaceCost(word);

    /// <inheritdoc/>
    protected override string? ProperNounCanonical(string word) => Sources.History?.Get(word) == word ? null : base.ProperNounCanonical(word);
}

/// <summary>文節を作る処理が使う辞書・学習データと、設定でない外の入力。Composition の CompositionServices がこれを継ぐ。</summary>
internal record ConversionSources
{
    /// <summary>同音異義語などの補助候補。</summary>
    public CandidateDictionary? Candidates { get; init; }

    /// <summary>前後の文字列の手がかりで候補を選ぶ規則 (気温 → 暑い)。</summary>
    public ContextRules? ContextRules { get; init; }

    /// <summary>ユーザーが選び直した変換の記録 (次から最初の候補にする)。</summary>
    public ConversionHistory? History { get; init; }

    /// <summary>英訳の候補 (複雑な → complex)。null なら出さない。</summary>
    public TranslationDictionary? Translations { get; init; }

    /// <summary>今の時刻 (いま・なう → 17:22 の候補に使う。テストで差し替える)。</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    /// <summary>選んだ英訳の記録 (普通の変換の学習より弱く効かせる)。</summary>
    public ChoiceCounts? TranslationHistory { get; init; }

    /// <summary>選んだユーティリティ変換の書式の記録。</summary>
    public ChoiceCounts? UtilityFormats { get; init; }

    /// <summary>ユーザー辞書 (変換で最優先に使う)。</summary>
    public UserDictionary? UserDictionary { get; init; }

    /// <summary>ユーザーが英字 / かなに直した語の学習。</summary>
    public LanguageMemory? Languages { get; init; }
}
