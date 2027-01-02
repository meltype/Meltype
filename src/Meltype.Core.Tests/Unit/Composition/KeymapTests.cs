// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;
using Meltype.Conversion;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>キーの働きの表 (<see cref="Keymap"/>)。</summary>
public static class KeymapTests
{
    [Fact]
    public static void EveryAction_IsBoundBySomeSettings()
    {
        // 既定の設定と、キーの働きを決める設定を 1 つずつ変えた設定
        var settings = new List<Settings> { new(), new() { ControlKeys = ControlKeyLayout.Atok }, new() { ControlKeys = ControlKeyLayout.Mac }, new() { ControlKeyBindings = "T=HalfWidth" } };
        foreach (var property in typeof(Settings).GetProperties().Where(p => p.PropertyType == typeof(bool) && p.CanWrite))
        {
            var changed = new Settings { ControlKeyBindings = "T=HalfWidth" };
            property.SetValue(changed, !(bool)property.GetValue(changed)!);
            settings.Add(changed);
        }
        var bound = new HashSet<Type>();
        void Add(object? action)
        {
            if (action is null) return;
            bound.Add(action.GetType());
            if (action is TypingAction.Form form) Add(form.Action);
            if (action is FormAction.CycleKana cycle) Add(cycle.WhenProtected);
        }
        foreach (var keymap in settings.Select(Keymap.FromSettings))
        {
            foreach (var action in keymap.Typing.Values.Concat<object>(keymap.Converting.Values).Append(keymap.Typed).Append(keymap.Digits)) Add(action);
        }
        var actions = new[] { typeof(FormAction), typeof(TypingAction), typeof(ConvertingAction), typeof(TypedAction), typeof(DigitsAction) }
            .SelectMany(type => type.GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).Where(type.IsAssignableFrom));
        Assert.Equal("", string.Join(", ", actions.Where(action => !bound.Contains(action)).Select(action => action.FullName)), "どの設定でも表に入らない動作");
    }

    [Fact]
    public static void ControlKeys_PrecomputedMatchOriginalFilteringAcrossAllSettings()
    {
        var variants = new List<Settings>();
        foreach (var layout in Enum.GetValues<ControlKeyLayout>())
        {
            foreach (var bindings in (string[])["", ";=F10", "T=HalfWidth"])
            {
                variants.Add(new Settings { ControlKeys = layout, ControlKeyBindings = bindings });
                variants.Add(new Settings { ControlKeys = layout, ControlKeyBindings = bindings, AtokConversionKeys = true, FunctionKeysAffectSelectedClause = false });
            }
        }
        foreach (var setting in variants)
        {
            var keymap = Keymap.FromSettings(setting);
            int[] expectedTyping = [.. keymap.Typing.Keys.Where(c => c.Modifiers == ShortcutModifiers.Control && c.Vk != 0x100).Select(c => c.Vk).Distinct().Order()];
            int[] expectedConverting = [.. keymap.Typing.Keys.Concat(keymap.Converting.Keys).Where(c => c.Modifiers == ShortcutModifiers.Control && c.Vk != 0x100).Select(c => c.Vk).Distinct().Order()];
            Assert.Equal(expectedTyping, keymap.TypingControlKeys);
            Assert.Equal(expectedConverting, keymap.ConvertingControlKeys);

            var state = new CompositionState();
            Assert.Empty(CompositionController.ComposingControlKeys(state, keymap));
            var input = new CompositionInput { Text = new CompositionTextState(), Learning = LearningRecord.Of(false) };
            state.Scene = new CompositionScene.Typing(input);
            Assert.True(keymap.TypingControlKeys == CompositionController.ComposingControlKeys(state, keymap));
            var clause = new Clause.Japanese("か", ["か"]);
            state.Scene = new CompositionScene.Converting(input, new Meltype.Composition.Conversion([clause], ConversionTrigger.Space, false));
            Assert.True(keymap.ConvertingControlKeys == CompositionController.ComposingControlKeys(state, keymap));
        }
    }

    [Fact]
    public static void Settings_EffectiveToggleShortcutsCachesDefaultListSafely()
    {
        var a = new Settings();
        var b = new Settings();
        Assert.Same(a.EffectiveToggleShortcuts, b.EffectiveToggleShortcuts);
        Assert.Equal(ToggleShortcut.Defaults(), a.EffectiveToggleShortcuts);
        var mutated = ToggleShortcut.Defaults();
        mutated.Clear();
        Assert.Equal(2, a.EffectiveToggleShortcuts.Count);
    }
}
