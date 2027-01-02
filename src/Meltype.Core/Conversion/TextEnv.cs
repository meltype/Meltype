// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;
using Meltype.Learning;
using Meltype.Libraries.CodeText;
using Meltype.Libraries.Lexicon;

namespace Meltype.Conversion;

/// <summary>打ったものを読む処理 (<see cref="TypedText"/>) が使う、入力欄の状態でないもの (判定器・入力欄のアプリの設定)。</summary>
internal record TextEnv(CompositionDetector Detector, Config.Settings Settings, LanguageMemory? Languages = null)
{
    /// <summary>打った英字を読み直す断片なら、読み直す元の入力 (<see cref="ForFragment"/>)。断片でなければ null。</summary>
    public FragmentOrigin? Fragment { get; init; }

    /// <summary>判定に使う英語 / 日本語の学習。打った英字を読み直す断片は、読み直す元の入力のものを使う。null なら学習を使わない (設定 Settings.LearningEnabled が OFF)。</summary>
    public LanguageMemory? LearnedLanguages => Fragment is { } origin ? origin.Languages : Languages;

    /// <summary>
    /// 打った英字の一部を読み直すために作る断片に渡すもの。この env は読み直す元の入力のもの。
    /// 断片は設定によらず既定の設定 (自動判定・z の記号・/ のまま) で読む。英語 / 日本語の学習は元の入力のもの。
    /// </summary>
    public TextEnv ForFragment() =>
        new(Detector, new Config.Settings()) { Fragment = new FragmentOrigin(LearnedLanguages), Context = () => TextContext.None };

    /// <summary>入力欄の文脈。使うたびに、そのときの入力欄の文字と自分の確定の記録から決める (Composition の CompositionContext.ContextOf)。</summary>
    public required Func<TextContext> Context { get; init; }

    /// <summary>小文字の語 word を固有名詞の一覧の表記にする (一覧に無ければ null)。学習を持つ <see cref="ConversionEnv"/> は、ユーザーが小文字で確定した語を null にする。</summary>
    protected virtual string? ProperNounCanonical(string word) => Detector.ProperNouns.Canonical(word);

    /// <summary>before の後ろに打った小文字の語 word を、空白で区切って書く名前の続きの表記にする (続きでなければ null)。学習の扱いは <see cref="ProperNounCanonical"/> と同じ。</summary>
    protected virtual string? ContinuedName(string before, string word) => Detector.ProperNouns.Continued(before, word);

    /// <summary>
    /// <see cref="Conversion.TypedEnglish"/> に渡す文脈。引用符・コードの中かは、入力欄の種類によらず、キャレットの前の確定済みの文字と打った文字だけで決める
    /// (チャット・Markdown に書くコードも同じ)。決まりはコードの入力欄の文字列の判定と共通。
    /// 打った英字 1 語ごとに読むので、作ったものを持ち回す (文脈の文字は、渡した関数が使うときに読む)。
    /// </summary>
    internal TypedEnglishContext TypedEnglish
    {
        get
        {
            // with で別インスタンスになった場合と、Settings.ExpandEnglishAbbreviations の書き換えは作り直す
            var expand = Settings.ExpandEnglishAbbreviations;
            if (Volatile.Read(ref _typed) is { } cached && ReferenceEquals(cached.Owner, this) && cached.Expand == expand) return cached.English;
            var english = new TypedEnglishContext(ProperNounCanonical, word => DictionarySource.CommonEnglishWords.Contains(word),
                typed => CodeText.Classify(Context().PrecedingText + typed, Settings) == LineKind.String, () => Context().PrecedingText, () => Context().FollowingText, expand, ContinuedName);
            // 参照を 1 つ書くだけにして、並列に読んでも中途半端な組を見ないようにする
            Volatile.Write(ref _typed, new(this, expand, english));
            return english;
        }
    }

    private TypedEnglishMemo? _typed;

    /// <summary>作った <see cref="TypedEnglish"/> と、その所有インスタンス・省略語展開の設定。</summary>
    private sealed record TypedEnglishMemo(TextEnv Owner, bool Expand, TypedEnglishContext English);

    /// <summary>
    /// 打ったもの state を読んだ値。1 つの出来事の中で何度も読むので、打ったもの・文脈・辞書と学習の版が同じ間は作り直さない
    /// (同じ打ったものを 1 キーで 9 回ほど読む)。
    /// </summary>
    internal TypedText TypedTextOf(CompositionTextState state, bool typedOnly)
    {
        var context = Context();
        var versions = (UserWords: Detector.Engine.UserWords.Version, Learned: LearnedLanguages?.Version ?? -1);
        // with で別インスタンスになった場合は、所有インスタンスで見分ける
        if (Volatile.Read(ref _text) is { } cached && ReferenceEquals(cached.Owner, this) && ReferenceEquals(cached.State, state) &&
            cached.TypedOnly == typedOnly && cached.Context == context && cached.Versions == versions)
            return cached.Text;
        var text = TypedText.Build(state, this, typedOnly);
        // 参照を 1 つ書くだけにして、並列に読んでも中途半端な組を見ないようにする
        Volatile.Write(ref _text, new(this, state, typedOnly, context, versions, text));
        return text;
    }

    private TypedTextMemo? _text;

    /// <summary>作った <see cref="TypedText"/> と、その元 (所有インスタンス・打ったもの・文脈・辞書と学習の版)。</summary>
    private sealed record TypedTextMemo(TextEnv Owner, CompositionTextState State, bool TypedOnly, TextContext Context, (int UserWords, int Learned) Versions, TypedText Text);
}

/// <summary>
/// 入力欄の文脈。PrecedingText・FollowingText はキャレットの前後の確定済みの文字列 (変換エンジンに渡す・英単語の前後の空白を決める)。
/// PrecedingEnglish・FollowingEnglish は、前・後ろの文字が英語なら true、日本語なら false、分からなければ null。英語とも日本語とも読める語 (sushi など) の扱いを決める。
/// PrecedingEnglishSentence は、キャレットの前が英文の途中 ("I want ") か。日本語の文の中の英単語 (GitHub の) より強い英語の根拠。
/// PrecedingEnglishName は、キャレットの前が名前を言う英文 ("my name is ") か。
/// </summary>
internal sealed record TextContext(string? PrecedingText, bool? PrecedingEnglish, bool PrecedingEnglishSentence, bool PrecedingEnglishName, string? FollowingText, bool? FollowingEnglish)
{
    public static readonly TextContext None = new(null, null, false, false, null, null);

    /// <summary>キャレットの前が空白で終わる英語 ("Hello "・"GitHub ") か。英単語を確定したすぐ後 ("GitHub") は含まない。</summary>
    public bool EndsWithEnglishAndSpace => PrecedingEnglish == true && PrecedingText is [.., ' '];
}

/// <summary>打った英字を読み直す断片が、読み直す元の入力から引き継ぐもの。Languages は元の入力で使う英語 / 日本語の学習。</summary>
internal sealed record FragmentOrigin(LanguageMemory? Languages);
