// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Runtime.CompilerServices;
using Meltype.Conversion;
using Meltype.Engines;

namespace Meltype.Tests;

/// <summary>
/// 変換サービスの答えの控え。その場で答えが揃う変換エンジン (Zenzai を使わない既定の経路) の答えは控えてその場で返し、
/// 届いたことを知らせない (1 打鍵ごとに thread pool へ回さない)。答えの無い要求は控えない。
/// </summary>
public static class ConversionServiceAnswersTests
{
    /// <summary>答えを関数で決める偽の変換エンジン (待たないものと、後から返すものの両方)。</summary>
    private sealed class FakeConverter(Func<string, Task<IReadOnlyList<ConversionClause>?>> answer) : IConversionEngine
    {
        public int Calls { get; private set; }
        public event Action? Changed;
        public bool HasSubscribers => Changed is not null;
        public void Change() => Changed?.Invoke();

        public Task<IReadOnlyList<ConversionClause>?> ConvertAsync(string hiragana, string? before, CancellationToken cancel)
        {
            Calls++;
            return answer(hiragana);
        }

        public string? Reading(string text) => null;

        public bool SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words) => false;
    }

    private static FakeConverter Sync(Func<string, IReadOnlyList<ConversionClause>?> answer) =>
        new(reading => Task.FromResult(answer(reading)));

    [Fact]
    public static void Changed_ForwardsUntilDisposed()
    {
        var converter = Sync(_ => null);
        var ready = 0;
        using (var service = new ConversionService(converter))
        {
            service.ResultReady += () => ready++;
            converter.Change();
            Assert.Equal(1, ready);
        }
        Assert.False(converter.HasSubscribers);
        converter.Change();
        Assert.Equal(1, ready);
    }

    [Fact]
    public static void Changed_ReleasesAbandonedServiceAndRemovesDeadSubscription()
    {
        var converter = Sync(_ => null);
        var abandoned = Subscribe(converter);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(abandoned.TryGetTarget(out _));
        Assert.True(converter.HasSubscribers);
        Parallel.Invoke(converter.Change, converter.Change);
        Assert.False(converter.HasSubscribers);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<ConversionService> Subscribe(IConversionEngine engine) => new(new ConversionService(engine));
    }

    [Fact]
    public static void SyncAnswer_IsCached_AndDoesNotReportReady()
    {
        var converter = Sync(reading => [new ConversionClause(reading, "日本語")]);
        using var service = new ConversionService(converter);
        var ready = 0;
        service.ResultReady += () => Interlocked.Increment(ref ready);

        Assert.Equal("日本語", Assert.Single(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false)!).Text);
        Assert.Equal(1, converter.Calls);
        Assert.Equal("日本語", Assert.Single(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false)!).Text);
        Assert.Equal(1, converter.Calls);
        // その場で揃った答えは、再描画の知らせを出さない (呼んだ側がそのまま使っている)
        Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref ready) != 0, 300), "その場で揃った答えでは知らせない");
    }

    [Fact]
    public static void SyncAnswerWithoutAnswer_IsNotCached()
    {
        var converter = Sync(reading => reading == "なし" ? null : [new ConversionClause(reading, reading)]);
        using var service = new ConversionService(converter);
        var ready = 0;
        service.ResultReady += () => Interlocked.Increment(ref ready);

        Assert.Null(service.Convert("なし", null, ConversionUse.Standalone, wait: false));
        // 控えると、変換エンジンが答えられるようになっても (辞書を読み終えても) その読みはかなのままになる
        Assert.Null(service.Convert("なし", null, ConversionUse.Standalone, wait: false));
        Assert.Equal(2, converter.Calls);
        Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref ready) != 0, 300), "答えの無い要求では知らせない");
    }

    [Fact]
    public static void SyncFault_GivesNoAnswer_AndIsNotCached()
    {
        var converter = Sync(_ => throw new InvalidOperationException("偽の変換エンジンの失敗"));
        using var service = new ConversionService(converter);
        var ready = 0;
        service.ResultReady += () => Interlocked.Increment(ref ready);

        Assert.Null(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false));
        Assert.Null(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false));
        Assert.Equal(2, converter.Calls);
        Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref ready) != 0, 300), "失敗した要求では知らせない");
    }

    [Fact]
    public static void AsyncAnswer_IsCachedAndReportedWhenItArrives()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<ConversionClause>?>();
        var converter = new FakeConverter(_ => pending.Task);
        using var service = new ConversionService(converter);
        using var ready = new ManualResetEventSlim();
        service.ResultReady += ready.Set;

        Assert.Null(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false));
        Assert.False(ready.Wait(200), "答えが届くまで知らせない");
        pending.SetResult([new ConversionClause("にほんご", "日本語")]);
        Assert.True(ready.Wait(5000), "答えが届いたら知らせる");
        Assert.Equal("日本語", Assert.Single(service.Convert("にほんご", null, ConversionUse.Sentence, wait: false)!).Text);
        Assert.Equal(1, converter.Calls);
    }
}
