// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Dictionary;

/// <summary>候補の横に出す注記。Text は出す文字 (注記が無ければ null)。</summary>
public sealed record CandidateNote(string? Text)
{
    public static readonly CandidateNote None = new((string?)null);
    public static readonly CandidateNote HalfWidth = new("半角");
    public static readonly CandidateNote FullWidth = new("全角");
    public static readonly CandidateNote Translation = new("英訳");
    public static readonly CandidateNote Zenzai = new("Zenzai");
}
