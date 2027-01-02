// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion;
using Meltype.Notation;

namespace Meltype.Tests;

/// <summary>
/// 直前の確定 (<see cref="CompositionState.Last"/>) を書いた回数 (<see cref="CompositionState.ContextVersion"/>) が進むと、
/// 1 つの出来事の中で持ち回った文脈 (<see cref="TextContext"/>) を作り直す。文脈を変えない書き換えでは進めない。
/// </summary>
public static class ContextVersionTests
{
    private static CompositionEnv Env() =>
        new(Detection.CompositionDetector.CreateDefault(), new ConversionService(new TypingHarness.FakeConverter()), new CompositionServices(), new Config.Settings())
        {
            Context = () => TextContext.None,
        };

    [Fact]
    public static void NoteCommit_RecordsTheCommittedText_AndAdvancesTheVersion()
    {
        var state = new CompositionState();
        var env = Env();
        Assert.Equal(0, state.ContextVersion);
        CompositionContext.NoteCommit(state, env, ComposedText.Kana("きょうは"));
        Assert.Equal("きょうは", state.Last?.Text);
        Assert.Equal(1, state.ContextVersion);
        // 続けて確定したら、記録も版も進む (キャレットの前が読めないので、記録は確定した文字だけ)
        CompositionContext.NoteCommit(state, env, ComposedText.Kana("あした"));
        Assert.Equal("あした", state.Last?.Text);
        Assert.Equal(2, state.ContextVersion);
    }

    [Fact]
    public static void ForgetLastCommit_And_ResetContext_AdvanceTheVersion()
    {
        var state = new CompositionState { Last = new OwnCommit(null, "きょうは") };
        Assert.Equal(1, state.ContextVersion);
        CompositionLifecycle.ForgetLastCommit(state);
        Assert.Null(state.Last);
        Assert.Equal(2, state.ContextVersion);
        CompositionLifecycle.ResetContext(state);
        Assert.Null(state.Last);
        Assert.Equal(3, state.ContextVersion);
    }

    [Fact]
    public static void OnlyTheLastCommit_ChangesTheVersion()
    {
        var state = new CompositionState();
        state.Direct = true;
        state.Scene = CompositionScene.Idle.Instance;
        Assert.Equal(0, state.ContextVersion);
        state.Last = new OwnCommit(null, "きょうは");
        Assert.Equal(1, state.ContextVersion);
        state.Last = new OwnCommit("前", "あした");
        Assert.Equal(2, state.ContextVersion);
    }
}
