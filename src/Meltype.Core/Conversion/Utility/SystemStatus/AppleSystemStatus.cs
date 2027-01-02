// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Meltype.Conversion.Utility.SystemStatus;

/// <summary>macOS と iOS。どちらも同じ Mach の API (mach/mach_host.h) で、機械全体の値を読む。</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal sealed class AppleSystemStatus : ISystemStatusReader
{
    private const string LibSystem = "/usr/lib/libSystem.dylib";
    private const int HostCpuLoadInfo = 3;
    private const int HostVmInfo64 = 4;

    // mach_host_self は呼ぶたびに port の参照を増やすので、1 回だけ呼ぶ
    private readonly uint _host = mach_host_self();

    public CpuTimes? Cpu()
    {
        // CPU_STATE_USER・SYSTEM・IDLE・NICE の順
        var ticks = new uint[4];
        var count = (uint)ticks.Length;
        if (host_statistics(_host, HostCpuLoadInfo, ticks, ref count) != 0) return null;
        var busy = (ulong)ticks[0] + ticks[1] + ticks[3];
        return new CpuTimes(busy, busy + ticks[2]);
    }

    public MemoryUsage? Memory()
    {
        var count = (uint)(Marshal.SizeOf<VmStatistics>() / sizeof(uint));
        nuint size = sizeof(ulong);
        if (host_statistics64(_host, HostVmInfo64, out var vm, ref count) != 0 || host_page_size(_host, out var page) != 0 ||
            sysctlbyname("hw.memsize\0"u8.ToArray(), out var total, ref size, 0, 0) != 0) return null;
        // アクティビティモニタの「使用済みメモリ」と同じ: アプリのメモリ (いつでも捨てられる分を除く) + 確保されているメモリ + 圧縮
        var pages = (ulong)vm.Internal - vm.Purgeable + vm.Wired + vm.Compressor;
        return new MemoryUsage(pages * page, total);
    }

    /// <summary>vm_statistics64 (rev1 の大きさ。OS は、渡した大きさの版までを埋める)。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    private struct VmStatistics
    {
        [FieldOffset(12)] public uint Wired;
        [FieldOffset(88)] public uint Purgeable;
        [FieldOffset(128)] public uint Compressor;
        [FieldOffset(140)] public uint Internal;
    }

    [DllImport(LibSystem)] private static extern uint mach_host_self();
    [DllImport(LibSystem)] private static extern int host_statistics(uint host, int flavor, [Out] uint[] info, ref uint count);
    [DllImport(LibSystem)] private static extern int host_statistics64(uint host, int flavor, out VmStatistics info, ref uint count);
    [DllImport(LibSystem)] private static extern int host_page_size(uint host, out nuint size);
    [DllImport(LibSystem)] private static extern int sysctlbyname(byte[] name, out ulong value, ref nuint size, nint newValue, nuint newSize);
}
