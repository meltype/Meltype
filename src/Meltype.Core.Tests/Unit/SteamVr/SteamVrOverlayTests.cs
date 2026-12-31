// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Meltype.SteamVr;

namespace Meltype.Tests;

/// <summary>SteamVR への接続と表示 (<see cref="SteamVrOverlay"/>)。openvr_api.dll の代わりに、呼ばれた順を記録する関数表を渡す。</summary>
public static class SteamVrOverlayTests
{
    [Fact]
    public static void ShowsWhileTheBoxIsVisible_AndDisconnectsOnExit()
    {
        using var steamVr = new FakeSteamVr();
        using (var overlay = steamVr.Open())
        {
            overlay.Show();
            steamVr.WaitFor("show");
            overlay.Show(); // 続けて打つ
            steamVr.WaitFor("place");
            overlay.Hide();
            steamVr.WaitFor("hide");
        }
        Assert.Equal(["init", "create", "image 2x1 1,2,3,255", "place", "show", "image 2x1 1,2,3,255", "place", "hide", "shutdown"], steamVr.Calls);
    }

    [Fact]
    public static void GrippingTheBox_AttachesItToTheController()
    {
        using var steamVr = new FakeSteamVr();
        using var overlay = steamVr.Open();
        overlay.Show();
        steamVr.WaitFor("show");
        steamVr.Grip = true;
        steamVr.WaitFor("attach 1");
        steamVr.Grip = false;
        steamVr.WaitFor("place");
    }

    [Fact]
    public static void SteamVrQuitting_DisconnectsWithoutAnyTyping()
    {
        using var steamVr = new FakeSteamVr();
        using var overlay = steamVr.Open();
        overlay.Show();
        steamVr.WaitFor("show");
        overlay.Hide();
        steamVr.Quit = true;
        steamVr.WaitFor("shutdown");
    }

    [Fact]
    public static void SteamVrNotRunning_IsNotSearchedOnEveryKeystroke()
    {
        var searched = 0;
        using (var overlay = new SteamVrOverlay(() => Assert.Fail("つながっていないのに画像を頼んだ"), () => { searched++; return null; }))
        {
            for (var i = 0; i < 10; i++) overlay.Show();
            overlay.Hide();
        }
        Assert.Equal(1, searched);
    }

    /// <summary>原点で正面を向いたヘッドセットと、変換ボックスの所にある 1 番のコントローラー。</summary>
    private sealed unsafe class FakeSteamVr : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint Init(int* error, int type, byte* info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Shutdown();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint GetInterface(byte* version, int* error);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetPoses(int origin, float seconds, OpenVr.Pose* poses, uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetClass(uint device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate byte PollEvent(OpenVr.Event* e, uint size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate byte GetState(uint device, OpenVr.ControllerState* state, uint size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Create(byte* key, byte* name, ulong* handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetNumber(ulong handle, float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Place(ulong handle, int origin, float* matrix);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Attach(ulong handle, uint device, float* matrix);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Toggle(ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetRaw(ulong handle, byte* pixels, uint width, uint height, uint bytes);

        // 関数の数は OpenVR 2.15.6 の headers/openvr_capi.h
        private readonly nint* _system = (nint*)NativeMemory.AllocZeroed(51, (nuint)sizeof(nint));
        private readonly nint* _overlay = (nint*)NativeMemory.AllocZeroed(82, (nuint)sizeof(nint));
        // 関数のポインターを使っている間、GC に回収させない
        private readonly List<Delegate> _alive = [];
        private readonly Dictionary<string, nint> _exports;
        private readonly BlockingCollection<string> _arrived = [];
        private volatile bool _grip, _quit;

        public ConcurrentQueue<string> Calls { get; } = [];
        public bool Grip { set => _grip = value; }
        public bool Quit { set => _quit = value; }

        public FakeSteamVr()
        {
            _exports = new()
            {
                ["VR_InitInternal2"] = Pointer<Init>((error, _, _) => { *error = 0; Record("init"); return 1; }),
                ["VR_ShutdownInternal"] = Pointer<Shutdown>(() => Record("shutdown")),
                ["VR_GetGenericInterface"] = Pointer<GetInterface>((version, error) =>
                {
                    *error = 0;
                    return Marshal.PtrToStringUTF8((nint)version) switch
                    {
                        "FnTable:IVRSystem_026" => (nint)_system,
                        "FnTable:IVROverlay_028" => (nint)_overlay,
                        _ => 0,
                    };
                }),
            };
            _system[12] = Pointer<GetPoses>((_, _, poses, count) =>
            {
                new Span<OpenVr.Pose>(poses, (int)count).Clear();
                OpenVr.ToOpenVr(Matrix4x4.Identity, poses[0].DeviceToAbsolute);
                OpenVr.ToOpenVr(Matrix4x4.CreateTranslation(0, -0.05f, -0.55f), poses[1].DeviceToAbsolute);
                poses[0].IsValid = poses[1].IsValid = 1;
            });
            _system[20] = Pointer<GetClass>(device => device == 0 ? 1 : 2);
            _system[30] = Pointer<PollEvent>((e, _) =>
            {
                if (!_quit) return 0;
                _quit = false;
                e->Type = 700;
                return 1;
            });
            _system[37] = Pointer<GetState>((_, state, _) =>
            {
                *state = default;
                if (_grip) state->Pressed = 1ul << 2;
                return 1;
            });
            _overlay[1] = Pointer<Create>((_, _, handle) => { *handle = 1; return Record("create"); });
            _overlay[16] = _overlay[22] = Pointer<SetNumber>((_, _) => 0);
            _overlay[33] = Pointer<Place>((_, _, _) => Record("place"));
            _overlay[35] = Pointer<Attach>((_, device, _) => Record($"attach {device}"));
            _overlay[43] = Pointer<Toggle>(_ => Record("show"));
            _overlay[44] = Pointer<Toggle>(_ => Record("hide"));
            _overlay[62] = Pointer<SetRaw>((_, pixels, width, height, _) =>
                Record($"image {width}x{height} {string.Join(",", new Span<byte>(pixels, 4).ToArray())}"));
        }

        public SteamVrOverlay Open()
        {
            SteamVrOverlay? overlay = null;
            var frame = new OverlayFrame([1, 2, 3, 255, 4, 5, 6, 255], 2, 1, 1, 1);
            return overlay = new SteamVrOverlay(() => overlay!.Draw(frame), () => OpenVr.Connect(name => _exports[name]));
        }

        /// <summary>前に待った呼び出しの後に、call が呼ばれるまで待つ。</summary>
        public void WaitFor(string call)
        {
            while (_arrived.TryTake(out var arrived, TimeSpan.FromSeconds(10)))
            {
                if (arrived == call) return;
            }
            Assert.Fail($"{call} が呼ばれない: {string.Join(" / ", Calls)}");
        }

        private int Record(string call)
        {
            Calls.Enqueue(call);
            _arrived.Add(call);
            return 0;
        }

        private nint Pointer<T>(T function) where T : Delegate
        {
            _alive.Add(function);
            return Marshal.GetFunctionPointerForDelegate(function);
        }

        public void Dispose()
        {
            NativeMemory.Free(_system);
            NativeMemory.Free(_overlay);
            _arrived.Dispose();
        }
    }
}
