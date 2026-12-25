// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Ime;

/// <summary>
/// VRChat で変換しながら打っている間、周りの人に「入力中」を見せる。変換中の文字を入力欄に渡さないフロント (Meltype キーボード) が使う。
/// VRChat のチャット欄に直接打ったときと同じく、打っている間は確定をまたいで出し続け、しばらく打たないと消す。
/// VRChat の OSC の /chatbox/typing (https://docs.vrchat.com/docs/osc-as-input-controller) に ON・OFF だけを送り、打った文字は送らない。
/// </summary>
/// <param name="send">OSC のメッセージを <see cref="Port"/> に送る。</param>
public sealed class VrChatTyping(Action<byte[]> send)
{
    /// <summary>VRChat が OSC を受け取る、この PC の UDP のポート (VRChat の既定)。</summary>
    public const int Port = 9000;

    /// <summary>打たなくなってから <see cref="Stop"/> を呼ぶまでの時間。VRChat が「入力中」を自動で消す時間 (https://ask.vrchat.com/t/developer-update-19-august-2022) に合わせる。</summary>
    public const int IdleMs = 5000;

    private bool _typing;

    /// <summary>変換中の文字が変わった。</summary>
    public void Typed(string app)
    {
        if (!app.Equals("VRChat.exe", StringComparison.OrdinalIgnoreCase)) return;
        _typing = true;
        // 出ていても送り直す: VRChat が、OSC で出した「入力中」も自動で消すかもしれない
        send(Message(true));
    }

    /// <summary>しばらく打っていない・チャット欄が閉じた。</summary>
    public void Stop()
    {
        if (!_typing) return;
        _typing = false;
        send(Message(false));
    }

    // OSC 1.0: アドレスと型の文字列を、それぞれ NUL で終えて 4 バイトの倍数にそろえる。真偽値は型 (T・F) だけで表し、引数のバイトは無い
    private static byte[] Message(bool typing) => typing ? [.. "/chatbox/typing\0,T\0\0"u8] : [.. "/chatbox/typing\0,F\0\0"u8];
}
