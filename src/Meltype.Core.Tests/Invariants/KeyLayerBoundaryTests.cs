// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Immutable;
using System.Reflection;
using Meltype.Ime;
using Meltype.Input;

namespace Meltype.Tests;

/// <summary>キー入力層の後ろの段に流れる出来事 (SessionEvent) からは、キーの位置と生の打鍵をたどれない (層の形は Ime/Turn.cs の先頭のコメント)。</summary>
public static class KeyLayerBoundaryTests
{
    private static readonly ImmutableArray<Type> RawKeyTypes = [typeof(PhysicalKey), typeof(ImeKey), typeof(ImeKeyRelease), typeof(ImeEvent.KeyPressed), typeof(ImeEvent.KeyReleased)];

    [Fact]
    public static void SessionEvent_CarriesNoRawKey()
    {
        var reached = new HashSet<Type>();
        Walk(typeof(SessionEvent), reached);
        var raw = reached.Where(t => RawKeyTypes.Any(r => r.IsAssignableFrom(t))).Select(t => t.Name).ToList();
        Assert.True(raw.Count == 0, $"SessionEvent からたどれる生の打鍵の型: {string.Join(", ", raw)}");
    }

    /// <summary>型と、その派生型・プロパティの型 (Meltype のアセンブリの型だけ) をたどる。</summary>
    private static void Walk(Type type, HashSet<Type> reached)
    {
        if (type.Assembly != typeof(SessionEvent).Assembly || !reached.Add(type)) return;
        foreach (var derived in type.Assembly.GetTypes().Where(t => t != type && type.IsAssignableFrom(t))) Walk(derived, reached);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            Walk(propertyType.IsArray ? propertyType.GetElementType()! : propertyType, reached);
            foreach (var argument in propertyType.GetGenericArguments()) Walk(argument, reached);
        }
    }
}
