// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Dictionary;

/// <summary>候補に付ける注記の種類。</summary>
public enum CandidateNote
{
    None,
    HalfWidth,
    FullWidth,
    Translation,
    Zenzai,

    /// <summary>文脈の手がかり辞書で前に出した候補。</summary>
    Context,

    /// <summary>前に選んだので前に出した候補。</summary>
    Learned,

    /// <summary>変換エンジンの答えの誤りを直した候補。</summary>
    Corrected,
}

public static class CandidateNoteExtensions
{
    /// <summary>注記を表示用の文字列へ変換する。None は null を返す。</summary>
    public static string? ToDisplayText(this CandidateNote note) => note switch
    {
        CandidateNote.None => null,
        CandidateNote.HalfWidth => "半角",
        CandidateNote.FullWidth => "全角",
        CandidateNote.Translation => "英訳",
        CandidateNote.Zenzai => "Zenzai",
        CandidateNote.Context => "文脈",
        CandidateNote.Learned => "学習",
        CandidateNote.Corrected => "補正",
        _ => throw new ArgumentOutOfRangeException(nameof(note), note, "候補の注記が不正です。"),
    };
}
