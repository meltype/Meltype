// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion.Utility;
using Meltype.Config;
using Meltype.Detection;
using Meltype.Diagnostics;
using Meltype.Dictionary;
using Meltype.Conversion;
using Meltype.Conversion.Engines;
using Meltype.Ime;
using Meltype.Input;
using Meltype.Learning;
using Meltype.Libraries.Chars;
using Meltype.Notation;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>英字のまま打ち始める入力 (<see cref="Settings.EnglishFirstInput"/>)。</summary>
public static class DirectInputTests
{
    // #839
    [Fact]
    public static void EnglishFirstInput()
    {
        // Enter は打った英字のまま、Space は空白 (ls -la)
        var k = new Keyboard { EnglishFirstInput = true };
        k.Type("ls -la");
        Assert.Equal("ls -la", k.Showing, "英字のまま入力中 (空白も)");
        k.Type("\n");
        Assert.Equal("ls -la", k.Host.Document, "Enter は英字のまま確定");

        // sakura を打って変換キー / ↓ で日本語にする
        foreach (var key in new[] { VirtualKeys.Convert, VirtualKeys.Down })
        {
            var j = new Keyboard { EnglishFirstInput = true };
            j.Type("sakura");
            Assert.Equal("sakura", j.Showing, "変換するまで英字");
            j.Press(key);
            Assert.True(j.Host.View?.Converting == true && j.Host.View.Candidates.Contains("さくら"), "さくら が候補に: " + string.Join(",", j.Host.View?.Candidates ?? []));
            Assert.Equal("さくら", j.Showing, "日本語が最初");
            j = new Keyboard { EnglishFirstInput = true };
            j.Type("tanniwotoru");
            j.Press(key);
            Assert.True(j.Host.View?.Converting == true, $"英字から変換: {key}");
            Assert.Equal("単位を|取る", string.Join("|", j.Host.View!.Clauses!), $"文節: {key}");
            Assert.Equal(0, j.Host.View.SelectedClause, $"先頭の文節: {key}");
        }

        // 設定が OFF なら今までどおり (kyou は日本語)
        var off = new Keyboard();
        off.Type("kyou");
        Assert.Equal("きょう", off.Showing, "OFF は自動判定");
    }
}
