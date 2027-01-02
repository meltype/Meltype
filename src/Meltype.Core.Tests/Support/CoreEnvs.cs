// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Conversion;
using Meltype.Detection;
using Meltype.Dictionary;
using Meltype.DevTools;
using Meltype.Ime;
using Meltype.Learning;

namespace Meltype.Tests;

/// <summary>Core のクラスを直に呼ぶテストの、変換の環境 (<see cref="CompositionEnv"/>) を作る。</summary>
internal static class CoreEnvs
{
    /// <param name="before">入力欄のキャレットの前の文字。</param>
    /// <param name="after">入力欄のキャレットの後ろの文字。</param>
    /// <param name="history">変換の学習。文脈学習を試すときは、先に覚えさせたものを渡す。</param>
    /// <param name="rules">文脈の手がかり辞書。省略すると同梱のもの。</param>
    public static CompositionEnv Env(string? before = null, string? after = null, ConversionHistory? history = null,
        ContextRules? rules = null)
    {
        var detector = CompositionDetector.CreateDefault();
        var services = new CompositionServices
        {
            Candidates = CandidateDictionary.Load(null),
            ContextRules = rules ?? ContextRules.Load(null),
            History = history ?? new ConversionHistory(null),
            Misspellings = MisspellingDictionary.Load(null),
            Now = () => new DateTime(2026, 5, 1, 12, 0, 0),
        };
        MeltypeRuntime.Connect(detector, services);
        var context = new TextContext(before, null, false, false, after, null);
        return new CompositionEnv(detector, new ConversionService(new TypingHarness.FakeConverter()), services,
            new Meltype.Config.Settings { Mode = Meltype.Config.InputMode.Keyboard })
        {
            Context = () => context,
        };
    }
}
