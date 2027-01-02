// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Meltype.Conversion.Utility.SystemStatus;

[SupportedOSPlatform("windows")]
internal sealed class WindowsSystemStatus : ISystemStatusReader
{
    public CpuTimes? Cpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        // kernel は idle を含む
        var total = kernel + user;
        return new CpuTimes(total - idle, total);
    }

    public MemoryUsage? Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? new MemoryUsage(status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical) : null;
    }

    /// <summary>MEMORYSTATUSEX</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    // FILETIME (下位 32 ビット・上位 32 ビット) は、リトルエンディアンの ulong と同じ並び
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
