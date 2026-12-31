// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.layout.*
import kotlin.test.*

class LayoutsTest {
    private val layouts = LayoutId.entries.flatMap { listOf(Layouts.of(it), Layouts.of(it, keypad = true)) }
    private fun typed(layout: KeyboardLayout) = layout.keys.mapNotNull { (it.action as? KeyAction.Text)?.text }.sorted().joinToString("")
    private fun names(layout: KeyboardLayout, row: Int) =
        layout.keys.filter { it.row == row }.sortedBy { it.col }.map { it.name }

    @Test fun everyIdHasItsOwnLayout() {
        for (id in LayoutId.entries) {
            assertEquals(id, Layouts.of(id).id)
            assertEquals(id, Layouts.of(id, keypad = true).id)
        }
    }
    @Test fun keypadTypesTheDigitsAndTheMarksOfNumericFieldsDirectly() {
        assertEquals("0123456789-./:+,".toList().sorted().joinToString(""), typed(Layouts.keypad))
    }
    @Test fun keypadKeepsPhoneOrderAndLargerDigitsThanMarks() {
        val digits = Layouts.keypad.keys.filter { it.label.singleOrNull()?.isDigit() == true }
        fun at(label: String) = digits.single { it.label == label }.let { it.row to it.col }
        for ((row, labels) in listOf("123", "456", "789").withIndex()) {
            assertEquals(listOf(row, row, row), labels.map { at("$it").first })
            assertEquals(labels.map { at("$it").second }.sorted(), labels.map { at("$it").second })
        }
        assertEquals(3 to at("8").second, at("0"))
        val side = Layouts.keypad.keys.filter { it.label in listOf("+", "/", ":", ",") }
        assertTrue(side.size == 4 && side.all { it.col == 0f && it.width < digits.minOf { digit -> digit.width } })
    }
    @Test fun keypadHasNoGapsAndKeepsDeleteAndEnterOnTheUsualRows() {
        for (row in 0 until 4) for (step in 0 until 100)
            assertNotNull(Layouts.keypad.keyAt(step / 10f + 0.05f, row + 0.5f), "row $row col ${step / 10f}")
        for (action in listOf(KeyAction.Delete, KeyAction.Enter))
            assertEquals(Layouts.qwerty.keys.single { it.action == action }.row, Layouts.keypad.keys.single { it.action == action }.row)
        for (action in listOf(KeyAction.Back, KeyAction.Switch(LayoutId.SYMBOLS)))
            assertEquals(1, Layouts.keypad.keys.count { it.action == action })
    }
    @Test fun symbolPagesOfferTheKeypadOnlyInFieldsThatHaveOne() {
        for (id in listOf(LayoutId.SYMBOLS, LayoutId.SYMBOLS2)) {
            assertEquals(0, Layouts.of(id).keys.count { it.action == KeyAction.Keypad })
            assertEquals(1, Layouts.of(id, keypad = true).keys.count { it.action == KeyAction.Keypad })
            assertEquals(typed(Layouts.of(id)), typed(Layouts.of(id, keypad = true)))
        }
    }
    @Test fun japaneseAndEnglishQwertyRowsAreStable() {
        assertEquals(listOf("q","w","e","r","t","y","u","i","o","p"), names(Layouts.romaji, 0))
        assertEquals(listOf("a","s","d","f","g","h","j","k","l","ー"), names(Layouts.romaji, 1))
        assertEquals(listOf("シフト","z","x","c","v","b","n","m","削除"), names(Layouts.qwerty, 2))
        assertEquals(listOf("記号","、","空白","。","確定"), names(Layouts.romaji, 3))
        assertEquals(listOf("記号",",","空白",".","確定"), names(Layouts.qwerty, 3))
    }
    @Test fun addressFieldsReplaceOnlyThePunctuationOfTheLetterLayouts() {
        fun replaced(plain: KeyboardLayout, address: KeyboardLayout): List<Pair<KeyAction, KeyAction>> {
            assertEquals(plain.keys.map { listOf(it.col, it.row, it.width) }, address.keys.map { listOf(it.col, it.row, it.width) })
            return plain.keys.zip(address.keys).filter { (a, b) -> a != b }.map { (a, b) -> a.action to b.action }
        }
        fun text(from: String, to: String) = KeyAction.Text(from) to KeyAction.Text(to)
        for (mark in listOf("@", "/")) {
            assertEquals(listOf(text(",", mark)), replaced(Layouts.qwerty, Layouts.of(LayoutId.QWERTY, addressMark = mark)))
            assertEquals(listOf(text("、", mark), text("。", ".")), replaced(Layouts.romaji, Layouts.of(LayoutId.ROMAJI, addressMark = mark)))
            for (id in LayoutId.entries - setOf(LayoutId.QWERTY, LayoutId.ROMAJI)) assertSame(Layouts.of(id), Layouts.of(id, addressMark = mark))
        }
    }
    @Test fun japaneseLettersProduceRomajiEvents() {
        val sent = Layouts.romaji.keys.mapNotNull { (it.action as? KeyAction.Romaji)?.char }.joinToString("")
        assertEquals("qwertyuiopasdfghjkl-zxcvbnm", sent)
    }
    @Test fun supportedLayoutsHaveNonOverlappingKeysAndRepeatOnlyDelete() {
        for (layout in layouts) {
            assertEquals(10f, layout.columns)
            assertEquals(4, layout.rows)
            for (row in 0..3) {
                val keys = layout.keys.filter { row in it.row until it.row + it.rowSpan }.sortedBy { it.col }
                for (i in 0 until keys.lastIndex) assertTrue(keys[i].col + keys[i].width <= keys[i+1].col + 0.001f)
            }
            assertEquals(listOf(KeyAction.Delete), layout.keys.map { it.action }.filter { it.repeats })
        }
    }
    @Test fun symbolPagesAndEmojiReturnUseTheirOrigin() {
        assertEquals("abc", Layouts.backLabel(LayoutId.QWERTY))
        assertEquals("あa", Layouts.backLabel(LayoutId.ROMAJI))
        assertEquals("あa", Layouts.emojiBar(LayoutId.ROMAJI).keys.first().label)
        assertEquals("abc", Layouts.emojiBar(LayoutId.QWERTY).keys.first().label)
        assertEquals("?123", Layouts.emojiBar(LayoutId.SYMBOLS).keys.first().label)
        assertEquals(KeyAction.Switch(LayoutId.KEYPAD) to "1234", Layouts.emojiBar(LayoutId.KEYPAD).keys.first().let { it.action to it.label })
    }
}
