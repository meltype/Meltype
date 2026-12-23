// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Config;
using Meltype.Ime;

namespace Meltype.Tests;

/// <summary>変換中の文字をチャットのアプリの入力欄にも入れておく (<see cref="CompositionPreview"/>)。</summary>
public static class CompositionPreviewTests
{
    private static string Preview(string app, string composing, Settings? settings = null, string? windowClass = null) =>
        CompositionPreview.For(settings ?? new Settings(), new ImeField { App = app, WindowClass = windowClass }, composing);

    [Theory]
    [InlineData("Discord.exe")]
    [InlineData("discord.exe")]
    [InlineData("Signal.exe")]
    [InlineData("VRChat.exe")]
    public static void ChatApps_ShowTheWholeComposition(string app) => Assert.Equal("今日はVRChatで、遊ぶk", Preview(app, "今日はVRChatで、遊ぶk"));

    [Theory]
    [InlineData("chrome.exe")]
    [InlineData("Code.exe")]
    [InlineData("notepad.exe")]
    public static void OtherApps_ReceiveNothingBeforeCommit(string app) => Assert.Equal("", Preview(app, "今日は"));

    [Fact]
    public static void AppsThatNeedPaste_ReceiveNothingBeforeCommit()
    {
        var settings = new Settings { AppRules = [new AppRule { Process = "Discord.exe", Commit = CommitMethod.Paste }] };
        Assert.Equal("", Preview("Discord.exe", "今日は", settings));
    }

    [Theory]
    [InlineData("いいね:smile:", "いいね")] // アプリが絵文字に変える
    [InlineData("@田中さん", "")] // メンションの一覧が開く
    [InlineData("やった🎉ね", "やった")] // サロゲートペア
    [InlineData("か\u3099き", "")] // 結合文字の濁点
    [InlineData("一行目\n二行目", "一行目")] // 改行を送ると送信される
    public static void StopsBeforeCharactersOneBackspaceMayNotErase(string composing, string expected) =>
        Assert.Equal(expected, Preview("Discord.exe", composing));

    [Fact]
    public static void Changes_KeepTheFieldEqualToTheComposition()
    {
        const string existing = "前の文。";
        var field = existing;
        var shown = "";
        // 打つ → 変換する → 別の候補にする → 取り消す
        foreach (var next in new[] { "k", "きょ", "きょうは", "今日は", "京は", "京は", "" })
        {
            var (backspaces, text) = CompositionPreview.Change(shown, next);
            field = field[..^backspaces] + text;
            shown = next;
            Assert.Equal(existing + next, field);
        }
    }

    [Fact]
    public static void CommittingWhatIsShown_SendsNothing() => Assert.Equal((0, ""), CompositionPreview.Change("今日は", "今日は"));
}
