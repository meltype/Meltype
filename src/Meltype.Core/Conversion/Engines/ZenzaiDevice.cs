// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Runtime.InteropServices;

namespace Meltype.Conversion.Engines;

/// <summary>Zenzai (llama-server) が計算に使うデバイス。</summary>
public abstract record ZenzaiDevice
{
    private ZenzaiDevice() { }

    public sealed record Cpu : ZenzaiDevice;

    /// <summary>llama-server が選ぶ GPU (外付けがあれば内蔵より優先する)。</summary>
    public sealed record AnyGpu : ZenzaiDevice;

    /// <summary>llama-server の --device に渡す名前 (Vulkan0・CUDA0)。</summary>
    public sealed record Named(string Name) : ZenzaiDevice;
}

/// <summary>
/// Zenzai をどのデバイスに置くかの状態。設定で固定していなければ GPU から始め、遅ければもう片方に移す。
/// 速度は、読み 1 文字あたりの時間 (ms)。1 回の時間は読みの長さにほぼ比例するので、長さの違う読みで測った速度どうしを比べられる。
/// </summary>
public abstract record ZenzaiPlacement(ZenzaiDevice Device)
{
    /// <summary>Device に固定する (設定で決めた・GPU を使えなかった)。</summary>
    public sealed record Fixed(ZenzaiDevice Device) : ZenzaiPlacement(Device);

    /// <param name="CpuPace">CPU が遅くて GPU に移したときの CPU の速度。まだ CPU で動かしていなければ null。</param>
    public sealed record OnGpu(double? CpuPace) : ZenzaiPlacement(new ZenzaiDevice.AnyGpu());

    /// <param name="GpuPace">GPU が遅くて CPU に移したときの GPU の速度。</param>
    public sealed record OnCpu(double GpuPace) : ZenzaiPlacement(new ZenzaiDevice.Cpu());

    /// <summary>設定 (Settings.ZenzaiDevice) の値から、最初の状態を作る。</summary>
    public static ZenzaiPlacement Parse(string? setting) => setting?.Trim() switch
    {
        // Intel の Mac (Rosetta で動く x64 版も) は、GPU (Metal) を使わない
        null or "" => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ? new Fixed(new ZenzaiDevice.Cpu()) : new OnGpu(CpuPace: null),
        var name when name.Equals("CPU", StringComparison.OrdinalIgnoreCase) => new Fixed(new ZenzaiDevice.Cpu()),
        { } name => new Fixed(new ZenzaiDevice.Named(name)),
    };

    /// <summary>
    /// 今のデバイスが遅い (pace) ときの次の状態。もう片方が前に遅かったときの速度より速ければ移さない
    /// (どちらも遅い PC で、移すのを繰り返さずに速い方に落ち着く)。
    /// </summary>
    public ZenzaiPlacement AfterSlow(double pace) => this switch
    {
        OnGpu { CpuPace: var cpu } when cpu is null || pace >= cpu => new OnCpu(pace),
        OnCpu { GpuPace: var gpu } when pace >= gpu => new OnGpu(pace),
        _ => this,
    };

    /// <summary>自動で選んだ GPU を使えなかった (無い・起動しない・途中で落ちた) ときの次の状態。</summary>
    public ZenzaiPlacement AfterGpuFailure() => this is OnGpu ? new Fixed(new ZenzaiDevice.Cpu()) : this;
}
