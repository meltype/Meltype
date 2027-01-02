// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Composition;

/// <summary>
/// 入力全体の表示の形を選ぶ動作 (<see cref="FormKeys"/>)。変換中なら変換を抜ける。
/// すべての動作で場合分けするときは <see cref="Match"/> を使う (動作を足すと、直していない所がコンパイルエラーになる)。
/// </summary>
internal abstract record FormAction
{
    private FormAction() { }

    internal abstract T Match<T>(Cases<T> cases);

    internal readonly record struct Cases<T>
    {
        public required Func<Form, T> Form { get; init; }
        public required Func<Alphanumeric, T> Alphanumeric { get; init; }
        public required Func<HalfWidth, T> HalfWidth { get; init; }
        public required Func<ToggleJapaneseForm, T> ToggleJapaneseForm { get; init; }
        public required Func<CycleKana, T> CycleKana { get; init; }
        public required Func<ToggleHiraganaKatakana, T> ToggleHiraganaKatakana { get; init; }
    }

    /// <summary>ひらがな・カタカナ・半角カタカナにする (F6〜F8)。</summary>
    internal sealed record Form(DisplayMode Mode) : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Form(this);
    }

    /// <summary>英字にする (F9・F10)。FirstAsTyped は、見えている内容にかかわらず 1 回目を打ったままにするか。</summary>
    internal sealed record Alphanumeric(DisplayMode Width, bool FirstAsTyped) : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Alphanumeric(this);
    }

    /// <summary>表示がかなだけなら半角カタカナ、それ以外は半角英数にする。</summary>
    internal sealed record HalfWidth(bool FirstAsTyped) : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.HalfWidth(this);
    }

    /// <summary>確定せずに日本語 / 英字の表示を切り替える (入力中の切り替えキー)。</summary>
    internal sealed record ToggleJapaneseForm : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ToggleJapaneseForm(this);
    }

    /// <summary>ひらがな → 全角カタカナ → 半角カタカナ の順に循環する。保護区間 (メンション・URL・パス) では WhenProtected をする (null ならキーを使わない)。</summary>
    internal sealed record CycleKana(FormAction? WhenProtected) : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.CycleKana(this);
    }

    internal sealed record ToggleHiraganaKatakana : FormAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ToggleHiraganaKatakana(this);
    }
}

/// <summary>カーソルのキー。値は仮想キーコード。</summary>
internal enum CursorKey { Left = VirtualKeys.Left, Right = VirtualKeys.Right, Up = VirtualKeys.Up, Down = VirtualKeys.Down, Home = VirtualKeys.Home, End = VirtualKeys.End }

/// <summary>
/// 入力中 (変換中も、変換中の行が無いか使わなかったキー) の動作 (<see cref="TypingKeys"/>)。
/// すべての動作で場合分けするときは <see cref="Match"/> を使う (動作を足すと、直していない所がコンパイルエラーになる)。
/// </summary>
internal abstract record TypingAction
{
    private TypingAction() { }

    internal abstract T Match<T>(Cases<T> cases);

    internal readonly record struct Cases<T>
    {
        public required Func<Form, T> Form { get; init; }
        public required Func<ConvertOrCommitEnglish, T> ConvertOrCommitEnglish { get; init; }
        public required Func<Convert, T> Convert { get; init; }
        public required Func<ConvertAsJapanese, T> ConvertAsJapanese { get; init; }
        public required Func<ConvertAsRomaji, T> ConvertAsRomaji { get; init; }
        public required Func<Commit, T> Commit { get; init; }
        public required Func<CommitTyped, T> CommitTyped { get; init; }
        public required Func<Assist, T> Assist { get; init; }
        public required Func<Cancel, T> Cancel { get; init; }
        public required Func<StepBack, T> StepBack { get; init; }
        public required Func<DeleteBackward, T> DeleteBackward { get; init; }
        public required Func<DeleteForward, T> DeleteForward { get; init; }
        public required Func<Cursor, T> Cursor { get; init; }
        public required Func<Nothing, T> Nothing { get; init; }
    }

    internal sealed record Form(FormAction Action) : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Form(this);
    }

    /// <summary>英語で終わる入力は確定して空白を入れ、それ以外は変換する (Space)。</summary>
    internal sealed record ConvertOrCommitEnglish : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ConvertOrCommitEnglish(this);
    }

    /// <summary>英語・日本語の判定にかかわらず変換する。</summary>
    internal sealed record Convert : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Convert(this);
    }

    /// <summary>英語と判定した語も、ローマ字として読んで変換する (Shift+Space。go → 語、camera → かめら)。</summary>
    internal sealed record ConvertAsJapanese : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ConvertAsJapanese(this);
    }

    /// <summary>
    /// <see cref="ConvertAsJapanese"/> に加えて、設定「英字を主に入力」で英字のまま見せている入力もローマ字として読む (変換キー)。
    /// Space で始めた変換ではないので、入力を始めたときに選んでいた文字を囲む候補は出さない。
    /// </summary>
    internal sealed record ConvertAsRomaji : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ConvertAsRomaji(this);
    }

    /// <summary>確定する。予測の候補を選んでいれば、その候補で確定する (Enter)。</summary>
    internal sealed record Commit : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Commit(this);
    }

    /// <summary>予測の候補を選んでいても、打った入力を確定する (Ctrl+Enter)。</summary>
    internal sealed record CommitTyped : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.CommitTyped(this);
    }

    /// <summary>もしかして・英字の提案・予測の候補 (Step 個先) を選ぶ。どれも無ければ、Converts なら Space と同じ場面で変換を始める (Tab)。</summary>
    internal sealed record Assist(int Step, bool Converts) : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Assist(this);
    }

    internal sealed record Cancel : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Cancel(this);
    }

    /// <summary>見えている内容を 漢字 → ひらがな → 打ったローマ字 の順に一段戻す。戻せる段が無ければ取り消す。</summary>
    internal sealed record StepBack : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.StepBack(this);
    }

    internal sealed record DeleteBackward : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.DeleteBackward(this);
    }

    internal sealed record DeleteForward : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.DeleteForward(this);
    }

    /// <summary>読みの中のカーソルを動かす。直せる読みでなければ、← → ↑ ↓ で文節の選択に入る (Shift+← → は区切りも動かす)。</summary>
    internal sealed record Cursor(CursorKey Key, bool Shift) : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Cursor(this);
    }

    /// <summary>キーを受け取って何もしない。</summary>
    internal sealed record Nothing : TypingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Nothing(this);
    }
}

/// <summary>
/// 変換中の動作 (<see cref="ConvertingKeys"/>)。使わなかったキーは、入力中の行で処理する。
/// すべての動作で場合分けするときは <see cref="Match"/> を使う (動作を足すと、直していない所がコンパイルエラーになる)。
/// </summary>
internal abstract record ConvertingAction
{
    private ConvertingAction() { }

    internal abstract T Match<T>(Cases<T> cases);

    internal readonly record struct Cases<T>
    {
        public required Func<NextCandidate, T> NextCandidate { get; init; }
        public required Func<PreviousCandidate, T> PreviousCandidate { get; init; }
        public required Func<NextPage, T> NextPage { get; init; }
        public required Func<PreviousPage, T> PreviousPage { get; init; }
        public required Func<NextClause, T> NextClause { get; init; }
        public required Func<PreviousClause, T> PreviousClause { get; init; }
        public required Func<ExtendClause, T> ExtendClause { get; init; }
        public required Func<ShrinkClause, T> ShrinkClause { get; init; }
        public required Func<Commit, T> Commit { get; init; }
        public required Func<CommitThroughClause, T> CommitThroughClause { get; init; }
        public required Func<ClauseForm, T> ClauseForm { get; init; }
        public required Func<ClauseHalfWidth, T> ClauseHalfWidth { get; init; }
        public required Func<ClauseCycleKana, T> ClauseCycleKana { get; init; }
        public required Func<BackToTyping, T> BackToTyping { get; init; }
        public required Func<RevertClauseToKana, T> RevertClauseToKana { get; init; }
        public required Func<TabInConversion, T> TabInConversion { get; init; }
    }

    internal sealed record NextCandidate : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.NextCandidate(this);
    }

    internal sealed record PreviousCandidate : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.PreviousCandidate(this);
    }

    internal sealed record NextPage : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.NextPage(this);
    }

    internal sealed record PreviousPage : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.PreviousPage(this);
    }

    internal sealed record NextClause : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.NextClause(this);
    }

    internal sealed record PreviousClause : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.PreviousClause(this);
    }

    internal sealed record ExtendClause : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ExtendClause(this);
    }

    internal sealed record ShrinkClause : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ShrinkClause(this);
    }

    internal sealed record Commit : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Commit(this);
    }

    /// <summary>選んだ文節までを確定する。残りの文節は、KeepConverting なら変換中のまま次の文節を選び、そうでなければ変換前に戻す。</summary>
    internal sealed record CommitThroughClause(bool KeepConverting) : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.CommitThroughClause(this);
    }

    /// <summary>
    /// 選んだ文節だけを Mode の形にする。文節が 1 つなら使わない (入力中の行の、入力全体の形にする)。
    /// Always が false (設定「変換中の F6〜F10 は選んだ文節だけに効かせる」が OFF) なら、文節の区切りを動かした後 (<see cref="ConversionEdits.Resized"/>) だけ使う。
    /// </summary>
    internal sealed record ClauseForm(DisplayMode Mode, bool Always) : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ClauseForm(this);
    }

    /// <summary>選んだ文節だけを、かなだけなら半角カタカナ、それ以外は半角英数にする。文節が 1 つなら使わない。Always は <see cref="ClauseForm"/> と同じ。</summary>
    internal sealed record ClauseHalfWidth(bool Always) : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ClauseHalfWidth(this);
    }

    /// <summary>選んだ文節だけを、押すたびに ひらがな → 全角カタカナ → 半角カタカナ と切り替える。文節が 1 つなら使わない。Always は <see cref="ClauseForm"/> と同じ。</summary>
    internal sealed record ClauseCycleKana(bool Always) : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ClauseCycleKana(this);
    }

    internal sealed record BackToTyping : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.BackToTyping(this);
    }

    /// <summary>選んだ文節だけをかなに戻して、変換を続ける。文節が 1 つなら <see cref="BackToTyping"/> と同じ。</summary>
    internal sealed record RevertClauseToKana : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.RevertClauseToKana(this);
    }

    /// <summary>もしかしてを直して変換し直す。Tab で始めた変換なら、Step 個先の候補を選ぶ。どちらでもなければ使わない。</summary>
    internal sealed record TabInConversion(int Step) : ConvertingAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.TabInConversion(this);
    }
}

/// <summary>変換中に文字を打ったとき (ローマ字・SKY 配列のどちらでも)。</summary>
internal abstract record TypedAction
{
    private TypedAction() { }

    /// <summary>今の候補で確定して、新しい入力を始める。</summary>
    internal sealed record CommitAndType : TypedAction;

    /// <summary>変換をやめて、打った文字を続けて入れる。選んでいた候補は、もう一度変換したときに同じ読みの文節で使う。</summary>
    internal sealed record KeepTyping : TypedAction;
}

/// <summary>変換中に修飾キー無しで 1〜9 (テンキーを含む) を押したとき。</summary>
internal abstract record DigitsAction
{
    private DigitsAction() { }

    /// <summary>今見えている候補の一覧のページから、押した数字の番号の候補を選ぶ。</summary>
    internal sealed record SelectCandidate : DigitsAction;
}
