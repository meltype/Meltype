// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;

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
}
