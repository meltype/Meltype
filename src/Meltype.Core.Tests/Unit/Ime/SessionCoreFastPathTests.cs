// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Detection;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>
/// <see cref="SessionCore.Unchanged"/>・<see cref="SessionCore.PassThrough"/>・直接入力 / 無効時の <see cref="SessionCore.ComposeKey"/> の高速経路が、
/// <see cref="SessionResult.ForFront"/> と表示維持の仕様どおりに動くことを確かめる。
/// </summary>
public static class SessionCoreFastPathTests
{
    private static (SessionCore Core, ImeSessionState State) CreateCore(Settings? settings = null, CompositionView? shown = null, bool direct = false)
    {
        var currentSettings = settings ?? new Settings { Mode = InputMode.Keyboard };
        var detector = CompositionDetector.CreateDefault();
        var conversion = new ConversionService(new TypingHarness.FakeConverter());
        var services = new CompositionServices();
        MeltypeRuntime.Connect(detector, services);
        var parts = new SessionParts(detector, conversion, services);
        var env = new ImeEnv(new DummyEnvironment(), parts, currentSettings, Keymap.FromSettings(currentSettings));
        var state = new ImeSessionState
        {
            ShownView = shown,
            Features = new SessionStates([], KeyLayerState.Empty, []),
        };
        CompositionController.SetDirect(state.Composition, direct);
        return (new SessionCore(state, env, null), state);
    }

    private sealed class DummyEnvironment : IImeEnvironment
    {
        public InputMode? InputMethod => InputMode.Keyboard;
        public string? ClipboardText => null;
        public string? OtherTipVersion => null;
    }

    [Fact]
    public static void UnchangedAndPassThrough_MatchForFrontSettingsAndPreserveShownView()
    {
        var shown = new CompositionView("漢字", ["漢字", "感じ"], 0, Converting: true, Hint: "Space: 変換", Typed: "kanji");

        var (coreWithGuide, state1) = CreateCore(new Settings { Mode = InputMode.Keyboard, ShowGuide = true, NumberKeysSelectCandidates = true }, shown);
        var unchanged = coreWithGuide.Unchanged();
        var passed = coreWithGuide.PassThrough();
        var consumed = coreWithGuide.ConsumeKey();
        Assert.False(unchanged.Consumed);
        Assert.Empty(unchanged.Commits);
        Assert.Equal(SessionResult.ForFront(shown, coreWithGuide.Settings.ShowsGuide, coreWithGuide.Settings.NumberKeysSelectCandidates), unchanged.View);
        Assert.False(passed.Consumed);
        Assert.Empty(passed.Commits);
        Assert.Equal(unchanged.View, passed.View);
        Assert.True(consumed.Consumed);
        Assert.Equal(unchanged.View, consumed.View);
        Assert.Same(shown, state1.ShownView);

        var (coreNoGuide, _) = CreateCore(new Settings { Mode = InputMode.Keyboard, ShowGuide = false, NumberKeysSelectCandidates = false }, shown);
        var noGuide = coreNoGuide.Unchanged();
        Assert.Equal(SessionResult.ForFront(shown, false, false), noGuide.View);
        Assert.Equal("", noGuide.View?.Hint);
        Assert.False(noGuide.View?.Numbered);

        var (coreIdle, _) = CreateCore(shown: null);
        var idle = coreIdle.Unchanged();
        Assert.False(idle.Consumed);
        Assert.Empty(idle.Commits);
        Assert.Null(idle.View);
    }

    [Fact]
    public static void ComposeKey_DirectOrDisabled_PassesThroughAndPreservesShownView()
    {
        var shown = new CompositionView("きょう", [], -1, Converting: false, Hint: "Enter: 確定");

        var (directCore, directState) = CreateCore(new Settings { Mode = InputMode.Keyboard, Enabled = true }, shown, direct: true);
        var directResult = directCore.ComposeKey(new PressedKey('A', 'a', "a", false, false, false, false, false));
        Assert.False(directResult.Consumed);
        Assert.Empty(directResult.Commits);
        Assert.Equal(SessionResult.ForFront(shown, directCore.Settings.ShowsGuide, directCore.Settings.NumberKeysSelectCandidates), directResult.View);
        Assert.Same(shown, directState.ShownView);

        var (disabledCore, disabledState) = CreateCore(new Settings { Mode = InputMode.Keyboard, Enabled = false }, shown, direct: false);
        var disabledResult = disabledCore.ComposeKey(new PressedKey('A', 'a', "a", false, false, false, false, false));
        Assert.False(disabledResult.Consumed);
        Assert.Empty(disabledResult.Commits);
        Assert.Equal(SessionResult.ForFront(shown, disabledCore.Settings.ShowsGuide, disabledCore.Settings.NumberKeysSelectCandidates), disabledResult.View);
        Assert.Same(shown, disabledState.ShownView);
    }

    [Fact]
    public static void KeyReleased_PreservesComposingViewAndAppliesGuideSettings()
    {
        var showGuide = true;
        var session = new TestSession(() => new Settings { Mode = InputMode.Keyboard, ShowGuide = showGuide, NumberKeysSelectCandidates = showGuide });
        var typed = SessionFacadeTests.Type(session, "nihongo ")[^1];
        Assert.True(typed.View is { Converting: true, Candidates.Count: > 1 });

        var releasedWithGuide = session.Send(new ImeEvent.KeyReleased(new ImeKeyRelease(' ')));
        Assert.False(releasedWithGuide.Consumed);
        Assert.Empty(releasedWithGuide.Commits);
        Assert.Equal(typed.View, releasedWithGuide.View);

        showGuide = false;
        var releasedWithoutGuide = session.Send(new ImeEvent.KeyReleased(new ImeKeyRelease(' ')));
        Assert.False(releasedWithoutGuide.Consumed);
        Assert.Equal("", releasedWithoutGuide.View?.Hint);
        Assert.False(releasedWithoutGuide.View?.Numbered);
    }
}
