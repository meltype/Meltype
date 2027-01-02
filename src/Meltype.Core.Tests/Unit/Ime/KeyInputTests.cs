// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>キー入力層が出した打鍵を後ろの段に渡した結果のまとめ方 (KeyInput.Run): アプリに通すか (consumed) と確定。</summary>
public static class KeyInputTests
{
    private static TurnOutput Result(bool consumed, string commit = "") => new SessionResult(consumed, commit.Length > 0 ? [new TextEdit(commit)] : [], null);

    private static Stroke.Kana Kana(string kana) => new(c => $"{c}{kana}");

    /// <summary>確定した文字を、空白でつないだもの。</summary>
    private static string Commits(TurnOutput output) => string.Join(" ", output.Result.Commits.Select(edit => edit.Text));

    /// <summary>打鍵を順に渡し、渡した打鍵を sent に記録する。打鍵ごとの結果は results の順。</summary>
    private static TurnOutput Run(bool fromPress, Stroke[] strokes, TurnOutput[] results, List<Stroke> sent) =>
        KeyInput.Run(strokes, fromPress, stroke =>
        {
            sent.Add(stroke);
            return results[sent.Count - 1];
        }, () => Result(consumed: false));

    [Fact]
    public static void Run_ThroughDecidesWhetherTheKeyPasses()
    {
        // 出来事をそのまま渡した打鍵を後ろの段が通したら、キーもアプリに通す。保留していたかなの確定は前につなげる
        var sent = new List<Stroke>();
        var output = Run(fromPress: true, [Kana("け"), new Stroke.Through()], [Result(true, "け"), Result(false)], sent);
        Assert.False(output.Result.Consumed);
        Assert.Equal("け", Commits(output));
    }

    [Fact]
    public static void Run_LayoutOwnsTheKeyWithoutThrough()
    {
        // そのまま渡す打鍵が無ければ配列が受け持ったので、キーはアプリに通さない (後ろの段の consumed によらない)。確定は順につなげる
        var sent = new List<Stroke>();
        var output = Run(fromPress: true, [Kana("か"), Kana("な")], [Result(false, "か"), Result(false, "な")], sent);
        Assert.True(output.Result.Consumed);
        Assert.Equal("か な", Commits(output));
    }

    [Fact]
    public static void Run_PassedLetterKeyPassesThePressedKey()
    {
        // 押したキーから作った英字キー (SKY 配列の a i) の最初を後ろの段が通したら、押したキーをアプリに通し、残りの英字キーは渡さない
        var sent = new List<Stroke>();
        var output = Run(fromPress: true, [new Stroke.Key('A', 'a'), new Stroke.Key('I', 'i')], [Result(false, "x"), Result(true)], sent);
        Assert.False(output.Result.Consumed);
        Assert.Single(sent);
        Assert.Equal("x", Commits(output));
    }

    [Fact]
    public static void Run_KeyFromReleaseDoesNotPassTheRelease()
    {
        // 離したキーから作ったキー (単独で離した親指キー) を後ろの段が通しても、解放は配列が受け持つ
        var sent = new List<Stroke>();
        var output = Run(fromPress: false, [new Stroke.Key(VirtualKeys.NonConvert, null)], [Result(false)], sent);
        Assert.True(output.Result.Consumed);
    }

    [Fact]
    public static void Run_NoStrokesKeepsTheView()
    {
        // 打鍵が無ければ (配列のキーの解放・保留した文字キー)、表示を変えずに (unchanged の結果)、確定せずに配列が受け持つ
        var output = Run(fromPress: true, [], [], []);
        Assert.True(output.Result.Consumed);
        Assert.Empty(output.Result.Commits);
    }

    [Fact]
    public static void Run_MultipleCommitsAndMixedStrokesPreserveOrderAndConsumed()
    {
        var sent = new List<Stroke>();
        var output = Run(
            fromPress: true,
            [Kana("あ"), Kana("い"), new Stroke.Through()],
            [Result(true, "あ"), Result(true), Result(false, "い")],
            sent);
        Assert.False(output.Result.Consumed);
        Assert.Equal("あ い", Commits(output));
    }

    [Fact]
    public static void Session_FastPathAndFullPathParityAcrossLayouts()
    {
        var settings = new Config.Settings { InputLayout = InputLayout.Qwerty };
        var session = new TestSession(() => settings);

        // Standard (Qwerty) の押下・解放・Ctrl ショートカット・Flush
        Assert.True(session.HandleKey('K', 'k', false, false, false, false).Consumed);
        Assert.False(session.Send(new ImeEvent.KeyReleased(new ImeKeyRelease('K'))).Consumed);
        Assert.True(session.HandleKey('A', 'a', false, false, false, false).Consumed);
        var flushed = session.CommitPending();
        Assert.Equal("か", string.Concat(flushed.Commits.Select(c => c.Text)));

        // 非 Standard 配列 (Nicola): 同時打鍵保留中に Qwerty へ切り替えると、保留した文字を出してから次のキーを通す
        settings.InputLayout = InputLayout.Nicola;
        Assert.True(session.HandleKey('F', 'f', false, false, false, false).Consumed);
        settings.InputLayout = InputLayout.Qwerty;
        var afterSwitch = session.HandleKey('A', 'a', false, false, false, false);
        Assert.True(afterSwitch.Consumed);
        Assert.Equal("けあ", afterSwitch.View?.Text);

        // Sky 配列で非配列キー・Shift・Release が正しく通ること
        settings.InputLayout = InputLayout.Sky;
        session.CommitPending();
        Assert.False(session.HandleKey(VirtualKeys.Return, null, false, false, false, false).Consumed);
        Assert.False(session.Send(new ImeEvent.KeyReleased(new ImeKeyRelease(VirtualKeys.Return))).Consumed);

        // Jis 配列でかなが入力できること
        settings.InputLayout = InputLayout.Jis;
        var jis = session.HandleKey('T', 't', false, false, false, false);
        Assert.True(jis.Consumed);
        Assert.Equal("か", jis.View?.Text);
    }
}
