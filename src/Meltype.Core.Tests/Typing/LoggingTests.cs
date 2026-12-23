// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion.Engines;
using Meltype.Conversion.Utility;
using Meltype.Conversion;
using Meltype.Detection;
using Meltype.Diagnostics;
using Meltype.Dictionary;
using Meltype.Ime;
using Meltype.Input;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Notation;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>打鍵と確定のログ。</summary>
public static class LoggingTests
{

    // #1644
    [Fact]
    public static void CommitLogsSegmentReason()
    {
        // 確定のたびに、区切りの重みと次点をログに残す。既定では打った文字を出さず、区間の言語と文字数だけ
        foreach (var withText in new[] { false, true })
        {
            var keyboard = new Keyboard();
            keyboard.Settings.LogTypedText = withText;
            var entry = Meltype.Diagnostics.Log.Capture(() => keyboard.Type("kyouhagoogle\n"))
                .Last(e => e.Level == Meltype.Diagnostics.LogLevel.Decision && e.Message.StartsWith("確定:", StringComparison.Ordinal)).Message;
            Assert.True(entry.Contains("区切り ") && entry.Contains("次点 "), "区切りと次点: " + entry);
            Assert.Equal(withText, entry.Contains("google"), "打った文字は設定どおり: " + entry);
            if (!withText) Assert.True(entry.Contains("EN(6)"), "文字の代わりに文字数: " + entry);
        }

        // 保護区間を含む入力も、保護区間以外の区切りの重みを出す
        var text = new Conversion.CompositionTextState();
        var env = TestSupport.Env(Detection.CompositionDetector.CreateDefault());
        foreach (var c in "@kuraido kyouha") text = text.Append(c);
        var mention = TypedText.Of(text, env).ExplainSegments();
        Assert.True(mention.Contains("保護区間") && mention.Contains("区切り "), "保護区間と、ほかの区間の区切り: " + mention);
    }
}
