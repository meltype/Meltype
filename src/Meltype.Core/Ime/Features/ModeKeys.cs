// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;

namespace Meltype.Ime.Features;

/// <summary>
/// 入力モードを切り替えるキー。キーの意味は、どの OS のフロントでもここで決める。
///   設定「入力モード切り替えキー」: 日本語 ⇔ 英数。入力中は変換ボックスの英字表示の切り替え、変換中は変換ボックスのキー (Shift+Space は「前の候補へ」)
///   半角/全角 (切り替えキーに無いとき): 何もしない (アプリに通すと PowerShell (PSReadLine) が @ として入れる)
///   英数: 英数にする (変換中なら確定してから)
///   かな (ひらがな/カタカナ): 日本語にする
///   変換・無変換: 変換していないときに日本語 / 英数にする。日本語で文字を選んでいれば、変換は選んだ文字の再変換
///   かな・変換・無変換は、設定「入力中のキーの役割を分ける」が ON で変換中なら、変換ボックスで使う
/// 日本語 ⇔ 英数の切り替えは、表示しているモードを入れ替える。コードの行 (英数のまま通る所) で日本語にすると、その行を日本語にする (<see cref="SessionCore.Switch"/>)。
/// </summary>
internal sealed class ModeKeys : StatelessMiddleware<Turn>
{
    public override TurnOutput Handle(Turn turn, Next<Turn> next) =>
        turn.Active && turn.Key is { } key && HandleKey(turn.Core, key, turn.Field) is { } handled ? handled : next(turn);

    /// <summary>入力モードを切り替えるキーとロックのキー。処理したら結果、ほかのキーなら null。</summary>
    private static TurnOutput? HandleKey(SessionCore core, PressedKey key, ImeField? field)
    {
        var (settings, vk) = (core.Settings, key.Vk);
        var modifiers = InputModes.Modifiers(key);
        var plain = modifiers == ShortcutModifiers.None;
        if (plain && vk is VirtualKeys.ImeOn or VirtualKeys.ImeOff)
        {
            var japanese = vk == VirtualKeys.ImeOn;
            return key.Repeat || japanese && core.ShowsJapanese() ? core.ConsumeKey() : core.Switch(japanese, toggle: false);
        }
        var toggle = MatchesToggleShortcut(settings.EffectiveToggleShortcuts, vk, modifiers);
        // 押しっぱなしで、入力モードを何度も切り替えない
        if (key.Repeat && (toggle || plain && vk is ToggleShortcut.Hankaku or VirtualKeys.OemAttn or VirtualKeys.Kana)) return core.ConsumeKey();
        // 変換中の切り替えキーは、変換ボックスのキーとして下で処理する
        if (toggle && ToggleKey(core) is { } toggled) return toggled;
        // ロックのキーは文字を入れないので、打ちかけに触らずにアプリに通す (切り替えキーに登録したものは、上で切り替えに使った)
        if (InputModes.IsLockKey(vk)) return core.PassThrough();
        if (vk == ToggleShortcut.Hankaku && !key.Ctrl && !key.Alt && !core.IsComposing) return core.ConsumeKey();
        if (vk == VirtualKeys.OemAttn && plain) return core.Switch(false, toggle: false);
        return vk is VirtualKeys.Kana or VirtualKeys.Convert or VirtualKeys.NonConvert && plain ? RoleKey(core, key, vk, field) : null;
    }

    private static bool MatchesToggleShortcut(IReadOnlyList<ToggleShortcut> shortcuts, int vk, ShortcutModifiers modifiers)
    {
        for (var i = 0; i < shortcuts.Count; i++)
            if (shortcuts[i].Matches(vk, modifiers)) return true;
        return false;
    }

    /// <summary>設定「入力モード切り替えキー」。入力中は変換ボックスの英字表示の切り替え。変換中は変換ボックスのキーとして使う (Shift+Space は「前の候補へ」)。</summary>
    private static TurnOutput? ToggleKey(SessionCore core)
    {
        if (!core.IsComposing) return core.Switch(!core.ShowsJapanese(), toggle: true);
        if (!core.IsConverting) return core.ComposeKey(PressedKey.CommandKey(VirtualKeys.Kanji));
        return null;
    }

    /// <summary>かな・変換・無変換。変換ボックスで使わなければ (<see cref="SessionCore.HandleRoleKey"/>)、日本語 / 英数にする。</summary>
    private static TurnOutput? RoleKey(SessionCore core, PressedKey key, int vk, ImeField? field)
    {
        if (core.HandleRoleKey(vk) is { } role) return role;
        // 入力中の無変換は、英数キーと同じく確定してから英数にする。入力中の変換・かなは変換ボックスのキー
        var switches = core.IsComposing ? vk == VirtualKeys.NonConvert
            : !(vk == VirtualKeys.Convert && core.ShowsJapanese() && field?.Selection is { Length: > 0 });
        if (!switches) return null;
        return key.Repeat ? core.ConsumeKey() : core.Switch(vk != VirtualKeys.NonConvert, toggle: false);
    }
}
