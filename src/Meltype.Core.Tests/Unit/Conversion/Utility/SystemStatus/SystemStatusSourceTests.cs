// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion.Utility.SystemStatus;
using Microsoft.Extensions.Time.Testing;

namespace Meltype.Tests;

/// <summary>CPU・メモリの使用率の測り方 (<see cref="SystemStatusSource"/>) と、OS の値の読み方。</summary>
public static class SystemStatusSourceTests
{
    private sealed class Reader(params CpuTimes?[] cpu) : ISystemStatusReader
    {
        public int CpuReads { get; private set; }
        public int MemoryReads { get; private set; }
        public CpuTimes? Cpu() => cpu[CpuReads++];
        public MemoryUsage? Memory()
        {
            MemoryReads++;
            return new MemoryUsage(1, 2);
        }
    }

    private static (SystemUsage? First, SystemUsage? Measured) Measure(ISystemStatusReader reader, TimeProvider? time = null)
    {
        using var ready = new ManualResetEventSlim();
        var source = new SystemStatusSource(reader, ready.Set, time ?? new FakeTimeProvider()) { CpuInterval = TimeSpan.Zero };
        var first = source.Read();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(30)));
        return (first, source.Read());
    }

    [Fact]
    public static void CpuUsageIsTheDifferenceOfTwoReads()
    {
        var (first, measured) = Measure(new Reader(new CpuTimes(100, 1000), new CpuTimes(146, 1200)));
        Assert.Null(first);
        Assert.Equal(new SystemUsage(23, new MemoryUsage(1, 2)), measured);
    }

    [Fact]
    public static void UnknownCpuUsageIsNotGuessed()
    {
        // 読めない OS (Android) では 2 回目を読まない
        var unreadable = new Reader([null]);
        Assert.Equal(new SystemUsage(null, new MemoryUsage(1, 2)), Measure(unreadable).Measured);
        Assert.Equal(1, unreadable.CpuReads);
        // 値が進んでいない・戻った (32 ビットの値が一周した) ときは、割合が求まらない
        Assert.Null(Measure(new Reader(new CpuTimes(1, 10), new CpuTimes(1, 10))).Measured!.CpuPercent);
        Assert.Null(Measure(new Reader(new CpuTimes(9, 10), new CpuTimes(1, 20))).Measured!.CpuPercent);
        Assert.Null(Measure(new Reader(new CpuTimes(9, 10), new CpuTimes(1, 2))).Measured!.CpuPercent);
    }

    [Fact]
    public static void MeasuresOnlyWhenAskedAndOldValuesAreNotShown()
    {
        var time = new FakeTimeProvider();
        var reader = new Reader(null, null);
        using var ready = new AutoResetEvent(false);
        var source = new SystemStatusSource(reader, () => ready.Set(), time);
        Assert.Equal(0, reader.MemoryReads);
        source.Read();
        Assert.True(ready.WaitOne(TimeSpan.FromSeconds(30)));
        Assert.NotNull(source.Read());
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, reader.MemoryReads);
        Assert.Null(source.Read());
        Assert.True(ready.WaitOne(TimeSpan.FromSeconds(30)));
        Assert.Equal(2, reader.MemoryReads);
    }

    [Fact]
    public static void LinuxFilesAreParsed()
    {
        // user nice system idle iowait irq softirq steal guest guest_nice。guest は user に含まれるので足さない
        Assert.Equal(new CpuTimes(100 + 1 + 20 + 3 + 4 + 2, 100 + 1 + 20 + 800 + 50 + 3 + 4 + 2), LinuxSystemStatus.ParseCpu("cpu  100 1 20 800 50 3 4 2 70 7"));
        Assert.Null(LinuxSystemStatus.ParseCpu(""));
        Assert.Equal(new MemoryUsage(600 * 1024, 1000 * 1024), LinuxSystemStatus.ParseMemory(["MemTotal:       1000 kB", "MemFree:         100 kB", "MemAvailable:    400 kB", "Buffers:          10 kB"]));
        // MemAvailable の無い古いカーネルでは、使用量が分からない
        Assert.Null(LinuxSystemStatus.ParseMemory(["MemTotal:       1000 kB", "MemFree:         100 kB"]));
    }

    /// <summary>テストを動かしている OS の値を実際に読む (Windows・Linux・macOS)。</summary>
    [Fact]
    public static void ThisMachineIsReadable()
    {
        using var ready = new ManualResetEventSlim();
        var source = SystemStatusSource.Create(ready.Set)!;
        source.Read();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(30)));
        var usage = source.Read()!;
        Assert.InRange(usage.CpuPercent!.Value, 0, 100);
        Assert.InRange(usage.Memory!.Value.Used, 1UL << 20, usage.Memory.Value.Total);
        // コンテナの上限ではなく機械全体の値なので、.NET が見る大きさより小さくはならない
        Assert.True(usage.Memory.Value.Total >= (ulong)GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
    }
}
