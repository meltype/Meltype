// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Composition;
using Meltype.Config;

namespace Meltype.Tests;

public static class TipPipeTests
{
    [StaFact]
    public static void TipConnection_OwnsOnlyThreadsOfTheClientProcess()
    {
        using var invoker = new Control();
        invoker.CreateControl();
        using var runtime = TestRuntime.Create();
        using var composition = new Composition.CompositionService(invoker, runtime, () => new Settings());
        using var server = new Tip.TipServer(invoker, composition, environment => composition.CreateHost(environment, () => new Settings()));
        var own = server.Connect("harness", (uint)Environment.ProcessId);
        Assert.True(own.OwnsThread(Native.GetCurrentThreadId()), "同じプロセスのスレッドは受け付ける");
        Assert.False(own.OwnsThread(0), "スレッド 0 は受け付けない");
        Assert.False(own.OwnsThread(uint.MaxValue), "存在しないスレッドは受け付けない");
        var other = server.Connect("harness", 0);
        Assert.False(other.OwnsThread(Native.GetCurrentThreadId()), "プロセスが分からないつながりは受け付けない");
    }
}
