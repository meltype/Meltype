// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.layout.*
import kotlin.test.*

class ScreenCoordinatorTest {
    private val nav = LayoutNavigator()
    private val history = mutableListOf<String>()
    private var hasEmoji = true
    private val screens = ScreenCoordinator(nav, object : ScreenCoordinator.Screen {
        override fun showKeyboard() { history += "keyboard:${nav.current}" }
        override fun releaseShift() { history += "shift" }
        override fun showEmojiPanel(pressedAtMs: Long): Boolean {
            if (!hasEmoji) return false
            history += "emoji:${nav.current}"
            return true
        }
    })
    private fun run(action: () -> Unit) = history.clear().let { action(); history.toList() }
    @Test fun fieldChoosesLettersOrKeypad() {
        assertEquals(listOf("shift","keyboard:ROMAJI"), run { screens.fieldStarted(keypad = false) })
        assertEquals(listOf("shift","keyboard:KEYPAD"), run { screens.fieldStarted(keypad = true) })
    }
    @Test fun pageNavigationShowsTheKeyboard() {
        screens.fieldStarted(keypad = false)
        assertEquals(listOf("shift","keyboard:SYMBOLS"), run { screens.switchTo(LayoutId.SYMBOLS) })
        assertEquals(listOf("shift","keyboard:ROMAJI"), run { screens.back() })
    }
    @Test fun symbolsReturnToTheKeypad() {
        screens.fieldStarted(keypad = true)
        assertEquals(listOf("shift","keyboard:SYMBOLS"), run { screens.switchTo(LayoutId.SYMBOLS) })
        assertEquals(listOf("shift","keyboard:KEYPAD"), run { screens.openKeypad() })
    }
    @Test fun emojiPanelCanReturn() {
        screens.fieldStarted(keypad = false)
        assertEquals(listOf("emoji:ROMAJI"), run { screens.openEmoji(10) })
        assertTrue(nav.emojiOpen)
        assertEquals(listOf("shift","keyboard:ROMAJI"), run { screens.switchTo(LayoutId.ROMAJI) })
        assertFalse(nav.emojiOpen)
    }
    @Test fun missingEmojiPanelDoesNotChangeNavigation() {
        hasEmoji = false
        screens.fieldStarted(keypad = false)
        assertEquals(emptyList(), run { screens.openEmoji(10) })
        assertFalse(nav.emojiOpen)
    }
}
