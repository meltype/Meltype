// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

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
        var code = field is not null && CodeLines.StartsInCode(field, settings);
        var japanese = active && open && (!code || CodeLines.EndsInJapanese(field?.Before, settings));
        return new()
        {
            HandlesInput = active,
            ImeOpen = open,
            LanguageMode = japanese ? ImeLanguageMode.Japanese : ImeLanguageMode.Alphanumeric,
            ModeIndicatorMs = active && entered && settings.EffectiveModeIndicator == ModeIndicatorTiming.OnSwitchAndFocus ? ModeIndicatorMs : 0,
            Capture = Capture(active, !open, japanese && !code, settings, []),
            Revision = rev,
        };
    }

    internal static ImeCapture Capture(bool active, bool direct, bool japanese, Settings settings, IEnumerable<int> composingControlKeys)
    {
        if (!active) return new ImeCapture();
        // 修飾キー単独の割り当ては使えない (設定の読み込みで外す)。左右の Alt の単独押しは AltKeys
        var keys = settings.EffectiveToggleShortcuts.Where(shortcut => !ToggleShortcut.IsModifier(shortcut.Key))
            .Select(shortcut => new ImeShortcut(shortcut.Key, (int)shortcut.Modifiers))
            .Concat(InputModes.ModeKeys.Select(key => new ImeShortcut(key, 0)))
            .ToList();
        // 使わない Shift+Space を受け取ると、TSF では送り直しも PreserveKey で受け取り、アプリに届かない (#1883)。
        // 英数でも、コードの行でも、全角スペースにしないので受け取らない
        if (japanese)
        {
            keys.Add(new ImeShortcut(VirtualKeys.Space, (int)ShortcutModifiers.Shift));
            if (settings.SpaceWidth == SpaceWidth.FullWidth) keys.Add(new ImeShortcut(VirtualKeys.Space, 0));
        }
        return new ImeCapture
        {
            PrintableAscii = !direct,
            LayoutKeys = japanese ? KeyLayer.WindowsScans(KeyLayout.Of(settings.InputLayout)) : [],
            Shortcuts = keys.Distinct().ToList(),
            CtrlKeysWhileComposing = composingControlKeys.Select(key => new ImeShortcut(key, (int)ShortcutModifiers.Control)).ToList(),
            AltKeys = settings.AltKeysSwitchKeyboard,
        };
    }
}
