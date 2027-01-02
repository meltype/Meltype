// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Detection;

namespace Meltype.Tests;

/// <summary>空白で区切って書く名前の続きの語 (<see cref="SpacedNames"/>)。</summary>
public static class SpacedNamesTests
{
    private static readonly SpacedNames Names = new(["Google Chrome", "Visual Studio", "Visual Studio Code"]);

    [Theory]
    [InlineData("Google ", "chrome", "Chrome")]
    [InlineData("今日はGoogle ", "chrome", "Chrome")]
    [InlineData("I use Visual Studio ", "code", "Code")]
    [InlineData("(Visual ", "studio", "Studio")]
    [InlineData("Google", "chrome", null)] // 空白がまだ無い
    [InlineData("google ", "chrome", null)] // 小文字で確定した名前
    [InlineData("MyGoogle ", "chrome", null)] // 語の途中
    [InlineData("a long sentence with MyGoogle ", "chrome", null)]
    [InlineData("Studio ", "code", null)] // 名前の途中から
    [InlineData("Google ", "code", null)]
    [InlineData("", "chrome", null)]
    public static void Continued_SpellsTheNextWordOfAName(string before, string word, string? expected) => Assert.Equal(expected, Names.Continued(before, word));
}
