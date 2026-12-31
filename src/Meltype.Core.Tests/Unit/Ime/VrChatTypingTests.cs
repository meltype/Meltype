// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Concurrent;
using System.Text;
using Meltype.Ime;

namespace Meltype.Tests;

/// <summary>VRChat で変換しながら打っている間だけ「入力中」を見せる (<see cref="VrChatTyping"/>)。</summary>
public static class VrChatTypingTests
{
    private const string On = "/chatbox/typing\0,T\0\0", Off = "/chatbox/typing\0,F\0\0";

    private static string[] Sent(Action<VrChatTyping> act)
    {
        var sent = new List<string>();
        using (var typing = new VrChatTyping(message => sent.Add(Encoding.ASCII.GetString(message)), Timeout.InfiniteTimeSpan)) act(typing);
        return [.. sent];
    }

    [Fact]
    public static void EveryKeystroke_KeepsTheIndicatorOn_UntilClosed() => Assert.Equal([On, On, Off], Sent(typing =>
    {
        typing.Typed("VRChat.exe");
        typing.Typed("VRChat.exe");
        typing.Closed();
    }));

    // VRChat 自身が出している「入力中」を消さない
    [Fact]
    public static void ClosingWithoutTyping_SendsNothing() => Assert.Equal([On, Off], Sent(typing =>
    {
        typing.Closed();
        typing.Typed("VRChat.exe");
        typing.Closed();
        typing.Closed();
    }));

    [Fact]
    public static void Exiting_HidesTheIndicator() => Assert.Equal([On, Off], Sent(typing => typing.Typed("VRChat.exe")));

    [Fact]
    public static void Idling_HidesTheIndicator()
    {
        using var sent = new BlockingCollection<string>();
        using var typing = new VrChatTyping(message => sent.Add(Encoding.ASCII.GetString(message)), TimeSpan.FromMilliseconds(50));
        typing.Typed("VRChat.exe");
        Assert.Equal([On, Off], sent.GetConsumingEnumerable(TestContext.Current.CancellationToken).Take(2));
    }

    [Fact]
    public static void OtherApps_SendNothing() => Assert.Empty(Sent(typing =>
    {
        typing.Typed("Discord.exe");
        typing.Typed("");
        typing.Closed();
    }));
}
