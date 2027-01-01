// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Text.Json;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>
/// 公開している Web サイト (web/public/index.html と web/public/assets/demo.generated.json) にある見本が、
/// 今の Meltype でも表示どおりに打てるかを確かめる。
/// </summary>
public sealed class WebsiteDemoTests(WebsiteDemoTests.Engine engine) : IClassFixture<WebsiteDemoTests.Engine>
{
    /// <summary>すべての例で使い回す変換エンジン。</summary>
    public sealed class Engine : IDisposable
    {
        private readonly Henkan _henkan = new(judgeOnly: false);
        internal Henkan Henkan => _henkan;
        public void Dispose() => _henkan.Shutdown();
    }

    private (string Full, string Typed) TypeAndCommit(string keys, string context = "")
    {
        var k = engine.Henkan.Keyboard();
        k.Host.Document = context;
        k.Type(keys);
        k.Type("\n");
        return (k.Host.Document, k.Host.Document[context.Length..]);
    }

    [Fact]
    public void TopDemoExamples_CommitTheDisplayedText()
    {
        // web/scripts/make-demo.ts が作る web/public/assets/demo.generated.json の見本
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Meltype.sln"))) root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("リポジトリ (Meltype.sln) が見つからない");
        var demos = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "web", "public", "assets", "demo.generated.json")));
        foreach (var demo in demos.RootElement.EnumerateArray())
        {
            var keys = demo.GetProperty("keys").GetString()!;
            var context = demo.GetProperty("context").GetString()!;
            var committed = demo.GetProperty("committed").GetString()!;
            Assert.Equal(committed, TypeAndCommit(keys, context).Typed);
        }
    }

    [Fact]
    public void FeatureExamples_CommitTheDisplayedText()
    {
        // web/public/index.html の class="ex" の見本 (前の文脈を含めた、入力欄に入る文字)
        var cases = new[]
        {
            ("", "kyouhagoogledekensaku", "今日はGoogleで検索"),
            ("I love ", "sushi", "I love sushi"),
            ("今日は", "sushi", "今日は寿司"),
            ("この本は", "atsui", "この本は厚い"),
            ("// ", "pythonnobug", "// pythonのbug"),
        };
        foreach (var (context, keys, expected) in cases)
        {
            Assert.Equal(expected, TypeAndCommit(keys, context).Full);
        }
    }

    [Fact]
    public void KeigoExample_IsConvertedWhileTyping()
    {
        var k = engine.Henkan.Keyboard();
        k.KeigoMode = true;
        k.Type("ryoukai");
        Assert.Equal("承知いたしました", k.Showing);
        k.Type("\n");
        Assert.Equal("承知いたしました", k.Host.Document);
    }

    [Fact]
    public void UtilityAndEmojiExamples_AppearInCandidates()
    {
        var tuesday = new DateTime(2026, 11, 10, 20, 5, 0);

        var date = new Keyboard(now: () => tuesday);
        date.Type("raishuunokinyoubi ");
        Assert.True(date.Host.View!.Candidates.Contains("2026年11月20日(金)"), string.Join(" ", date.Host.View.Candidates));

        var currency = new Keyboard();
        currency.Type("100doru ");
        Assert.True(currency.Host.View!.Candidates.Any(c => c.StartsWith('約') && c.Contains("円（", StringComparison.Ordinal) && c.EndsWith("のレート）", StringComparison.Ordinal)),
            string.Join(" ", currency.Host.View.Candidates));

        var color = new Keyboard();
        color.Type("hex(dadada) ");
        Assert.True(color.Host.View!.Candidates.Contains("rgb(218, 218, 218)"), string.Join(" ", color.Host.View.Candidates));

        var cat = new Keyboard();
        cat.Type("neko ");
        Assert.True(cat.Host.View!.Candidates.Contains("🐱") && cat.Host.View.Candidates.Contains("(=^・^=)"), string.Join(" ", cat.Host.View.Candidates));
    }

    [Fact]
    public void EnglishWordExamples_StayEnglishOrUseTheirProperSpelling()
    {
        foreach (var (typed, expected) in new[] { ("google", "Google"), ("npm", "npm"), ("Tokyo", "Tokyo"), ("github", "GitHub") })
            Assert.Equal(expected, TypeAndCommit(typed).Typed);
    }

    [Fact]
    public void TranslationExamples_AppearInCandidates()
    {
        var complex = engine.Henkan.Keyboard();
        complex.Type("fukuzatsuna ");
        Assert.True(complex.Host.View!.Candidates.Contains("complex"), string.Join(" ", complex.Host.View.Candidates));

        var deploy = engine.Henkan.Keyboard();
        deploy.Type("depuroi ");
        Assert.True(deploy.Host.View!.Candidates.Contains("deploy"), string.Join(" ", deploy.Host.View.Candidates));
    }

    [Fact]
    public static void PredictionExample_CompletesEnglishWord()
    {
        var k = new Keyboard(predictor: new Predictor(null, null, null));
        k.Host.PrecedingText = "I made ";
        k.Type("decis");
        Assert.True(k.Host.View!.Predictions?.Contains("decisions") == true, string.Join(" ", k.Host.View.Predictions ?? []));
    }

    [Fact]
    public void MisspellingExamples_AreSuggested()
    {
        foreach (var (typed, expected) in new[] { ("buresureddo", "ブレスレット"), ("shumire-shon", "シミュレーション") })
        {
            var k = engine.Henkan.Keyboard();
            k.Type(typed);
            Assert.True(k.Host.View!.Suggestion?.Contains(expected) == true, $"{typed}: {k.Host.View.Suggestion}");
        }
    }

    [Fact]
    public void CodeExamples_MatchTheDisplayedText()
    {
        // コードの中の文字列 (print("nihongo") → print("日本語"))
        var print = engine.Henkan.Keyboard();
        print.Code = true;
        print.Type("print(\"nihongo\")");
        Assert.Equal("print(\"日本語\")", print.Host.Document);

        // ターミナルの AI の入力行 (「> 」の後ろ)。/review はアプリに渡し、後ろの kyouha は日本語に変換する
        var k = engine.Henkan.Keyboard();
        k.Code = true;
        k.Host.Document = "> ";
        k.Type("/review kyouha");
        Assert.Equal("今日は", k.Showing);
        k.Type("\n");
        Assert.Equal("/review 今日は", k.Host.Document["> ".Length..]);
    }
}
