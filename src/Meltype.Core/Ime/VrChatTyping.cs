// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Net.Sockets;
using System.Threading.Channels;
using Meltype.Diagnostics;

namespace Meltype.Ime;

/// <summary>
/// VRChat で変換しながら打っている間、周りの人に「入力中」を見せる。変換中の文字を入力欄に渡さないフロント (Meltype キーボード) が使う。
/// VRChat のチャット欄に直接打ったときと同じく、打っている間は確定をまたいで出し続け、しばらく打たないと消す。
/// VRChat の OSC の /chatbox/typing (https://docs.vrchat.com/docs/osc-as-input-controller) に ON・OFF だけを送り、打った文字は送らない。
/// フロントは出来事を知らせるだけで、送信と時間の計測は 1 本のタスクが行う (キーを処理するスレッドでは I/O をしない)。
/// </summary>
public sealed class VrChatTyping : IDisposable
{
    /// <summary>VRChat が「入力中」を自動で消す時間 (https://ask.vrchat.com/t/developer-update-19-august-2022) に合わせる。</summary>
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);

    // true: 打った、false: 入力欄が閉じた
    private readonly Channel<bool> _events = Channel.CreateUnbounded<bool>();
    private readonly Task _loop;

    public VrChatTyping() : this(SendToVrChat, Idle) { }

    internal VrChatTyping(Action<byte[]> send, TimeSpan idle) => _loop = Task.Run(() => Run(send, idle));

    /// <summary>変換中にキーを打った。</summary>
    public void Typed(string app)
    {
        if (app.Equals("VRChat.exe", StringComparison.OrdinalIgnoreCase)) _events.Writer.TryWrite(true);
    }

    /// <summary>入力欄が閉じた・ほかのウィンドウに移った。</summary>
    public void Closed() => _events.Writer.TryWrite(false);

    /// <summary>出したままの「入力中」を消し、送り終えるまで待つ (待たずにプロセスが終わると OFF が届かない)。</summary>
    public void Dispose()
    {
        _events.Writer.TryComplete();
        _loop.Wait();
    }

    private async Task Run(Action<byte[]> send, TimeSpan idle)
    {
        var shown = false;
        while (await Next(shown ? idle : Timeout.InfiniteTimeSpan).ConfigureAwait(false) is { } typing)
        {
            // ON は出ていても送り直す: VRChat が、OSC で出した「入力中」も自動で消すかもしれない。
            // OFF は出したときだけ送る: VRChat 自身が出している「入力中」を消さない
            if (typing || shown) send(Message(typing));
            shown = typing;
        }
        if (shown) send(Message(false));
    }

    /// <summary>次の出来事。wait の間に何も無ければ閉じたとみなす。もう来ないなら null。</summary>
    private async Task<bool?> Next(TimeSpan wait)
    {
        using var timeout = new CancellationTokenSource(wait);
        try
        {
            return await _events.Reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false) && _events.Reader.TryRead(out var typing) ? typing : null;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // OSC 1.0: アドレスと型の文字列を、それぞれ NUL で終えて 4 バイトの倍数にそろえる。真偽値は型 (T・F) だけで表し、引数のバイトは無い
    private static byte[] Message(bool typing) => typing ? [.. "/chatbox/typing\0,T\0\0"u8] : [.. "/chatbox/typing\0,F\0\0"u8];

    private static void SendToVrChat(byte[] message)
    {
        try
        {
            using var udp = new UdpClient();
            // この PC の VRChat が OSC を受け取るポート (VRChat の既定)。VRChat の OSC が OFF なら捨てられる
            udp.Send(message, "127.0.0.1", 9000);
        }
        catch (SocketException ex)
        {
            Log.Warn($"VRChat に「入力中」を送れませんでした: {ex.Message}");
        }
    }
}
