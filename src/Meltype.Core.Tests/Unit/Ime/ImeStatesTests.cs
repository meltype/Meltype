// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>フロントに返す状態 (<see cref="ImeStates"/>) が受け取らせるキー。</summary>
public static class ImeStatesTests
{
    private static readonly ImeShortcut ShiftSpace = new(VirtualKeys.Space, (int)ShortcutModifiers.Shift);

    [Fact]
    public static void Capture_ReceivesEachKeyOnce()
    {
        // 入力モードの切り替えキーが重なっても (設定の読み込みで外れるものも)、受け取るキーは 1 つずつ
        var settings = new Settings
        {
            SpaceWidth = SpaceWidth.FullWidth,
            ToggleShortcuts = [new() { Key = ToggleShortcut.Hankaku }, new() { Key = ToggleShortcut.Hankaku }, new() { Key = VirtualKeys.Space }],
        };
        var capture = ImeStates.Capture(active: true, direct: false, japanese: true, settings, [VirtualKeys.Kanji, VirtualKeys.Convert]);
        Assert.Equal(capture.Shortcuts.Count, capture.Shortcuts.Distinct().Count());
        ImeShortcut[] control =
        [
            new(VirtualKeys.Kanji, (int)ShortcutModifiers.Control), new(VirtualKeys.Convert, (int)ShortcutModifiers.Control),
        ];
        Assert.Equal(control, capture.CtrlKeysWhileComposing);
        Assert.Contains(ShiftSpace, capture.Shortcuts);
        Assert.Contains(new ImeShortcut(VirtualKeys.Space, 0), capture.Shortcuts);
    }

    [Fact]
    public static void Capture_KeepsShiftSpaceOnlyInJapanese()
    {
        var settings = new Settings();
        Assert.DoesNotContain(ShiftSpace, ImeStates.Capture(active: true, direct: false, japanese: false, settings, []).Shortcuts);
        Assert.DoesNotContain(new ImeShortcut(VirtualKeys.Space, 0), ImeStates.Capture(active: true, direct: false, japanese: true, settings, []).Shortcuts);
        Assert.Contains(ShiftSpace, ImeStates.Capture(active: true, direct: false, japanese: true, settings, []).Shortcuts);
    }

    [Fact]
    public static void Capture_IsEmptyWhenNotActive()
    {
        var capture = ImeStates.Capture(active: false, direct: false, japanese: true, new Settings(), []);
        Assert.Empty(capture.Shortcuts);
        Assert.False(capture.PrintableAscii);
    }

    [Fact]
    public static void CaptureMemo_KeepsTheSameCaptureAndFollowsTheConditions()
    {
        // キーごとに同じ値を返す (作り直さない)。条件が変わったら作り直す
        var memo = new CaptureMemo();
        var settings = new Settings();
        var first = memo.For(active: true, direct: false, japanese: true, settings, []);
        Assert.Same(first, memo.For(active: true, direct: false, japanese: true, settings, []));
        Assert.NotSame(first, memo.For(active: true, direct: true, japanese: true, settings, []));
        Assert.NotSame(first, memo.For(active: true, direct: false, japanese: false, settings, []));
        Assert.NotSame(first, memo.For(active: true, direct: false, japanese: true, settings, [VirtualKeys.Kanji]));
        Assert.NotSame(first, memo.For(active: true, direct: false, japanese: true, new Settings(), []));
        // 設定は書き換えられるので、同じインスタンスでも値が変わったら作り直す
        settings.SpaceWidth = SpaceWidth.FullWidth;
        Assert.NotSame(first, memo.For(active: true, direct: false, japanese: true, settings, []));
    }
}
