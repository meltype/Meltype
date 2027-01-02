// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using Meltype.Config;
using Meltype.Input;

namespace Meltype.Ime;

/// <summary>フロントに返す状態 (受け取るキー・入力モードの表示)。</summary>
internal static class ImeStates
{
    /// <summary>入力モードを表示する時間。</summary>
    internal const int ModeIndicatorMs = 1200;

    /// <summary>入力の本体を作る前 (まだ打っていない入力欄) の状態。</summary>
    /// <param name="entered">入力欄に入ったことを知らせる (<see cref="AnnouncesFocus"/>。設定によっては入力モードを表示する)。</param>
    public static ImeState InitialState(bool active, bool open, Settings settings, ImeField? field, bool entered, long rev)
    {
        var game = ImeFields.IsGame(field);
        // ゲームのチャット欄は、OS の IME が閉じていても日本語で始める (GameChat と同じ)
        open = ImeFields.IsGameChat(field) || open && !game;
        // 最初のキーを打つ前でも、コードの行では IME を開いたまま英数を表示する (#1674)。
        // 数式欄も開いたまま英数を表示する (最初のキーで FormulaFields が英数にし、出たら日本語に戻すので、OS の IME は閉じない)
        var japanese = active && open && !ImeFields.IsFormula(field) && (field is null || !CodeLines.StartsInCode(field, settings));
        return new()
        {
            HandlesInput = active,
            ImeOpen = open,
            LanguageMode = japanese ? ImeLanguageMode.Japanese : ImeLanguageMode.Alphanumeric,
            ModeIndicatorMs = active && entered && settings.EffectiveModeIndicator == ModeIndicatorTiming.OnSwitchAndFocus ? ModeIndicatorMs : 0,
            Capture = Capture(active, !open, japanese, settings, []),
            Revision = rev,
        };
    }

    internal static ImeCapture Capture(bool active, bool direct, bool japanese, Settings settings, ImmutableArray<int> composingControlKeys)
    {
        if (!active) return new ImeCapture();
        // 修飾キー単独の割り当ては使えない (設定の読み込みで外す)。左右の Alt の単独押しは AltKeys
        // 作る数が少ないので、Distinct の集合を作らずに、入れる前に重なりを見る (打った順は変えない)
        var keys = new List<ImeShortcut>();
        foreach (var shortcut in settings.EffectiveToggleShortcuts)
            if (!ToggleShortcut.IsModifier(shortcut.Key)) Add(new ImeShortcut(shortcut.Key, (int)shortcut.Modifiers));
        foreach (var key in InputModes.ModeKeys) Add(new ImeShortcut(key, 0));
        // 使わない Shift+Space を受け取ると、TSF では送り直しも PreserveKey で受け取り、アプリに届かない (#1883)。
        // 英数でも、コードの行でも、全角スペースにしないので受け取らない
        if (japanese)
        {
            Add(new ImeShortcut(VirtualKeys.Space, (int)ShortcutModifiers.Shift));
            if (settings.SpaceWidth == SpaceWidth.FullWidth) Add(new ImeShortcut(VirtualKeys.Space, 0));
        }
        var ctrlKeys = new List<ImeShortcut>(composingControlKeys.Length);
        foreach (var key in composingControlKeys) ctrlKeys.Add(new ImeShortcut(key, (int)ShortcutModifiers.Control));
        return new ImeCapture
        {
            PrintableAscii = !direct,
            LayoutKeys = japanese ? KeyLayer.WindowsScans(KeyLayout.Of(settings.InputLayout)) : [],
            Shortcuts = keys,
            CtrlKeysWhileComposing = ctrlKeys,
            AltKeys = settings.AltKeysSwitchKeyboard,
        };

        void Add(ImeShortcut key)
        {
            if (!keys.Contains(key)) keys.Add(key);
        }
    }
}
