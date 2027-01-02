// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.input

/**
 * 長押しした文字のキーの上に出す記号の位置と、指がそれを選んでいるか。座標はキーボードの View のもの。
 * 一番上の段のキーでは [top] が負になり、候補の欄に重なる。
 */
class HeldSymbolArea(keyLeft: Float, private val keyTop: Float, keyRight: Float, private val keyBottom: Float, viewWidth: Float, density: Float) {
    val width = keyRight - keyLeft + 16f * density
    val left = ((keyLeft + keyRight - width) / 2).coerceIn(0f, maxOf(0f, viewWidth - width))
    val top = keyTop - (keyBottom - keyTop) - 4f * density
    val bottom = keyTop - 4f * density

    // 押している間の指のずれの分
    private val slop = 20f * density

    /** 指はキーの上にあるままなので、すぐ下のキーの範囲も選んでいるとみなす。 */
    fun chooses(x: Float, y: Float): Boolean =
        x in left - slop..left + width + slop && y in top - slop..keyBottom + slop
}
