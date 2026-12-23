// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.MozcZenzaiEngine;

/// <summary>
/// Mozc の変換エンジン。<see cref="MozcConverter"/> が 1 つずつ順に呼ぶ (同時には呼ばない)。
/// デスクトップは同梱の mozc_server (<see cref="MozcServer"/>)、Android はアプリのプロセスの Mozc を JNI のコールバックで呼ぶ (Meltype.Core.CApi)。
/// エンジンが動かない・止まった・答えないのは普通に起こるので、例外ではなく戻り値 (false・null) で返す。
/// </summary>
public interface IMozcEngine : IDisposable
{
    /// <summary>エンジンがあるか (動かせるかは使ってみるまで分からない)。</summary>
    bool IsInstalled { get; }

    /// <summary>動いていなければ動かす。動かせなければ false (理由はログに書く)。</summary>
    bool Start();

    /// <summary>
    /// 読みを変換した文節ごとの読み・候補 (多い順)・最初の候補がユーザー辞書の語を含むか (活用した形も)。
    /// context は前の文字列 (無ければ空)。変換できない読みは空、答えなければ null。
    /// </summary>
    IReadOnlyList<(string Reading, IReadOnlyList<string> Candidates, bool UserWord)>? Convert(string context, string reading);

    /// <summary>
    /// <see cref="Sentences"/> で文全体の候補を返せるか。返せないエンジンには頼まない
    /// (Android のアプリのプロセスの Mozc には、文全体の候補を返す命令を足すパッチを当てていない)。
    /// </summary>
    bool HasSentences { get; }

    /// <summary>
    /// 読み全体を変換した文の候補 (よい順に max まで)。文ごとに、文節の読みと文字の並び。同じ文字の列の文は 1 つにまとめてある。
    /// 前の文脈は使わない。変換できない読み・命令を受け付けない Mozc (パッチの前の mozc_server) は空、答えなければ null。
    /// </summary>
    IReadOnlyList<IReadOnlyList<(string Reading, string Text)>>? Sentences(string reading, int max);

    /// <summary>漢字かな混じりの文字列の読み (ひらがな)。読めなければ空、答えなければ null。</summary>
    string? Reading(string text);

    /// <summary>
    /// ユーザー辞書の語 (読み・語・品詞) をすべて入れ替える。品詞は Mozc の品詞名か、ほかの日本語入力の品詞名 (<see cref="MozcPos"/>)。
    /// 変換に使えるようになったら true、受け取れない (送り直しても同じ) なら false、答えなければ null。
    /// </summary>
    bool? SetUserDictionary(IReadOnlyList<(string Reading, string Word, string Pos)> words);

    /// <summary>やり取りに失敗した。動いているエンジンを止め、次の <see cref="Start"/> で動かし直す。</summary>
    void Reset();

    /// <summary>エンジンを起動した回数。起動し直したエンジンは、前に送ったユーザー辞書を持っていない。</summary>
    int Launches { get; }

    /// <summary>エンジンが使っているメモリ (計測用。分からなければ 0)。</summary>
    long WorkingSet { get; }
}
