// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Ime;

// 打鍵が通る層: 打鍵 (ImeKey) → キー入力層 (KeyInput・Input/KeyLayer) → ローマ字の英字キー (PressedKey) / かな → 英語の判定 (Composition・Detection) → 変換 …
// キー入力層の後ろの段 (ImeSession.Pipeline のミドルウェア・SessionCore・Composition) には、層の出力 (このファイルの型) だけを渡す。
// 層の出力の型は、キーの位置 (ImeKey.Physical) と元の出来事 (ImeEvent.KeyPressed・KeyReleased) を持たない。前のかな入力は、キーの位置と文字を
// Core のあちこちで混ぜて読んで壊れた (KanaDetector・ScoreEngine の Q/X/V/L・TextSegments の @ など) ので、キーの位置を読むのはキー入力層だけにする。

/// <summary>キー入力層 (<see cref="KeyInput"/>) より後ろの段の、出来事 1 つ分の入力。ミドルウェアは with で書き換えて次のミドルウェアに渡す。</summary>
internal sealed record Turn(SessionEvent Event, SessionCore Core)
{
    /// <summary>この入力欄を受け持つか。</summary>
    public bool Active { get; init; }

    /// <summary>出来事に付いてきた入力欄 (付いていなければ null)。</summary>
    public ImeField? Field { get; init; }

    /// <summary>押したキー。キーを押した出来事でなければ null。</summary>
    public PressedKey? Key => (Event as SessionEvent.Key)?.Pressed;
}

/// <summary>キー入力層の後ろの段に流れる出来事。種類で場合分けするときは <see cref="Match"/> を使う。</summary>
internal abstract record SessionEvent
{
    private SessionEvent() { }

    internal abstract T Match<T>(Cases<T> cases);

    internal readonly record struct Cases<T>
    {
        public required Func<Key, T> Key { get; init; }
        public required Func<Kana, T> Kana { get; init; }
        public required Func<ReplaceLast, T> ReplaceLast { get; init; }
        public required Func<Released, T> Released { get; init; }
        public required Func<Other, T> Other { get; init; }
    }

    /// <summary>キーを押した (ローマ字の英字キー・配列を使わないキー・単独で離した親指キー)。</summary>
    public sealed record Key(PressedKey Pressed) : SessionEvent
    {
        internal override T Match<T>(Cases<T> cases) => cases.Key(this);
    }

    /// <summary>かなの配列で打ったかな。読みとして変換ボックスに入れる。</summary>
    public sealed record Kana(string Text) : SessionEvent
    {
        internal override T Match<T>(Cases<T> cases) => cases.Kana(this);
    }

    /// <summary>
    /// 前に出したかな Previous を Next に打ち直す (か + ゛ → が)。キー入力層は変換ボックスの今の状態を知らないので、
    /// 変換ボックスの最後の読みが Previous でなければ (消した・確定した) Next でなく Otherwise を入れる。
    /// </summary>
    public sealed record ReplaceLast(string Previous, string Next, string Otherwise) : SessionEvent
    {
        internal override T Match<T>(Cases<T> cases) => cases.ReplaceLast(this);
    }

    /// <summary>配列が受け持たないキーを離した。Vk はフロントが送った仮想キーコード、Interrupted は <see cref="ImeKeyRelease.Interrupted"/>。</summary>
    public sealed record Released(int Vk, bool Interrupted) : SessionEvent
    {
        internal override T Match<T>(Cases<T> cases) => cases.Released(this);
    }

    /// <summary>キー以外の出来事。</summary>
    public sealed record Other(ImeEvent.NonKey Event) : SessionEvent
    {
        internal override T Match<T>(Cases<T> cases) => cases.Other(this);
    }
}

/// <summary>
/// キー入力層が出した、押したキー。Vk は正規化した仮想キーコード、Ch は入力する文字 (Unicode のスカラー値。無ければ 0)、
/// Text は複数のスカラーの文字 (<see cref="ImeKey.Text"/>)。
/// </summary>
internal sealed record PressedKey(int Vk, int Ch, string? Text, bool Shift, bool Ctrl, bool Alt, bool Command, bool Repeat)
{
    /// <summary>入力する文字 (無ければ null)。</summary>
    public char? Char => Ch > 0 ? (char)Ch : null;

    public bool Modifier => Ctrl || Alt || Command;

    /// <summary>文字も修飾キーも無いキー。変換ボックスのコマンドのキー (漢字・変換・無変換) を、押したキーによらずに渡すときに使う。</summary>
    public static PressedKey CommandKey(int vk) => new(vk, 0, null, false, false, false, false, false);
}
