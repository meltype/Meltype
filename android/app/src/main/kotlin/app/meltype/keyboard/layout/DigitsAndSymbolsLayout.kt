// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.layout

/** 文字のキーの長押しで入れる記号。iOS 版 (ios/Sources/Keyboard/KeyLayout.swift) と同じ割り当てにする。 */
private val heldSymbols: Map<String, String> = buildMap {
    fun assign(labels: String, symbols: String) =
        labels.zip(symbols).forEach { (label, symbol) -> put(label.toString(), symbol.toString()) }
    assign("qwertyuiop", "%\\|=[]<>{}")
    assign("asdfghjkl", "@#&*-+()/")
    assign("zxcvbnm", "「」~:;\"'")
    // 長音のキーの文字は、分割した配列では「-」
    assign("ー-", "__")
    assign("、,", "!!")
    assign("。.", "??")
}

/**
 * ページを替えずに数字と記号を打てる配列。数字の段を一番上に足し、文字のキーには長押しの記号を付ける。
 * どのページも 5 段にそろえ、ページを替えてもキーの高さと数字の位置が変わらないようにする
 * （記号の 1 ページ目はもともと数字の段があるので、2 ページ目の括弧の段を足す）。
 * 中央にテンキーのある配列は数字がもう出ているので、段を足さない。絵文字の画面の操作の行は変えない。
 */
fun KeyboardLayout.withDigitsAndSymbols(): KeyboardLayout {
    if (rows != 4) return this
    return when (id) {
        LayoutId.SYMBOLS -> insertRow(2, "[]{}#%^*+=")
        LayoutId.SYMBOLS2 -> insertRow(0, "1234567890")
        LayoutId.ROMAJI, LayoutId.QWERTY -> {
            val hasDigits = keys.any { it.label == "1" }
            val layout = if (hasDigits) this else insertRow(0, "1234567890")
            layout.copy(keys = layout.keys.map { it.copy(held = heldSymbols[it.label]) })
        }
    }
}

/** [at] の段に [chars] のキーを足す。キーの位置と幅は一番上の段 (10 個) に合わせる（左右に分けた配列では、数字も左右に分かれる）。 */
private fun KeyboardLayout.insertRow(at: Int, chars: String): KeyboardLayout {
    val added = keys.filter { it.row == 0 }.sortedBy { it.col }.zip(chars.toList()) { key, char ->
        val text = char.toString()
        Key(KeyAction.Text(text), text, text, key.col, at, key.width)
    }
    return copy(rows = rows + 1, keys = added + keys.map { if (it.row < at) it else it.copy(row = it.row + 1) })
}
