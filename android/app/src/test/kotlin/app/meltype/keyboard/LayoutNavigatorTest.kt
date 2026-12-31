// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.layout.LayoutId
import app.meltype.keyboard.layout.LayoutNavigator
import kotlin.test.*

class LayoutNavigatorTest {
    @Test fun lettersFollowTheCoreLanguageMode() {
        val n = LayoutNavigator()
        assertEquals(LayoutId.ROMAJI, n.current)
        n.japanese = false; assertEquals(LayoutId.QWERTY, n.current)
        n.japanese = true; assertEquals(LayoutId.ROMAJI, n.current)
    }
    @Test fun fieldsStartWithTheKeypadOrLetters() {
        val n = LayoutNavigator()
        n.start(keypad = true); assertEquals(LayoutId.KEYPAD, n.current)
        n.switchTo(LayoutId.SYMBOLS)
        n.start(keypad = true); assertEquals(LayoutId.KEYPAD, n.current)
        n.start(keypad = false); assertEquals(LayoutId.ROMAJI, n.current)
    }
    @Test fun keypadReachesSymbolsAndLettersAndComesBack() {
        val n = LayoutNavigator()
        n.start(keypad = true)
        n.switchTo(LayoutId.SYMBOLS); assertEquals(LayoutId.SYMBOLS, n.current)
        n.openFirstPage(); assertEquals(LayoutId.KEYPAD, n.current)
        n.back(); assertEquals(LayoutId.ROMAJI, n.current)
        n.switchTo(LayoutId.SYMBOLS); n.switchTo(LayoutId.SYMBOLS2)
        n.openFirstPage(); assertEquals(LayoutId.KEYPAD, n.current)
        n.openEmoji(); n.switchTo(LayoutId.KEYPAD)
        assertFalse(n.emojiOpen); assertEquals(LayoutId.KEYPAD, n.current)
    }
    @Test fun firstPageIsTheKeypadOrTheLettersOfTheField() {
        val n = LayoutNavigator()
        n.start(keypad = true)
        n.back(); n.openFirstPage(); assertEquals(LayoutId.KEYPAD, n.current)
        n.start(keypad = false)
        n.switchTo(LayoutId.SYMBOLS); n.openFirstPage(); assertEquals(LayoutId.ROMAJI, n.current)
    }
    @Test fun symbolPagesReturnToTheLettersOfTheCurrentLanguage() {
        val n = LayoutNavigator()
        for (japanese in listOf(true, false)) {
            n.japanese = japanese
            n.start(keypad = false)
            n.switchTo(LayoutId.SYMBOLS)
            n.switchTo(LayoutId.SYMBOLS2)
            assertEquals(LayoutId.SYMBOLS2, n.current)
            n.back()
            assertEquals(n.letters, n.current)
        }
    }
    @Test fun emojiPanelKeepsThePage() {
        val n = LayoutNavigator()
        n.switchTo(LayoutId.SYMBOLS)
        n.openEmoji(); assertTrue(n.emojiOpen)
        n.back(); assertEquals(LayoutId.SYMBOLS, n.current)
        n.switchTo(LayoutId.SYMBOLS); assertFalse(n.emojiOpen)
        assertEquals(LayoutId.SYMBOLS, n.current)
        n.openEmoji(); n.closeEmoji(); assertFalse(n.emojiOpen)
    }
}
