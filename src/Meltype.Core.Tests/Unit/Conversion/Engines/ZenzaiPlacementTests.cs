// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Meltype.Conversion.Engines;
using Microsoft.Extensions.Time.Testing;

namespace Meltype.Tests;

/// <summary>Zenzai を計算するデバイス (GPU・CPU) の選び方。</summary>
public static class ZenzaiPlacementTests
{
    private static readonly ZenzaiDevice Cpu = new ZenzaiDevice.Cpu(), Gpu = new ZenzaiDevice.AnyGpu();
    private static readonly ZenzaiPlacement Auto = new ZenzaiPlacement.OnGpu(CpuPace: null);

    [Fact]
    public static void Setting_FixesTheDevice_AndEmptyChoosesAutomatically()
    {
        Assert.Equal(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ? Cpu : Gpu, ZenzaiPlacement.Parse("").Device);
        foreach (var (setting, device) in new[] { ("CPU", Cpu), (" cpu ", Cpu), ("Vulkan1", new ZenzaiDevice.Named("Vulkan1")) })
        {
            var placement = ZenzaiPlacement.Parse(setting);
            Assert.Equal(device, placement.Device);
            Assert.Equal(placement, placement.AfterSlow(double.PositiveInfinity));
            Assert.Equal(placement, placement.AfterGpuFailure());
        }
    }

    [Fact]
    public static void SlowDevice_MovesToTheOther_AndSettlesOnTheFasterWhenBothAreSlow()
    {
        var cpu = Auto.AfterSlow(20);
        Assert.Equal(Cpu, cpu.Device);
        Assert.Equal(Cpu, cpu.AfterSlow(15).Device);
        var gpu = cpu.AfterSlow(30);
        Assert.Equal(Gpu, gpu.Device);
        Assert.Equal(Gpu, gpu.AfterSlow(20).Device);
        Assert.Equal(Cpu, gpu.AfterSlow(30).Device);
        // どちらも時間切れなら、もう片方が空いたかもしれないので移す
        Assert.Equal(Gpu, Auto.AfterSlow(double.PositiveInfinity).AfterSlow(double.PositiveInfinity).Device);
    }

    [Fact]
    public static void GpuFailure_KeepsTheCpu()
    {
        var failed = Auto.AfterGpuFailure();
        Assert.Equal(Cpu, failed.Device);
        Assert.Equal(Cpu, failed.AfterSlow(double.PositiveInfinity).Device);
    }

    [Fact]
    public static void ListsGpu_ReadsTheOutputOfTheServer()
    {
        Assert.True(ZenzaiConverter.ListsGpu("Available devices:\n  Vulkan0: Intel(R) Iris(R) Xe Graphics (ADL GT2) (11714 MiB, 7455 MiB free)\n"));
        Assert.True(ZenzaiConverter.ListsGpu("Available devices:\r\n  CUDA0: NVIDIA GeForce RTX 3060 (12287 MiB, 11000 MiB free)\r\n"));
        foreach (var none in new[] { "", "Available devices:\n", "Available devices:\n  (none)\n" }) Assert.False(ZenzaiConverter.ListsGpu(none), none);
    }

    /// <summary>answer にかかる時間を time で進めて答える llama-server と、それを使う Holder。</summary>
    private sealed class Rig : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly FakeTimeProvider _time = new();
        private int _readings;
        public List<ZenzaiDevice> Created { get; } = [];
        public ZenzaiHolder Holder { get; }
        public TimeSpan Takes { get; set; }
        public int Status { get; set; } = 200;

        public Rig()
        {
            // 使われていないポートを OS に選ばせる
            using (var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                socket.Start();
                Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/");
            }
            _listener.Prefixes.Add(Endpoint.ToString());
            _listener.Start();
            Task.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        var context = _listener.GetContext();
                        new StreamReader(context.Request.InputStream).ReadToEnd();
                        _time.Advance(Takes);
                        try
                        {
                            context.Response.StatusCode = Status;
                            context.Response.OutputStream.Write(Encoding.UTF8.GetBytes("data: {\"content\":\"橋\",\"stop\":false}\n\ndata: {\"content\":\"\",\"stop\":true}\n\n"));
                            context.Response.Close();
                        }
                        // 時間切れで Zenzai が先に切った
                        catch (Exception ex) when (ex is HttpListenerException or IOException) { }
                    }
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { }
            });
            Holder = new ZenzaiHolder((_, _, device) => { Created.Add(device); return new ZenzaiConverter(Endpoint, _time); }, _time);
        }

        private Uri Endpoint { get; }

        public void Advance(TimeSpan time) => _time.Advance(time);

        /// <summary>毎回違う読みを、上限を付けて times 回変換して、今のデバイスを返す。時間切れの後は休むので、休み終わるまで進める。</summary>
        public ZenzaiDevice? Convert(int times, string? setting = "")
        {
            for (var i = 0; i < times; i++)
            {
                if (Holder.Get("server", "model", setting) is not { } zenzai) continue;
                using var late = new CancellationTokenSource(EngineConverter.DefaultBudget, _time);
                zenzai.AnswerAsync("はし" + new string('の', ++_readings % 40), null, late.Token, default).GetAwaiter().GetResult();
                if (late.IsCancellationRequested) _time.Advance(ZenzaiConverter.Pause);
            }
            return Holder.Get("server", "model", setting) is null ? null : Created[^1];
        }

        public void Dispose()
        {
            Holder.Dispose();
            _listener.Close();
        }
    }

    [Fact]
    public static void Holder_MovesAfterConsecutiveSlowAnswers_NotAfterOne()
    {
        if (OperatingSystem.IsMacOS()) return;
        using var rig = new Rig { Takes = ZenzaiConverter.SlowAnswer + TimeSpan.FromMilliseconds(1) };
        Assert.Equal(Gpu, rig.Convert(ZenzaiConverter.SlowAnswers - 1));
        rig.Takes = TimeSpan.FromMilliseconds(50);
        Assert.Equal(Gpu, rig.Convert(1));
        rig.Takes = ZenzaiConverter.SlowAnswer + TimeSpan.FromMilliseconds(1);
        Assert.Equal(Gpu, rig.Convert(ZenzaiConverter.SlowAnswers - 1));
        Assert.Equal(Cpu, rig.Convert(1));
    }

    [Fact]
    public static void Holder_MovesAfterConsecutiveTimeouts_NotAfterOne()
    {
        if (OperatingSystem.IsMacOS()) return;
        using var rig = new Rig { Takes = TimeSpan.FromMilliseconds(1500) };
        Assert.Equal(Gpu, rig.Convert(ZenzaiConverter.SlowAnswers - 1));
        rig.Takes = TimeSpan.FromMilliseconds(50);
        Assert.Equal(Gpu, rig.Convert(1));
        rig.Takes = TimeSpan.FromMilliseconds(1500);
        Assert.Equal(Gpu, rig.Convert(ZenzaiConverter.SlowAnswers - 1));
        Assert.Equal(Cpu, rig.Convert(1));
    }

    [Fact]
    public static void Holder_GpuThatFails_IsReplacedByTheCpuWithoutWaiting()
    {
        if (OperatingSystem.IsMacOS()) return;
        using var rig = new Rig { Status = 500 };
        Assert.Equal(Cpu, rig.Convert(3));
        // CPU も使えなければ、これまでどおり待つ
        Assert.Null(rig.Convert(3));
        rig.Advance(ZenzaiHolder.RetryAfter);
        Assert.Equal(Cpu, rig.Convert(0));
    }

    [Fact]
    public static void Holder_FixedDevice_DoesNotMove()
    {
        using var rig = new Rig { Takes = TimeSpan.FromMilliseconds(1500) };
        Assert.Equal(new ZenzaiDevice.Named("Vulkan0"), rig.Convert(1, "Vulkan0"));
        rig.Convert(ZenzaiConverter.SlowAnswers, "Vulkan0");
        Assert.Single(rig.Created);
        Assert.Equal(Cpu, rig.Convert(1, "CPU"));
    }

    [Fact]
    public static void Gpu_IsReadyOnlyAfterTheShadersAreCompiled()
    {
        // シェーダーのコンパイル (要求への応答が返らない間) が終わるまで、使えることにしない。CPU ではコンパイルが無いので待たない
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        using var app = new TempDirectory();
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = app.Write("llama-server", $"#!/bin/sh\nif [ \"$1\" = --list-devices ]; then echo '  Vulkan0: GPU (1 MiB, 1 MiB free)'; exit; fi\necho 'listening on http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}'\nexec sleep 120\n");
        File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = app.Write("model.gguf", "");

        using var cpu = new ZenzaiConverter(server, model, Cpu, app.File("zenzai-servers"));
        cpu.WarmUp();
        Assert.True(SpinWait.SpinUntil(() => cpu.IsReady, 5000), "CPU はすぐに使える");
        Assert.False(listener.Pending());

        using var gpu = new ZenzaiConverter(server, model, Gpu, app.File("zenzai-servers"));
        gpu.WarmUp();
        for (var i = 0; i < ZenzaiConverter.PreparedTokens.Length; i++)
        {
            using var client = listener.AcceptTcpClient();
            Assert.False(gpu.IsReady);
            var stream = client.GetStream();
            // 本文を読み切らずに閉じると、接続がリセットされて応答が届かないことがある
            var request = new StringBuilder();
            for (var buffer = new byte[4096]; !request.ToString().EndsWith('}');) request.Append(Encoding.UTF8.GetString(buffer, 0, stream.Read(buffer)));
            stream.Write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8);
        }
        Assert.True(SpinWait.SpinUntil(() => gpu.IsReady, 5000));
        Assert.False(gpu.GaveUp);
    }

    [Fact]
    public static void Holder_WithoutAGpu_StaysOnTheCpu()
    {
        // GPU の無い llama-server (偽物) は、止めずにそのまま CPU で使う
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        using var app = new TempDirectory();
        var server = app.Write("llama-server", $"#!/bin/sh\nif [ \"$1\" = --list-devices ]; then echo 'Available devices:'; echo '  (none)'; exit; fi\necho \"$*\" >> '{app.File("args")}'\necho 'listening on http://127.0.0.1:1'\nexec sleep 120\n");
        File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = app.Write("model.gguf", "");
        var created = 0;
        using var holder = new ZenzaiHolder((s, m, device) => { created++; return new ZenzaiConverter(s, m, device, app.File("zenzai-servers")); });
        var zenzai = holder.Get(server, model)!;
        zenzai.WarmUp();
        // 偽の llama-server を本当に起動するので、本物の時間で待つ
        Assert.True(SpinWait.SpinUntil(() => zenzai.IsReady, 5000));
        Assert.Same(zenzai, holder.Get(server, model));
        Assert.Contains("--device none", File.ReadAllText(app.File("args")));
        Assert.Equal(1, created);
    }
}
