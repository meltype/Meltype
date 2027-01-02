// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.view

import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.PixelFormat
import android.graphics.drawable.Drawable
import android.view.View
import app.meltype.keyboard.input.HeldSymbolArea
import kotlin.math.roundToInt

/**
 * 文字のキーの長押しで、キーの上に出す記号。指を離すと入り、指を外へ動かすとやめる。
 * 一番上の段のキーでは候補の欄に重なるので、[anchor] の中でなくウィンドウの一番手前に描く。
 */
internal class HeldSymbolPopup(val symbol: String, private val area: HeldSymbolArea, private val palette: Palette, private val anchor: View) : Drawable() {
    private val density = anchor.resources.displayMetrics.density
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { textAlign = Paint.Align.CENTER; textSize = 24f * density }

    /** 指を離したら [symbol] を入れるか。 */
    var isChosen = true
        private set

    fun show() {
        val location = IntArray(2)
        anchor.getLocationInWindow(location)
        val left = location[0] + area.left.roundToInt()
        val top = location[1] + area.top.roundToInt()
        setBounds(left, top, left + area.width.roundToInt(), top + (area.bottom - area.top).roundToInt())
        anchor.rootView.overlay.add(this)
    }

    fun dismiss() = anchor.rootView.overlay.remove(this)

    /** 指が動いた。座標は [anchor] のもの。 */
    fun hover(x: Float, y: Float) {
        val next = area.chooses(x, y)
        if (next == isChosen) return
        isChosen = next
        invalidateSelf()
    }

    override fun draw(canvas: Canvas) {
        fill(canvas, 0f, 10f, palette.outline)
        fill(canvas, 1f, 9f, palette.key)
        if (isChosen) fill(canvas, 4f, 7f, palette.accent)
        paint.color = if (isChosen) palette.onAccent else palette.text
        canvas.drawText(symbol, bounds.exactCenterX(), bounds.exactCenterY() - (paint.ascent() + paint.descent()) / 2, paint)
    }

    private fun fill(canvas: Canvas, insetDp: Float, radiusDp: Float, color: Int) {
        val inset = insetDp * density
        val radius = radiusDp * density
        paint.color = color
        canvas.drawRoundRect(bounds.left + inset, bounds.top + inset, bounds.right - inset, bounds.bottom - inset, radius, radius, paint)
    }

    override fun setAlpha(alpha: Int) = Unit
    override fun setColorFilter(colorFilter: ColorFilter?) = Unit

    @Deprecated("Drawable の抽象メソッドなので、実装は要る")
    override fun getOpacity(): Int = PixelFormat.TRANSLUCENT
}
