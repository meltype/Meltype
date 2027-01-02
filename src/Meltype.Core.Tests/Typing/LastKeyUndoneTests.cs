// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>画面のキーボードの長押しで、触れた瞬間に入れた文字を取り消す (<see cref="ImeEvent.LastKeyUndone"/>)。</summary>
public static class LastKeyUndoneTests
{
    private static TestSession Session()
    {
        var settings = new Settings();
        return new TestSession(() => settings);
    }

    private static SessionResult Type(TestSession session, string keys)
    {
        SessionResult? result = null;
        foreach (var c in keys) result = session.HandleKey(0, c, shift: false, control: false, alt: false, command: false, before: "");
        return result!;
    }

    private static SessionResult Undo(TestSession session) => session.Send(new ImeEvent.LastKeyUndone(), before: "");

    [Theory]
    [InlineData("k", "a")] // BackSpace は「か」をまとめて消すので、k が残らない
    [InlineData("ky", "a")]
    [InlineData("mail", "a")]
    [InlineData("kyouhagoogl", "e")]
    [InlineData("kon", "n")]
    public static void Undo_RestoresWhatWasShownBeforeTheKey(string typed, string held)
    {
        var session = Session();
        var before = Type(session, typed).View!.Text;
        Type(session, held);
        var undone = Undo(session);
        Assert.True(undone.Consumed);
        Assert.Empty(undone.Commits);
        Assert.Equal(before, undone.View!.Text);
        // 続けて打った結果も、取り消したキーを打たなかったときと同じ
        Assert.Equal(Type(Session(), typed + "a").View!.Text, Type(session, "a").View!.Text);
    }

    [Fact]
    public static void Undo_OfTheFirstKeyHidesTheComposition()
    {
        var session = Session();
        Type(session, "a");
        var undone = Undo(session);
        Assert.True(undone.Consumed);
        Assert.Null(undone.View);
    }

    [Fact]
    public static void Undo_KeepsTextCommittedByTheKey()
    {
        // 変換中に打つと、前の入力を確定してから新しい入力が始まる。入力欄に入った文字は戻さない
        var session = Session();
        Type(session, "kyou");
        session.HandleKey(VirtualKeys.Space, ' ', shift: false, control: false, alt: false, command: false, before: "");
        Assert.NotEmpty(Type(session, "a").Commits);
        var undone = Undo(session);
        Assert.True(undone.Consumed);
        Assert.Empty(undone.Commits);
        Assert.Null(undone.View);
    }

    [Fact]
    public static void Undo_WorksOnceAndOnlyRightAfterTheKey()
    {
        var session = Session();
        Type(session, "ka");
        session.Send(new ImeEvent.ConversionFinished(), before: "");
        Assert.True(Undo(session).Consumed, "押している間に変換の結果が届いても戻せる");
        Assert.False(Undo(session).Consumed, "2 回は戻さない");

        Type(session, "a");
        session.CaretMoved(0);
        Assert.False(Undo(session).Consumed, "ほかの出来事のあとは戻さない");
    }

    [Fact]
    public static void Undo_LeavesTextPassedToTheAppToTheFront()
    {
        var session = Session();
        session.Direct = true;
        Assert.False(Type(session, "a").Consumed);
        Assert.False(Undo(session).Consumed);
    }
}
