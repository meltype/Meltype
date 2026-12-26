// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using Meltype.Libraries.Chars;

namespace Meltype.Tests;

public static class KanaCharsTests
{
    [Fact]
    public static void Combine_AttachesSoundMarks()
    {
        // 濁点 (゛) と半濁点 (゜) は、付けられる直前のかなに付けて 1 文字にする。カタカナと踊り字 (ゝ) にも付く
        Assert.Equal('が', KanaChars.Combine('か', '゛'));
        Assert.Equal('ば', KanaChars.Combine('は', '゛'));
        Assert.Equal('ゔ', KanaChars.Combine('う', '゛'));
        Assert.Equal('ガ', KanaChars.Combine('カ', '゛'));
        Assert.Equal('ゞ', KanaChars.Combine('ゝ', '゛'));
        Assert.Equal('ぱ', KanaChars.Combine('は', '゜'));
        Assert.Equal('パ', KanaChars.Combine('ハ', '゜'));
    }

    [Fact]
    public static void Combine_ReturnsNullWhenTheMarkDoesNotFit()
    {
        // 付かない組 (あ + ゛・か + ゜) と、濁点・半濁点でない文字は null
        Assert.Null(KanaChars.Combine('あ', '゛'));
        Assert.Null(KanaChars.Combine('か', '゜'));
        Assert.Null(KanaChars.Combine('か', 'ー'));
    }
}
