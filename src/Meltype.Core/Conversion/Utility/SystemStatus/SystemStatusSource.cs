// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Conversion.Utility.SystemStatus;

/// <summary>起動してから CPU が使われた時間と、過ぎた時間 (全コアの合計。単位は OS ごとに違う)。</summary>
internal readonly record struct CpuTimes(ulong Busy, ulong Total);

/// <summary>使っているメモリと、載っているメモリ (バイト)。</summary>
internal readonly record struct MemoryUsage(ulong Used, ulong Total);

/// <summary>今の使用率 (「ステータス」の候補)。読めない項目は null。</summary>
internal sealed record SystemUsage(int? CpuPercent, MemoryUsage? Memory);

/// <summary>OS の値を読むもの。読めない項目は null。</summary>
internal interface ISystemStatusReader
{
    CpuTimes? Cpu();

    MemoryUsage? Memory();
}

/// <summary>
/// 今の CPU・メモリの使用率。CPU の使用率は時間をあけて 2 回読んだ差で求まるので、聞かれたときに背景で測り始め、
/// 測り終わったら ready で知らせる (キーを処理するスレッドでは待たない)。聞かれない間は測らない。
/// </summary>
/// <param name="ready">測り終わった。thread pool のスレッドで呼ぶ。</param>
internal sealed class SystemStatusSource(ISystemStatusReader reader, Action ready, TimeProvider? time = null)
{
    private sealed record Measurement(SystemUsage Usage, long At);

    // 測り終わった値を「今」の値として出す長さ。ready を受けたフロントが候補を作り直すまでに切れると、測り直し続ける
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private volatile Measurement? _last;
    private int _measuring;

    /// <summary>CPU の時間を 2 回読む間。長いほど値は落ち着くが、候補が出るのが遅れる。Windows・Linux の時間は 10〜16ms 刻みなので、それより十分長くする。</summary>
    public TimeSpan CpuInterval { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>この OS の読み方。読めない OS なら null。</summary>
    public static SystemStatusSource? Create(Action ready)
    {
        ISystemStatusReader? reader =
            OperatingSystem.IsWindows() ? new WindowsSystemStatus()
            : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? new AppleSystemStatus()
            // Android 版は Bionic 向けの Linux としてビルドするので IsLinux になる
            : OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() ? new LinuxSystemStatus()
            : null;
        return reader is null ? null : new SystemStatusSource(reader, ready);
    }

    /// <summary>測り終わったばかりの使用率。無ければ測り始めて null。</summary>
    public SystemUsage? Read()
    {
        if (_last is { } last && _time.GetElapsedTime(last.At) < Fresh) return last.Usage;
        if (Interlocked.Exchange(ref _measuring, 1) == 0) _ = Task.Run(Measure);
        return null;
    }

    private async Task Measure()
    {
        try
        {
            int? percent = null;
            if (reader.Cpu() is { } before)
            {
                await Task.Delay(CpuInterval, _time).ConfigureAwait(false);
                percent = reader.Cpu() is { } after ? Percent(before, after) : null;
            }
            _last = new Measurement(new SystemUsage(percent, reader.Memory()), _time.GetTimestamp());
        }
        catch (Exception ex)
        {
            // 誰も待たない Task なので、ここで残さないと原因が分からない
            Diagnostics.Log.Warn($"CPU・メモリの使用率を読めません: {ex.Message}");
            return;
        }
        finally
        {
            Volatile.Write(ref _measuring, 0);
        }
        ready();
    }

    /// <summary>2 回の間に使われた割合。値が進んでいない・戻った (macOS・iOS の値は 32 ビットで一周する) なら null。</summary>
    private static int? Percent(CpuTimes before, CpuTimes after) =>
        after.Total > before.Total && after.Busy >= before.Busy
            ? (int)Math.Round((after.Busy - before.Busy) * 100.0 / (after.Total - before.Total)) : null;
}
