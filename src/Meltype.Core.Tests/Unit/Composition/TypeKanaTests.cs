// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>
/// かなの入口 (<see cref="CompositionController.TypeKana"/>): カーソルの前の最後の未確定の読みの 1 文字を rewrite に渡して戻り値に置き換え、
/// 無ければ (打ち始め・打った英字・変換中) null を渡して戻り値を足す。
/// </summary>
public static class TypeKanaTests
{
    [Fact]
    public static void ReplacesTheLastReading()
    {
        var (state, env) = Start();
        Type(state, env, "かな");
        Assert.Equal("な", Rewrite(state, env, "の"));
        Assert.Equal("かの", Typed(state));
    }

    [Fact]
    public static void AddsWhenNothingIsTyped()
    {
        var (state, env) = Start();
        Assert.Equal("null", Rewrite(state, env, "゛"));
        Assert.Equal("゛", Typed(state));
    }

    [Fact]
    public static void AddsAfterTypedLetters()
    {
        // 打った英字 (ローマ字) は読みでないので書き換えない
        var (state, env) = Start();
        CompositionController.Press(state, env, new KeyPress('K', 'k', false, false, false, false, 0));
        Assert.Equal("null", Rewrite(state, env, "゛"));
        Assert.Equal("k゛", Typed(state));
    }

    [Fact]
    public static void AddsAfterCommittingTheConversion()
    {
        var (state, env) = Start();
        Type(state, env, "か");
        CompositionController.Press(state, env, new KeyPress(VirtualKeys.Space, ' ', false, false, false, false, 0));
        Assert.True(CompositionController.IsConverting(state));
        Assert.Equal("null", Rewrite(state, env, "゛"));
        Assert.False(CompositionController.IsConverting(state));
        Assert.Equal("゛", Typed(state));
    }

    private static (CompositionState State, CompositionEnv Env) Start() =>
        (new CompositionState(), new CompositionEnv(Detection.CompositionDetector.CreateDefault(), new ConversionService(new TypingHarness.FakeConverter()), new CompositionServices(),
            new Settings { LiveConversion = false })
        { Context = () => TextContext.None });

    private static void Type(CompositionState state, CompositionEnv env, string kana) => CompositionController.TypeKana(state, env, c => $"{c}{kana}");

    /// <summary>rewrite に渡された文字 (null なら "null") を返し、rewritten に置き換える。</summary>
    private static string Rewrite(CompositionState state, CompositionEnv env, string rewritten)
    {
        var passed = "";
        CompositionController.TypeKana(state, env, c =>
        {
            passed = c?.ToString() ?? "null";
            return rewritten;
        });
        return passed;
    }

    private static string Typed(CompositionState state) => string.Concat(((CompositionScene.WithInput)state.Scene).Input.Text.Keys.Select(key => key.Raw));
}
