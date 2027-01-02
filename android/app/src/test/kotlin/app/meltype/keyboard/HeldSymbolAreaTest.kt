// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import app.meltype.keyboard.input.HeldSymbolArea
import kotlin.test.Test
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class HeldSymbolAreaTest {
    private fun area(keyLeft: Float) = HeldSymbolArea(keyLeft, 100f, keyLeft + 36f, 147f, viewWidth = 360f, density = 1f)

    @Test fun popupStaysAboveKeyAndInsideKeyboard() {
        for (keyLeft in listOf(0f, 160f, 324f)) {
            val area = area(keyLeft)
            assertTrue(area.bottom <= 100f, "指に隠れない")
            assertTrue(area.left >= 0f && area.left + area.width <= 360f, "左右にはみ出さない")
        }
    }

    @Test fun symbolIsChosenOnKeyAndOnPopup() {
        val area = area(160f)
        assertTrue(area.chooses(178f, 125f), "押したまま")
        assertTrue(area.chooses(178f, (area.top + area.bottom) / 2), "記号の上")
    }

    @Test fun slidingAwayCancels() {
        val area = area(160f)
        assertFalse(area.chooses(260f, 125f))
        assertFalse(area.chooses(178f, 220f))
    }
}
