// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;

namespace Meltype.Tests;

/// <summary>
/// 辞書・学習を関数で渡す <see cref="IAnswerContext"/>。Surrounding は文脈の手がかりに渡す前の文字、Following はキャレットの後ろ、
/// PrecedingText はキャレットの前の文字、TypedLetterOrDigit は打ったものに英数字があるか。
/// </summary>
internal sealed record AnswerContext(
    string Surrounding, string Following, string PrecedingText, bool TypedLetterOrDigit,
    Func<string, string, string, string?> ContextRule, Func<string, string?> Learned,
    Func<string, bool> IsListedReading, Func<string, string, string?, string?>? ContextualLearned = null,
    Func<string, string, string?, string?, IReadOnlyList<(string Text, double Score)>>? ContextualRanked = null,
    Func<string, bool>? HasContextRule = null,
    Func<string, bool>? HasContextualLearning = null,
    Func<string>? LazySurrounding = null,
    Func<string, IReadOnlyList<(string Reading, string Text)>?>? BoundaryLearned = null) : IAnswerContext
{
    string IAnswerContext.FollowingText => Following;

    bool IAnswerContext.HasLearnedBoundaries => BoundaryLearned is not null;

    IReadOnlyList<(string Reading, string Text)>? IAnswerContext.LearnedBoundariesFor(string reading) => BoundaryLearned?.Invoke(reading);

    string IAnswerContext.SurroundingText() => LazySurrounding?.Invoke() ?? Surrounding;

    bool IAnswerContext.HasListedReading(string reading) => IsListedReading(reading);

    // 当たり判定を渡していないときは、すべての読みに当たる (書く側が見張りの関数を書かなくてよい)
    bool IAnswerContext.HasContextRuleFor(string reading) => HasContextRule is null || HasContextRule(reading);

    bool IAnswerContext.HasContextualLearningOf(string reading) =>
        (ContextualRanked is not null || ContextualLearned is not null) && (HasContextualLearning is null || HasContextualLearning(reading));

    string? IAnswerContext.RuleFor(string reading, string surrounding, string candidate) => ContextRule(reading, surrounding, candidate);

    string? IAnswerContext.LearnedFor(string reading) => Learned(reading);

    string? IAnswerContext.ContextualLearnedFor(string reading, string beforeClauses, string? engineText) =>
        ContextualLearned?.Invoke(reading, beforeClauses, engineText);

    IReadOnlyList<(string Text, double Score)>? IAnswerContext.ContextualRankedFor(string reading, string beforeClauses, string? engineText, string? afterClauses) =>
        ContextualRanked?.Invoke(reading, beforeClauses, engineText, afterClauses);
}
