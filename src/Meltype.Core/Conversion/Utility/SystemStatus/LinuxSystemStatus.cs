// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Globalization;

namespace Meltype.Conversion.Utility.SystemStatus;

/// <summary>Linux と Android。Android 8 以降は、アプリから /proc/stat を読めない (/proc/meminfo は読める) ので、メモリだけになる。</summary>
internal sealed class LinuxSystemStatus : ISystemStatusReader
{
    public CpuTimes? Cpu()
    {
        try
        {
            return ParseCpu(File.ReadLines("/proc/stat").FirstOrDefault() ?? "");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public MemoryUsage? Memory() => ParseMemory(File.ReadLines("/proc/meminfo"));

    /// <summary>/proc/stat の 1 行目 (cpu user nice system idle iowait irq softirq steal guest guest_nice)。</summary>
    internal static CpuTimes? ParseCpu(string line)
    {
        // guest・guest_nice は user・nice に含まれるので、steal までの 8 つを足す
        if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["cpu", .. { Length: >= 8 } fields]) return null;
        var times = fields[..8].Select(f => ulong.Parse(f, CultureInfo.InvariantCulture)).ToArray();
        var total = times.Aggregate((a, b) => a + b);
        // iowait は、入出力を待っている間の暇な時間
        return new CpuTimes(total - times[3] - times[4], total);
    }

    /// <summary>/proc/meminfo の行 (MemTotal: 16316412 kB)。すぐ空けられるキャッシュは使用量に入れない (free と同じ)。</summary>
    internal static MemoryUsage? ParseMemory(IEnumerable<string> lines)
    {
        var bytes = lines.Select(l => l.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f is ["MemTotal" or "MemAvailable", _, "kB"])
            .ToDictionary(f => f[0], f => ulong.Parse(f[1], CultureInfo.InvariantCulture) * 1024);
        return bytes.TryGetValue("MemTotal", out var total) && bytes.TryGetValue("MemAvailable", out var available)
            ? new MemoryUsage(total - available, total) : null;
    }
}
