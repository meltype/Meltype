// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

namespace Meltype.Composition;

/// <summary>候補の一覧の候補への操作 (<see cref="CompositionController.Candidate"/>)。</summary>
internal abstract record CandidateAction
{
    private CandidateAction() { }

    internal abstract T Match<T>(Cases<T> cases);

    internal readonly record struct Cases<T>
    {
        public required Func<Highlight, T> Highlight { get; init; }
        public required Func<Choose, T> Choose { get; init; }
        public required Func<ChooseAndCommit, T> ChooseAndCommit { get; init; }
    }

    /// <summary>選択を動かすだけ (マウスでなぞった)。入力中の一覧では何もしない。</summary>
    internal sealed record Highlight : CandidateAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Highlight(this);
    }

    /// <summary>選ぶ。入力中の一覧の候補は確定する。</summary>
    internal sealed record Choose : CandidateAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.Choose(this);
    }

    /// <summary>選んで、その文節までを確定する (Android のタップ)。</summary>
    internal sealed record ChooseAndCommit : CandidateAction
    {
        internal override T Match<T>(Cases<T> cases) => cases.ChooseAndCommit(this);
    }
}
