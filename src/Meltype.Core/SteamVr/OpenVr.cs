// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Meltype.SteamVr;

/// <summary>位置の分かっているコントローラー。</summary>
internal readonly record struct Controller(uint Device, Matrix4x4 Pose, bool Grip);

/// <summary>
/// 起動中の SteamVR への接続と、1 枚のオーバーレイ。OpenVR の C の関数表を直接呼ぶ。
/// 関数表の番号・構造体・定数は OpenVR 2.15.6 の headers/openvr_capi.h (IVRSystem_026・IVROverlay_028) に合わせている。
/// SteamVR は古い版の関数表も渡すので、SteamVR が新しくなっても版を上げなくてよい。
/// </summary>
internal sealed unsafe class OpenVr : IDisposable
{
    private const uint MaxDevices = 64; // k_unMaxTrackedDeviceCount
    private const int Standing = 1; // TrackingUniverseStanding
    private const int ControllerClass = 2; // TrackedDeviceClass_Controller
    private const ulong GripButton = 1ul << 2; // k_EButton_Grip
    private const uint QuitEvent = 700; // VREvent_Quit

    /// <summary>TrackedDevicePose_t</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Pose
    {
        public fixed float DeviceToAbsolute[12];
        public fixed float Velocities[6];
        public int TrackingResult;
        public byte IsValid, IsConnected;
    }

    /// <summary>VRControllerState_t</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ControllerState
    {
        public uint Packet;
        public ulong Pressed, Touched;
        public fixed float Axes[10];
    }

    /// <summary>VREvent_t。種類のほかは読まない。</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    internal struct Event
    {
        public uint Type;
    }

    private readonly nint* _system, _overlay;
    private readonly delegate* unmanaged[Cdecl]<void> _shutdown;
    private readonly nint _library;
    private readonly ulong _handle;

    /// <summary>
    /// 起動中の SteamVR につなぐ。起動していない・まだ準備中なら null (SteamVR を起動はしない)。
    /// openvr_api.dll は同梱せず、起動中の SteamVR のものを読む。
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static OpenVr? ConnectToRunning()
    {
        // 管理者として動いているときに、ふつうの権限のプログラムが用意したかもしれない DLL を読み込まない
        if (Environment.IsPrivilegedProcess) return null;
        if (RunningServerPath() is not { } server) return null;
        var library = NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(server)!, "openvr_api.dll"));
        OpenVr? connected = null;
        try
        {
            return connected = Connect(name => NativeLibrary.GetExport(library, name), library);
        }
        finally
        {
            if (connected is null) NativeLibrary.Free(library);
        }
    }

    private static string? RunningServerPath()
    {
        using var self = Process.GetCurrentProcess();
        string? path = null;
        foreach (var process in Process.GetProcessesByName("vrserver"))
        {
            using (process)
            {
                if (path is null && process.SessionId == self.SessionId) path = process.MainModule?.FileName;
            }
        }
        return path;
    }

    internal static OpenVr? Connect(Func<string, nint> export, nint library = 0)
    {
        const int background = 3; // VRApplication_Background: SteamVR が起動していなければ、起動せずに失敗する
        var error = 0;
        _ = ((delegate* unmanaged[Cdecl]<int*, int, byte*, uint>)export("VR_InitInternal2"))(&error, background, null);
        if (error != 0) return null;
        var shutdown = (delegate* unmanaged[Cdecl]<void>)export("VR_ShutdownInternal");
        try
        {
            return new OpenVr((delegate* unmanaged[Cdecl]<byte*, int*, nint>)export("VR_GetGenericInterface"), shutdown, library);
        }
        catch
        {
            shutdown();
            throw;
        }
    }

    private OpenVr(delegate* unmanaged[Cdecl]<byte*, int*, nint> getInterface, delegate* unmanaged[Cdecl]<void> shutdown, nint library)
    {
        _system = Interface(getInterface, "FnTable:IVRSystem_026\0"u8);
        _overlay = Interface(getInterface, "FnTable:IVROverlay_028\0"u8);
        _shutdown = shutdown;
        _library = library;
        ulong handle;
        fixed (byte* key = "moe.meltype.composition\0"u8, name = "Meltype\0"u8)
            Check(((delegate* unmanaged[Stdcall]<byte*, byte*, ulong*, int>)_overlay[1])(key, name, &handle));
        _handle = handle;
    }

    private static nint* Interface(delegate* unmanaged[Cdecl]<byte*, int*, nint> getInterface, ReadOnlySpan<byte> version)
    {
        var error = 0;
        fixed (byte* p = version)
        {
            var table = (nint*)getInterface(p, &error);
            return error == 0 && table != null ? table : throw new NotSupportedException($"関数表が無い (エラー {error})");
        }
    }

    /// <summary>SteamVR が終了しようとしているか。つないだままだと、SteamVR が Meltype を強制終了することがある。</summary>
    public bool IsQuitting()
    {
        Event e;
        while (((delegate* unmanaged[Stdcall]<Event*, uint, byte>)_system[30])(&e, (uint)sizeof(Event)) != 0)
        {
            if (e.Type == QuitEvent) return true;
        }
        return false;
    }

    /// <summary>ヘッドセット (位置が分からなければ null) と、位置の分かるコントローラーの、今の状態。</summary>
    public (Matrix4x4? Head, List<Controller> Controllers) ReadDevices()
    {
        var poses = stackalloc Pose[(int)MaxDevices];
        ((delegate* unmanaged[Stdcall]<int, float, Pose*, uint, void>)_system[12])(Standing, 0, poses, MaxDevices);
        var controllers = new List<Controller>();
        // 0 番は必ずヘッドセット (k_unTrackedDeviceIndex_Hmd)
        for (var i = 1u; i < MaxDevices; i++)
        {
            if (poses[i].IsValid == 0 || ((delegate* unmanaged[Stdcall]<uint, int>)_system[20])(i) != ControllerClass) continue;
            ControllerState state;
            if (((delegate* unmanaged[Stdcall]<uint, ControllerState*, uint, byte>)_system[37])(i, &state, (uint)sizeof(ControllerState)) == 0) continue;
            controllers.Add(new Controller(i, FromOpenVr(poses[i].DeviceToAbsolute), (state.Pressed & GripButton) != 0));
        }
        return (poses[0].IsValid != 0 ? FromOpenVr(poses[0].DeviceToAbsolute) : null, controllers);
    }

    /// <summary>画像と、その幅 (メートル) を変える。</summary>
    public void SetImage(OverlayFrame frame, float width)
    {
        Check(((delegate* unmanaged[Stdcall]<ulong, float, int>)_overlay[16])(_handle, frame.Opacity));
        Check(((delegate* unmanaged[Stdcall]<ulong, float, int>)_overlay[22])(_handle, width));
        fixed (byte* pixels = frame.Rgba)
            Check(((delegate* unmanaged[Stdcall]<ulong, byte*, uint, uint, uint, int>)_overlay[62])(_handle, pixels, (uint)frame.Width, (uint)frame.Height, 4));
    }

    /// <summary>部屋の中の決まった位置に置く。</summary>
    public void Place(Matrix4x4 transform)
    {
        var matrix = stackalloc float[12];
        ToOpenVr(transform, matrix);
        Check(((delegate* unmanaged[Stdcall]<ulong, int, float*, int>)_overlay[33])(_handle, Standing, matrix));
    }

    /// <summary>コントローラーに付ける。手の動きには SteamVR が追従させる。</summary>
    public void Attach(uint device, Matrix4x4 transform)
    {
        var matrix = stackalloc float[12];
        ToOpenVr(transform, matrix);
        Check(((delegate* unmanaged[Stdcall]<ulong, uint, float*, int>)_overlay[35])(_handle, device, matrix));
    }

    public void Show() => Check(((delegate* unmanaged[Stdcall]<ulong, int>)_overlay[43])(_handle));

    public void Hide() => Check(((delegate* unmanaged[Stdcall]<ulong, int>)_overlay[44])(_handle));

    /// <summary>接続を切る。オーバーレイも消える。</summary>
    public void Dispose()
    {
        _shutdown();
        if (_library != 0) NativeLibrary.Free(_library);
    }

    private static void Check(int error)
    {
        if (error != 0) throw new InvalidOperationException($"オーバーレイのエラー {error}");
    }

    // OpenVR の行列は 3 行 4 列で、列ベクトルに左から掛ける。System.Numerics は行ベクトルに右から掛けるので、転置する
    internal static Matrix4x4 FromOpenVr(float* m) => new(
        m[0], m[4], m[8], 0,
        m[1], m[5], m[9], 0,
        m[2], m[6], m[10], 0,
        m[3], m[7], m[11], 1);

    internal static void ToOpenVr(Matrix4x4 t, float* m)
    {
        (m[0], m[1], m[2], m[3]) = (t.M11, t.M21, t.M31, t.M41);
        (m[4], m[5], m[6], m[7]) = (t.M12, t.M22, t.M32, t.M42);
        (m[8], m[9], m[10], m[11]) = (t.M13, t.M23, t.M33, t.M43);
    }
}
