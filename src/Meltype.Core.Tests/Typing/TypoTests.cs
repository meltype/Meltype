// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Input;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>打ち間違いの直し (<see cref="Conversion.TypoFixes"/>)。</summary>
public static class TypoTests
{
    [Fact]
    public static void Typo_IsShownAsItIsCommitted()
    {
        // 見えていない直しを Enter で入れない (#677)
        foreach (var keys in new[] { "oneagishimasu", "sumimasne", "kyouhaiitenkidseune", "yoroshikuoneagishimasu" })
        {
            for (var length = 1; length <= keys.Length; length++)
            {
                if (keys[length - 1] is not ('a' or 'i' or 'u' or 'e' or 'o')) continue;
                var k = new Keyboard();
                k.Type(keys[..length]);
                var shown = k.Showing;
                k.Type("\n");
                Assert.Equal(shown, k.Host.Document, keys[..length]);
            }
        }
    }

    [Fact]
    public static void Typo_BackspaceDeletesTypedLetters()
    {
        var k = new Keyboard();
        k.Type("oneagishimasu");
        Assert.Equal("おねがいします", k.Showing);
        for (var i = 0; i < 5; i++) k.Press(VirtualKeys.Back);
        Assert.Equal("おね", k.Showing, "打ち間違えた所まで消したら、打ったまま");
        k.Type("gaishimasu\n");
        Assert.Equal("おねがいします", k.Host.Document);
    }

    [Fact]
    public static void Typo_AlphanumericFormShowsTypedLetters()
    {
        var k = new Keyboard();
        k.Type("oneagishimasu");
        k.Press(VirtualKeys.F6);
        Assert.Equal("おねがいします", k.Showing, "かなの形は、見えていた読みのまま");
        k.Press(VirtualKeys.F10);
        Assert.Equal("oneagishimasu", k.Showing, "英字の形は、打ったまま");
    }

    [Fact]
    public static void Typo_AsTypedIsACandidateAndIsLearned()
    {
        var history = new ConversionHistory(null);
        var k = new Keyboard(converter: ConverterCalls.Engine(), history: history);
        k.Type("oneagishimasu ");
        Assert.Equal("お願いします", k.Showing);
        for (var i = 0; i < 20 && !k.Showing!.Contains("agi", StringComparison.Ordinal); i++) k.Press(VirtualKeys.Space);
        Assert.True(k.Showing!.Contains("agi", StringComparison.Ordinal), $"打ったままの文も候補に出す: {string.Join("・", k.Host.View!.Candidates)}");
        k.Type("\n");
        k.Type("oneagishimasu");
        Assert.Equal("おねagiします", k.Showing, "打ったままを選んだ打ち方は、次から直さない");
    }

    [Fact]
    public static void Typo_IsLeftAloneWhereLettersMeanThemselves()
    {
        foreach (var keys in new[] { "@oneagishimasu", "https://example.com/oneagishimasu", "user_oneagishimasu" })
        {
            var k = new Keyboard();
            // 既定の OFF では、@ の後ろのローマ字も日本語にする
            k.Settings.EnglishMentions = true;
            k.Type(keys + "\n");
            Assert.Equal(keys, k.Host.Document.TrimEnd('\n'));
        }
    }

    [Fact]
    public static void Typo_SettingOffLeavesAsTyped()
    {
        var k = new Keyboard();
        k.Settings.CorrectTypos = false;
        k.Type("oneagishimasu\n");
        Assert.Equal("おねagiします", k.Host.Document);
    }

    [Fact]
    public static void Typo_FixedBeforeConversionStaysFixed()
    {
        var k = new Keyboard(converter: ConverterCalls.Engine());
        k.Type("oneagishimasu ");
        k.Press(VirtualKeys.Escape);
        k.Type("kyuohaiitenkidesune");
        Assert.Equal("おねがいしますきょうはいいてんきですね", k.Showing, "続けて打った所を直しても、前に直した所は直したまま");
    }

    [Fact]
    public static void Typo_BackspaceAfterConversionDeletesFromWhatIsShown()
    {
        var k = new Keyboard(converter: ConverterCalls.Engine());
        k.Type("oneagishimasu ");
        k.Press(VirtualKeys.Escape);
        k.Press(VirtualKeys.Back);
        Assert.Equal("おねがいしま", k.Showing);
        k.Type("su\n");
        Assert.Equal("おねがいします", k.Host.Document);
    }

    [Fact]
    public static void Typo_TypedKeysShowWhatWasTyped()
    {
        var k = new Keyboard(typedKeys: Config.TypedKeysStyle.Keys);
        k.Type("oneagishimasu");
        Assert.Equal("おねがいします", k.Showing);
        Assert.Equal("oneagishimasu", k.Host.View!.Typed);
    }
}
