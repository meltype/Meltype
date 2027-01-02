// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Composition;

/// <summary>表の行のキー。Modifiers は Shift と Ctrl だけ (Ctrl と一緒に押した Alt・Win は見ない)。</summary>
internal readonly record struct Chord(int Vk, ShortcutModifiers Modifiers);

/// <summary>
/// 場面ごとの「キー → 動作」の表。変換中は Converting の行、無いか使わなかったら Typing の行を引き、どちらも無いキーは文字なら打ち、文字でなければ確定してアプリに通す。
/// Typed は変換中に文字を打ったとき、Digits は変換中の 1〜9 (null なら普通に打った数字)。
/// </summary>
internal sealed record Keymap(
    IReadOnlyDictionary<Chord, TypingAction> Typing,
    IReadOnlyDictionary<Chord, ConvertingAction> Converting,
    TypedAction Typed,
    DigitsAction? Digits)
{
    /// <summary>
    /// Ctrl を押して ; か : を打ったキー。配列によって同じ仮想キーが = などになるので、記号は実際の文字で見る。
    /// 仮想キーコード (0〜255) と重ならない値にする。
    /// </summary>
    private const int SemicolonOrColon = 0x100;

    internal static Chord ChordOf(KeyPress key) => new(
        key.Control && key.Ch is ';' or ':' ? SemicolonOrColon : key.Vk,
        (key.Shift ? ShortcutModifiers.Shift : ShortcutModifiers.None) | (key.Control ? ShortcutModifiers.Control : ShortcutModifiers.None));

    /// <summary>入力中に Ctrl と一緒に押すと、変換ボックスで使うキー (仮想キーコード)。変換前と変換中で起動設定ごとに一度だけ作る。</summary>
    internal ImmutableArray<int> TypingControlKeys { get; } = ControlKeysOf(Typing.Keys);

    internal ImmutableArray<int> ConvertingControlKeys { get; } = ControlKeysOf(Typing.Keys.Concat(Converting.Keys));

    private static ImmutableArray<int> ControlKeysOf(IEnumerable<Chord> chords) =>
        [.. chords.Where(chord => chord.Modifiers == ShortcutModifiers.Control && chord.Vk != SemicolonOrColon).Select(chord => chord.Vk).Distinct().Order()];

    /// <summary>キーの働きを決める設定の値。表はこの値だけから作る。</summary>
    private sealed record KeySettings(
        bool SeparateKeyRoles, bool NonConvertCyclesKana, bool AlphanumericKeyStartsAsTyped, bool TabConversion, bool EscStepsBack,
        bool AtokConversionKeys, bool PartialCommit, bool FunctionKeysAffectSelectedClause, bool EscRevertsSelectedClause,
        bool ContinueAfterConversion, bool NumberKeysSelectCandidates, ControlKeyLayout ControlKeys, string ControlKeyBindings)
    {
        public static KeySettings Of(Settings settings) => new(
            settings.SeparateKeyRoles, settings.NonConvertCyclesKana, settings.AlphanumericKeyStartsAsTyped, settings.TabConversion, settings.EscStepsBack,
            settings.AtokConversionKeys, settings.PartialCommit, settings.FunctionKeysAffectSelectedClause, settings.EscRevertsSelectedClause,
            settings.ContinueAfterConversion, settings.NumberKeysSelectCandidates, settings.ControlKeys, settings.ControlKeyBindings);
    }

    private KeySettings? Source { get; init; }

    /// <summary>settings から作っても同じ表になるか (キーの働きを決める設定の値が、この表を作ったときと同じか)。</summary>
    internal bool IsFor(Settings settings) => Source == KeySettings.Of(settings);

    /// <summary>キーの働きを決める設定から作った表。</summary>
    internal static Keymap FromSettings(Settings settings) => Build(KeySettings.Of(settings));

    private static Keymap Build(KeySettings settings)
    {
        var typing = new Dictionary<Chord, TypingAction>();
        var converting = new Dictionary<Chord, ConvertingAction>();
        // 多くのキーは Shift を押していても同じ動作をする
        void AddTyping(int vk, TypingAction action)
        {
            typing[new(vk, ShortcutModifiers.None)] = action;
            typing[new(vk, ShortcutModifiers.Shift)] = action;
        }
        void AddConverting(int vk, ConvertingAction action)
        {
            converting[new(vk, ShortcutModifiers.None)] = action;
            converting[new(vk, ShortcutModifiers.Shift)] = action;
        }

        var asTyped = settings.AlphanumericKeyStartsAsTyped;
        var halfWidthAlphanumeric = new FormAction.Alphanumeric(DisplayMode.HalfWidthAlphanumeric, asTyped);
        (int Vk, DisplayMode Mode, FormAction Form)[] functionKeys =
        [
            (VirtualKeys.F6, DisplayMode.Hiragana, new FormAction.Form(DisplayMode.Hiragana)),
            (VirtualKeys.F7, DisplayMode.Katakana, new FormAction.Form(DisplayMode.Katakana)),
            (VirtualKeys.F8, DisplayMode.HalfWidthKatakana, new FormAction.Form(DisplayMode.HalfWidthKatakana)),
            (VirtualKeys.F9, DisplayMode.FullWidthAlphanumeric, new FormAction.Alphanumeric(DisplayMode.FullWidthAlphanumeric, asTyped)),
            (VirtualKeys.F10, DisplayMode.HalfWidthAlphanumeric, halfWidthAlphanumeric),
        ];
        foreach (var (vk, _, form) in functionKeys) AddTyping(vk, new TypingAction.Form(form));
        foreach (var vk in new[] { VirtualKeys.OemAuto, VirtualKeys.OemEnlw, VirtualKeys.Kanji }) AddTyping(vk, new TypingAction.Form(new FormAction.ToggleJapaneseForm()));
        // 設定「入力中のキーの役割を分ける」: 無変換は今までの入力を英字にし (F10 と同じ。続けて押すと大文字・小文字も切り替わる)、ひらがな / カタカナ キーはひらがな ⇔ カタカナ。
        // 無変換でかなを循環させる設定でも、保護区間 (メンション・URL・パス) では英字にする
        FormAction? nonConvert = settings.SeparateKeyRoles ? halfWidthAlphanumeric : null;
        if (settings.NonConvertCyclesKana) nonConvert = new FormAction.CycleKana(nonConvert);
        if (nonConvert is not null) AddTyping(VirtualKeys.NonConvert, new TypingAction.Form(nonConvert));
        if (settings.SeparateKeyRoles) AddTyping(VirtualKeys.Kana, new TypingAction.Form(new FormAction.ToggleHiraganaKatakana()));

        typing[new(VirtualKeys.Space, ShortcutModifiers.None)] = settings.SeparateKeyRoles ? new TypingAction.Convert() : new TypingAction.ConvertOrCommitEnglish();
        typing[new(VirtualKeys.Space, ShortcutModifiers.Shift)] = new TypingAction.ConvertAsJapanese();
        AddTyping(VirtualKeys.Return, new TypingAction.Commit());
        typing[new(VirtualKeys.Tab, ShortcutModifiers.None)] = new TypingAction.Assist(+1, settings.TabConversion);
        typing[new(VirtualKeys.Tab, ShortcutModifiers.Shift)] = new TypingAction.Assist(-1, false);
        AddTyping(VirtualKeys.Escape, settings.EscStepsBack ? new TypingAction.StepBack() : new TypingAction.Cancel());
        AddTyping(VirtualKeys.Back, new TypingAction.DeleteBackward());
        AddTyping(VirtualKeys.Delete, new TypingAction.DeleteForward());
        AddTyping(VirtualKeys.Convert, new TypingAction.ConvertAsRomaji());
        foreach (var cursor in Enum.GetValues<CursorKey>())
        {
            typing[new((int)cursor, ShortcutModifiers.None)] = new TypingAction.Cursor(cursor, false);
            typing[new((int)cursor, ShortcutModifiers.Shift)] = new TypingAction.Cursor(cursor, true);
        }
        // Ctrl+← → は変換をやめて読みの途中を直す。Shift 付きでも同じ (確定してアプリの範囲選択にしない)
        foreach (var cursor in new[] { CursorKey.Left, CursorKey.Right })
        {
            typing[new((int)cursor, ShortcutModifiers.Control)] = new TypingAction.EditReading(cursor);
            typing[new((int)cursor, ShortcutModifiers.Control | ShortcutModifiers.Shift)] = new TypingAction.EditReading(cursor);
        }

        // Shift+Space: 前の候補へ (Microsoft IME と同じ。Mac でも Shift を押したまま Space で戻れるように: issue #140)
        converting[new(VirtualKeys.Space, ShortcutModifiers.None)] = new ConvertingAction.NextCandidate();
        converting[new(VirtualKeys.Space, ShortcutModifiers.Shift)] = new ConvertingAction.PreviousCandidate();
        AddConverting(VirtualKeys.Convert, new ConvertingAction.NextCandidate());
        AddConverting(VirtualKeys.Up, new ConvertingAction.PreviousCandidate());
        // 候補の一覧のページ送り (Microsoft IME と同じ。アプリに通すと確定してしまっていた: issue #1016)
        AddConverting(VirtualKeys.PageDown, new ConvertingAction.NextPage());
        AddConverting(VirtualKeys.PageUp, new ConvertingAction.PreviousPage());
        // 設定「ATOK の変換キー」: ← → で文節の区切りを変え、Shift + ← → で文節を移る。↓ で選んだ文節までを確定し、残りの文節の変換を続ける (↓ を続けて押すと、文節ずつ確定できる)
        var atok = settings.AtokConversionKeys;
        converting[new(VirtualKeys.Left, atok ? ShortcutModifiers.Shift : ShortcutModifiers.None)] = new ConvertingAction.PreviousClause();
        converting[new(VirtualKeys.Right, atok ? ShortcutModifiers.Shift : ShortcutModifiers.None)] = new ConvertingAction.NextClause();
        converting[new(VirtualKeys.Left, atok ? ShortcutModifiers.None : ShortcutModifiers.Shift)] = new ConvertingAction.ShrinkClause();
        converting[new(VirtualKeys.Right, atok ? ShortcutModifiers.None : ShortcutModifiers.Shift)] = new ConvertingAction.ExtendClause();
        AddConverting(VirtualKeys.Down, atok ? new ConvertingAction.CommitThroughClause(KeepConverting: true) : new ConvertingAction.NextCandidate());
        converting[new(VirtualKeys.Return, ShortcutModifiers.None)] = new ConvertingAction.Commit();
        converting[new(VirtualKeys.Return, ShortcutModifiers.Shift)] = settings.PartialCommit ? new ConvertingAction.CommitThroughClause(KeepConverting: false) : new ConvertingAction.Commit();
        // 変換中の F6〜F10 (と同じ働きの Ctrl+U/I/O/P など) は、文節の区切りを動かした後は、設定によらず選んだ文節だけに効かせる。
        // 区切りは利用者が手で決めたもので、入力全体の形にすると消える (後から届いた変換エンジンの答えで作り直さないのと同じ: ConversionEdits.Resized)
        foreach (var (vk, mode, _) in functionKeys) AddConverting(vk, new ConvertingAction.ClauseForm(mode, settings.FunctionKeysAffectSelectedClause));
        converting[new(VirtualKeys.Tab, ShortcutModifiers.None)] = new ConvertingAction.TabInConversion(+1);
        converting[new(VirtualKeys.Tab, ShortcutModifiers.Shift)] = new ConvertingAction.TabInConversion(-1);
        AddConverting(VirtualKeys.Back, new ConvertingAction.BackToTyping());
        AddConverting(VirtualKeys.Escape, settings.EscRevertsSelectedClause ? new ConvertingAction.RevertClauseToKana() : new ConvertingAction.BackToTyping());

        AddControlKeys(settings, typing, converting);
        return new(typing, converting,
            settings.ContinueAfterConversion ? new TypedAction.KeepTyping() : new TypedAction.CommitAndType(),
            settings.NumberKeysSelectCandidates ? new DigitsAction.SelectCandidate() : null)
        { Source = settings };
    }

    /// <summary>
    /// 入力中の Ctrl + キーの行。ほかのキーと同じ働きの Ctrl + 英字は、そのキーの行 (Shift と一緒なら Shift + そのキーの行) を写す。
    /// 割り当ては、変換中の ATOK 風の Ctrl+K/L、設定「Control キーの割り当て」(issue #63・#209)、macOS 風 (issue #643)、組み込みの順に先のものを使う。
    /// </summary>
    private static void AddControlKeys(KeySettings settings, Dictionary<Chord, TypingAction> typing, Dictionary<Chord, ConvertingAction> converting)
    {
        var bound = ControlKeyBindingParser.Parse(settings.ControlKeyBindings);
        var mac = settings.ControlKeys == ControlKeyLayout.Mac;
        var keys = new[] { SemicolonOrColon }.Concat(Enumerable.Range('A', 26)).ToList();
        foreach (var vk in keys)
        {
            var target = bound.TryGetValue(vk, out var b) ? b switch
            {
                ControlKeyTarget.Key key => new ControlTarget.Key(key.Vk),
                ControlKeyTarget.HalfWidth => new ControlTarget.HalfWidth(),
                _ => throw new InvalidOperationException($"不明な ControlKeyTarget: {b}"),
            } : (mac ? MacControlShortcut(vk) : null) ?? BuiltInControlShortcut(vk);
            if (target is null) continue;
            foreach (var shift in new[] { ShortcutModifiers.None, ShortcutModifiers.Shift })
            {
                var chord = new Chord(vk, ShortcutModifiers.Control | shift);
                switch (target)
                {
                    case ControlTarget.Key(var to):
                        if (typing.TryGetValue(new(to, shift), out var typingAction)) typing[chord] = typingAction;
                        if (converting.TryGetValue(new(to, shift), out var convertingAction)) converting[chord] = convertingAction;
                        break;
                    case ControlTarget.HalfWidth:
                        typing[chord] = new TypingAction.Form(new FormAction.HalfWidth(settings.AlphanumericKeyStartsAsTyped));
                        converting[chord] = new ConvertingAction.ClauseHalfWidth(settings.FunctionKeysAffectSelectedClause);
                        break;
                    case ControlTarget.Resize(var extend):
                        typing[chord] = new TypingAction.Nothing();
                        converting[chord] = extend ? new ConvertingAction.ExtendClause() : new ConvertingAction.ShrinkClause();
                        break;
                    default:
                        throw new InvalidOperationException($"不明な ControlTarget: {target}");
                }
            }
        }
        // 設定「Control キーの割り当て」が ATOK 風: Ctrl + K / L で文節の長さを変える。変換中だけ (Shift + ← → と同じ。issue #599)
        if (settings.ControlKeys == ControlKeyLayout.Atok)
        {
            foreach (var shift in new[] { ShortcutModifiers.None, ShortcutModifiers.Shift })
            {
                converting[new('K', ShortcutModifiers.Control | shift)] = new ConvertingAction.ShrinkClause();
                converting[new('L', ShortcutModifiers.Control | shift)] = new ConvertingAction.ExtendClause();
            }
        }
        // 変換中の Ctrl+Enter (送信のショートカット) は確定だけを行う。キーはアプリへ渡さない。
        // 渡すと、アプリが確定を反映する前に送信してしまい、確定した文字が欠けた内容が送られる
        // (X のリプライで「田所工事」と「田所工事だよ」が二重に投稿された)。日本語 IME の通例どおり、
        // 変換中の Enter は確定、送信は次の Enter にする。
        foreach (var shift in new[] { ShortcutModifiers.None, ShortcutModifiers.Shift })
        {
            typing[new(VirtualKeys.Return, ShortcutModifiers.Control | shift)] = new TypingAction.CommitTyped();
            converting[new(VirtualKeys.Return, ShortcutModifiers.Control | shift)] = new ConvertingAction.Commit();
        }
    }

    /// <summary>Ctrl + キーの働き: ほかのキーと同じ・表示がかなだけなら半角カタカナで、それ以外は半角英数・変換中なら文節の長さを変える (入力中は何もしない)。</summary>
    private abstract record ControlTarget
    {
        private ControlTarget() { }

        public sealed record Key(int Vk) : ControlTarget;

        public sealed record HalfWidth : ControlTarget;

        public sealed record Resize(bool Extend) : ControlTarget;
    }

    /// <summary>
    /// 設定「Control キーの割り当て」が macOS 風のときの割り当て。J K L = ひらがな / カタカナ / 全角英字、; : = 半角英字、H D = 1 文字消す、
    /// N P = 次 / 前の候補、B F A E = カーソル移動、O I = 文節を伸ばす / 縮める。
    /// </summary>
    private static ControlTarget? MacControlShortcut(int vk) => vk switch
    {
        SemicolonOrColon => new ControlTarget.Key(VirtualKeys.F10),
        'J' => new ControlTarget.Key(VirtualKeys.F6),
        'K' => new ControlTarget.Key(VirtualKeys.F7),
        'L' => new ControlTarget.Key(VirtualKeys.F9),
        'H' => new ControlTarget.Key(VirtualKeys.Back),
        'D' => new ControlTarget.Key(VirtualKeys.Delete),
        'N' => new ControlTarget.Key(VirtualKeys.Down),
        'P' => new ControlTarget.Key(VirtualKeys.Up),
        'B' => new ControlTarget.Key(VirtualKeys.Left),
        'F' => new ControlTarget.Key(VirtualKeys.Right),
        'A' => new ControlTarget.Key(VirtualKeys.Home),
        'E' => new ControlTarget.Key(VirtualKeys.End),
        'O' => new ControlTarget.Resize(true),
        'I' => new ControlTarget.Resize(false),
        _ => null,
    };

    /// <summary>入力中の Ctrl+英字で、ほかのキーと同じ働きをするもの (U ひらがな / I カタカナ / O 半角英数 / P 全角英数。ATOK と同じ割り当て)。</summary>
    private static ControlTarget.Key? BuiltInControlShortcut(int vk) => vk switch
    {
        'U' => new ControlTarget.Key(VirtualKeys.F6),
        'I' => new ControlTarget.Key(VirtualKeys.F7),
        'O' => new ControlTarget.Key(VirtualKeys.F10),
        'P' => new ControlTarget.Key(VirtualKeys.F9),
        // Ctrl+H は BackSpace (Microsoft IME と同じ。ホームポジションのまま消せる: issue #150)
        'H' => new ControlTarget.Key(VirtualKeys.Back),
        _ => null,
    };
}
