// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Conversion;
using Meltype.Libraries.Chars;

namespace Meltype.Tests;

public static class CandidateWidthTests
{
    [Fact]
    public static void HalfWidth_MatchesStringConversionAcrossEntireBmp()
    {
        for (int code = 0; code <= char.MaxValue; code++)
        {
            var c = (char)code;
            var expected = "。、・「」".IndexOf(c) is >= 0 and var i ? "｡､･｢｣"[i] : TextChars.ToHalfWidth(c.ToString())[0];
            Assert.Equal(expected, ClauseCandidates.HalfWidth(c));
        }
    }
}
