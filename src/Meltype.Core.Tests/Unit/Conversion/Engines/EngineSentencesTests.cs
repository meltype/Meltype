// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Engines;
using Meltype.DevTools;
using Meltype.Engines;
using Meltype.Input;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>同梱の辞書の変換エンジンの、文全体の候補 (<see cref="EngineConverter.SentencesAsync"/>)。</summary>
public static class EngineSentencesTests
{
    [Fact]
    public static void Sentences_StartWithTheAnswer_AndCoverTheReading()
    {
        IConversionEngine engine = ConverterCalls.Engine();
        const string Reading = "ここではきものをぬぐ";
        var sentences = engine.SentencesAsync(Reading, null, 30, CancellationToken.None).Result!;
        var answer = engine.LookupAsync(Reading, null, CancellationToken.None).Result!;
        Assert.Equal(string.Concat(answer.Select(c => c.Text)), string.Concat(sentences[0].Select(c => c.Text)));
        Assert.All(sentences, s => Assert.Equal(Reading, string.Concat(s.Select(c => c.Reading))));
        Assert.Equal(sentences.Count, sentences.Select(s => string.Concat(s.Select(c => c.Text))).Distinct().Count());
    }

    [Fact]
    public static void Space_OffersOtherSentences()
    {
        var k = new Keyboard(converter: ConverterCalls.Engine());
        k.Type("kokodehakimonowonugu ");
        Assert.Equal("ここでは着物を脱ぐ", string.Join("|", k.Host.View!.Clauses!));
        Assert.Contains("ここで履物を脱ぐ", k.Host.View.Candidates);
    }

    [Fact]
    public static void WithoutSentences_ChoosesEachClause()
    {
        // Android は Space の変換で文全体の候補から選ばない
        var engine = new EngineConverter(Detection.CompositionDetector.CreateDefault().Engine, sentences: false);
        Assert.True(!((IConversionEngine)engine).HasSentences);
        Assert.True(engine.SentencesAsync("ここではきものをぬぐ", null, 30, CancellationToken.None).Result is null);
        var k = new Keyboard(converter: engine);
        k.Type("kokodehakimonowonugu ");
        Assert.True(k.Host.View!.Clauses!.Count > 1, string.Join("|", k.Host.View.Clauses!));
        k.Press(VirtualKeys.Right);
        Assert.Equal(1, k.Host.View!.SelectedClause);
    }
}
