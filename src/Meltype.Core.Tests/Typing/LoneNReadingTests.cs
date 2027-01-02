// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>
/// ん の読み (LanguageSegments.Kana)。単位の区切りが打った文字の区切りと合っていても、n を 1 つで ん にした所
/// (次の n・y と合わせて読める所) が違えば読み直す。同じ読みになることを、打った表示で確かめる。
/// </summary>
public static class LoneNReadingTests
{
    [Fact]
    public static void LoneN_IsReadAsNn_WhenTheNextKeyCanJoin()
    {
        var expected = new Dictionary<string, string>
        {
            // 1 つで ん にした n が無い
            ["konnichiha"] = "こんにちは",
            ["kinnniku"] = "きんにく",
            ["shinbun"] = "しんぶん",
            // n を 3 つ並べた所 (ん + な 行) と、n + n の所
            ["konnnichiha"] = "こんにちは",
            ["hanni"] = "はんい",
            ["onnna"] = "おんな",
        };
        foreach (var (typed, kana) in expected)
        {
            var k = new Keyboard();
            k.Type(typed);
            Assert.Equal(kana, k.Showing, $"「{typed}」");
        }
    }
}
