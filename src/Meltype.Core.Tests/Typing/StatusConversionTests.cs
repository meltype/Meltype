// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Conversion.Utility;
using Meltype.Conversion.Utility.SystemStatus;
using Meltype.Ime;
using Meltype.Input;
using Meltype.Learning;
using static Meltype.DevTools.TypingHarness;

namespace Meltype.Tests;

/// <summary>「ステータス」の候補に出す、今の CPU とメモリの使用率。</summary>
public static class StatusConversionTests
{
    private const ulong GiB = 1UL << 30;
    private const string Both = "CPU 23%・メモリ 8.1/16 GB (51%)";

    private static readonly SystemUsage Usage = new(23, new MemoryUsage((ulong)(8.1 * GiB), 16 * GiB));

    [Theory]
    [InlineData("sute-tasu")]
    [InlineData("suteetasu")]
    [InlineData("status")]
    public static void UsageIsAddedAfterTheUsualCandidates(string typed)
    {
        var without = new Keyboard();
        without.Type(typed);
        without.Press(VirtualKeys.Convert);
        var with = new Keyboard();
        with.Host.SystemUsage = Usage;
        with.Type(typed);
        with.Press(VirtualKeys.Convert);
        var candidates = with.Host.View!.Candidates;
        Assert.Equal(without.Host.View!.Candidates[0], candidates[0], "最初の候補は変えない");
        Assert.Equal(1, candidates.Count(c => c == Both), string.Join(",", candidates));
        Assert.Equal(string.Join(",", without.Host.View.Candidates), string.Join(",", candidates.Where(c => c != Both)), "ほかの候補の並びも変えない");
    }

    [Theory]
    [InlineData("sute-tasuba-")]
    [InlineData("statuses")]
    [InlineData("sute-ta")]
    public static void OtherWordsDoNotShowUsage(string typed)
    {
        var k = new Keyboard();
        k.Host.SystemUsage = Usage;
        k.Type(typed);
        k.Press(VirtualKeys.Convert);
        Assert.DoesNotContain(Both, k.Host.View!.Candidates);
    }

    [Fact]
    public static void OnlyReadableItemsAreShown()
    {
        Assert.Equal([Both], StatusConversion.Candidates(Usage));
        Assert.Equal(["メモリ 8.1/16 GB (51%)"], StatusConversion.Candidates(Usage with { CpuPercent = null }));
        Assert.Equal(["CPU 23%"], StatusConversion.Candidates(Usage with { Memory = null }));
        Assert.Empty(StatusConversion.Candidates(new SystemUsage(null, null)));
        Assert.Empty(StatusConversion.Candidates(null));
    }

    [Fact]
    public static void ChosenUsageIsNotLearned()
    {
        var history = new ConversionHistory(null);
        var phrases = new PhraseHistory(null);
        var k = new Keyboard(history: history, predictor: new Predictor(phrases, null, history));
        k.Host.SystemUsage = Usage;
        k.Type("sute-tasu ");
        k.SelectCandidate(k.Host.View!.Candidates.ToList().IndexOf(Both));
        k.Press(VirtualKeys.Return);
        Assert.Equal(Both, k.Host.Document);
        Assert.Null(history.Get("すてーたす"));
        Assert.Empty(phrases.StartingWith("すてー"));
    }

    [Theory]
    [InlineData("sute-tasu")]
    [InlineData("suteetasu")]
    [InlineData("status")]
    public static void MeasuredUsageIsAddedToTheOpenCandidates(string typed)
    {
        using var measured = new ManualResetEventSlim();
        var source = new SystemStatusSource(new FakeReader(), measured.Set) { CpuInterval = TimeSpan.Zero };
        // 英日の区切りの別案 (ステーTAS) は、同梱の辞書の変換エンジンでだけ出る
        using var directory = new TempDirectory();
        using var runtime = new MeltypeRuntime(directory.Path);
        var session = new TestSession(runtime.SessionParts(new ConversionService(runtime.CreateConverter(directory.Path))) with
        {
            Utility = new() { SystemUsage = source.Read },
        }, () => new Config.Settings());
        foreach (var c in typed) session.HandleKey(c == '-' ? 0xBD : char.ToUpperInvariant(c), c, false, false, false, false);
        var opened = session.HandleKey(VirtualKeys.Convert, null, false, false, false, false).View!;
        Assert.DoesNotContain(opened.Candidates, c => c.StartsWith("CPU", StringComparison.Ordinal));

        Assert.True(measured.Wait(TimeSpan.FromSeconds(30)));
        var refreshed = session.RefreshConversion()!.View!;
        const string measuredUsage = "CPU 25%・メモリ 2/8 GB (25%)";
        Assert.Contains(measuredUsage, refreshed.Candidates);
        // 見ている間に届くので、足すだけにして、ほかの候補の並びを動かさない
        Assert.Equal(opened.Candidates, refreshed.Candidates.Where(c => c != measuredUsage));
        Assert.Equal(opened.SelectedIndex, refreshed.SelectedIndex);
        Assert.Equal(opened.Text, refreshed.Text);
    }

    /// <summary>テストを動かしている OS の値が、どの OS のアプリも使う土台 (<see cref="MeltypeRuntime"/>) の通知で候補に届く。</summary>
    [Fact]
    public static void RuntimeShowsTheUsageOfThisMachine()
    {
        using var directory = new TempDirectory();
        using var runtime = new MeltypeRuntime(directory.Path);
        using var measured = new ManualResetEventSlim();
        runtime.ConversionReady += measured.Set;
        var session = new TestSession(runtime.SessionParts(new ConversionService(runtime.CreateConverter(directory.Path))), () => new Config.Settings());
        foreach (var c in "sute-tasu") session.HandleKey(c == '-' ? 0xBD : char.ToUpperInvariant(c), c, false, false, false, false);
        session.HandleKey(VirtualKeys.Convert, null, false, false, false, false);
        Assert.True(measured.Wait(TimeSpan.FromSeconds(30)));
        Assert.Contains(session.RefreshConversion()!.View!.Candidates, c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^CPU \d+%・メモリ [\d.]+/[\d.]+ GB \(\d+%\)$"));
    }

    /// <summary>CPU を 4 進むうち 1 使う。</summary>
    private sealed class FakeReader : ISystemStatusReader
    {
        private ulong _reads;
        public CpuTimes? Cpu() => new(++_reads, _reads * 4);
        public MemoryUsage? Memory() => new(2 * GiB, 8 * GiB);
    }
}
