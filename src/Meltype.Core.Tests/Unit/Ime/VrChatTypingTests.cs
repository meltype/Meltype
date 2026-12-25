// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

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
        act(new VrChatTyping(message => sent.Add(Encoding.ASCII.GetString(message))));
        return [.. sent];
    }

    [Fact]
    public static void EveryKeystroke_KeepsTheIndicatorOn_UntilStopped() => Assert.Equal([On, On, Off], Sent(typing =>
    {
        typing.Typed("VRChat.exe");
        typing.Typed("VRChat.exe");
        typing.Stop();
    }));

    // VRChat 自身が出している「入力中」を消さない
    [Fact]
    public static void StoppingWithoutTyping_SendsNothing() => Assert.Equal([On, Off], Sent(typing =>
    {
        typing.Stop();
        typing.Typed("VRChat.exe");
        typing.Stop();
        typing.Stop();
    }));

    [Fact]
    public static void OtherApps_SendNothing() => Assert.Empty(Sent(typing =>
    {
        typing.Typed("Discord.exe");
        typing.Typed("");
        typing.Stop();
    }));
}
