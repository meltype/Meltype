// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.layout.*
import kotlin.test.*

class DigitsAndSymbolsLayoutTest {
    private fun row(layout: KeyboardLayout, row: Int) =
        layout.keys.filter { it.row == row }.sortedBy { it.col }.joinToString("") { it.label }

    private val fullWidth = LayoutId.entries.map(Layouts::of)
    private val split = listOf(FoldSplitLayout.romajiCompact, FoldSplitLayout.englishCompact)
    private val withNumpad = listOf(FoldSplitLayout.romaji, FoldSplitLayout.english)

    @Test fun everyPageHasDigitsOnTopAndTheSameNumberOfRows() {
        for (layout in (fullWidth + split).map { it.withDigitsAndSymbols() }) {
            assertEquals(5, layout.rows)
            assertEquals("1234567890", row(layout, 0))
        }
    }

    @Test fun noKeyIsLostOrOverlapped() {
        for (base in fullWidth + split + withNumpad) {
            val layout = base.withDigitsAndSymbols()
            assertTrue(layout.keys.map { it.action }.containsAll(base.keys.map { it.action }))
            for (row in 0 until layout.rows) {
                val keys = layout.keys.filter { it.row == row }.sortedBy { it.col }
                assertTrue(keys.isNotEmpty())
                keys.zipWithNext { a, b -> assertTrue(a.col + a.width <= b.col + 0.001f, "$a $b") }
            }
        }
    }

    @Test fun everyLetterAndPunctuationKeyHasItsOwnHeldSymbol() {
        for (base in listOf(Layouts.romaji, Layouts.qwerty)) {
            val keys = base.withDigitsAndSymbols().keys.filter {
                it.row > 0 && (it.action is KeyAction.Romaji || it.action is KeyAction.Text)
            }
            assertEquals(keys.size, keys.mapNotNull { it.held }.toSet().size)
        }
        // 分割した配列では、真ん中の g・v・b などが左右の両方にあるので、記号も重なってよい
        for (base in split + withNumpad) {
            val letters = base.withDigitsAndSymbols().keys.filter { it.label.length == 1 && it.label[0] in 'a'..'z' }
            assertTrue(letters.isNotEmpty() && letters.all { it.held != null })
        }
    }

    @Test fun centerNumpadIsNotDoubledAndEmojiBarIsUntouched() {
        for (base in withNumpad) assertEquals(4, base.withDigitsAndSymbols().rows)
        val bar = Layouts.emojiBar(LayoutId.ROMAJI)
        assertSame(bar, bar.withDigitsAndSymbols())
    }
}
