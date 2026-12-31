// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard.layout

object Layouts {
    private class Spec(val action: KeyAction, val label: String, val name: String, val width: Float)

    /** 文字を書くキー。[name] を省くと、書いてある文字が名前になる。 */
    private fun key(action: KeyAction, label: String, name: String = label, width: Float = 1f) = Spec(action, label, name, width)

    /** 絵で出すキー。書く文字はない。 */
    private fun picture(action: KeyAction, name: String, width: Float = 1f) = Spec(action, "", name, width)

    private fun texts(chars: String) = chars.map { key(KeyAction.Text(it.toString()), it.toString()) }

    /** 行ごとのキーを左から並べて Key にする。Pair の first は、その行の左端の列。 */
    private fun build(rows: List<Pair<Float, List<Spec>>>): List<Key> =
        rows.flatMapIndexed { r, (start, row) ->
            var col = start
            row.map { s -> Key(s.action, s.label, s.name, col, r, s.width).also { col += s.width } }
        }

    private fun delete(width: Float = 1f) = picture(KeyAction.Delete, "削除", width)
    private fun space(width: Float = 1f) = picture(KeyAction.Space, "空白", width)
    private fun enter(width: Float = 1f) = picture(KeyAction.Enter, "確定", width)
    private fun emoji(width: Float = 1f) = picture(KeyAction.Emoji, "絵文字", width)
    private fun symbols(width: Float) = key(KeyAction.Switch(LayoutId.SYMBOLS), "?123", "記号", width)
    private fun language(width: Float = 1f) = key(KeyAction.Language, "あa", "かな・英字切り替え", width)
    private fun period() = key(KeyAction.Text("."), ".")
    private fun punct(label: String, width: Float = 1f) = key(KeyAction.Text(label), label, width = width)
    private fun moreSymbols() = key(KeyAction.Switch(LayoutId.SYMBOLS2), "#+=", "記号2ページ", 1.5f)
    private fun firstSymbols() = key(KeyAction.Switch(LayoutId.SYMBOLS), "123", "記号1ページ", 1.5f)

    val qwerty: KeyboardLayout get() = english(null)

    private val englishLayouts = mutableMapOf<String?, KeyboardLayout>()
    private val romajiLayouts = mutableMapOf<String?, KeyboardLayout>()

    private fun english(addressMark: String?): KeyboardLayout = englishLayouts.getOrPut(addressMark) {
        KeyboardLayout(LayoutId.QWERTY, 10f, 4, addressMark = addressMark, keys = build(listOf(
            0f to texts("qwertyuiop"),
            0.5f to texts("asdfghjkl"),
            0f to listOf(picture(KeyAction.Shift, "シフト", 1.5f)) + texts("zxcvbnm") + delete(1.5f),
            0f to listOf(symbols(1.65f), punct(addressMark ?: ","), space(4.45f), period(), enter(1.9f)),
        )))
    }

    /** QWERTY でローマ字を打つ配列。英字配列と同じ大きさのキーで、2行目の右の端に長音のキーがある。 */
    val romaji: KeyboardLayout get() = romaji(null)

    private fun romaji(addressMark: String?): KeyboardLayout = romajiLayouts.getOrPut(addressMark) {
        fun letters(chars: String) = chars.map { key(KeyAction.Romaji(it), it.toString()) }
        fun mark(char: Char, label: String) = key(KeyAction.Romaji(char), label)
        KeyboardLayout(LayoutId.ROMAJI, 10f, 4, addressMark = addressMark, keys = build(listOf(
            0f to letters("qwertyuiop"),
            0f to letters("asdfghjkl") + mark('-', "ー"),
            0f to listOf(picture(KeyAction.Shift, "シフト", 1.5f)) + letters("zxcvbnm") + delete(1.5f),
            0f to listOf(symbols(1.65f), punct(addressMark ?: "、"), space(4.45f), if (addressMark == null) punct("。") else period(), enter(1.9f)),
        )))
    }

    /** 数字・記号のページのいちばん下の行。テンキーの欄 ([keypad]) では、空白の幅を分けてテンキーへ戻るキーを置く。 */
    private fun symbolsBar(keypad: Boolean) = listOf(key(KeyAction.Back, "あいう", "前の配列に戻る", 2.2f)) +
        (if (keypad) listOf(key(KeyAction.Keypad, "1234", "テンキー", 1.8f), space(3.7f)) else listOf(space(5.5f))) +
        enter(2.3f)

    private fun buildSymbols(keypad: Boolean) = KeyboardLayout(LayoutId.SYMBOLS, 10f, 4, build(listOf(
        0f to texts("1234567890"),
        0f to texts("-/:@()「」¥&"),
        0f to listOf(moreSymbols(), punct("。", 1.3f), punct("、", 1.3f),
            punct("?", 1.3f), punct("!", 1.3f), punct("^^", 1.5f), delete(1.8f)),
        0f to symbolsBar(keypad),
    )))

    private fun buildSymbols2(keypad: Boolean) = KeyboardLayout(LayoutId.SYMBOLS2, 10f, 4, build(listOf(
        0f to texts("[]{}#%^*+="),
        0f to texts("_\\;|<>\"'$€"),
        0f to listOf(firstSymbols(), punct(".", 1.3f), punct(",", 1.3f),
            punct("?", 1.3f), punct("!", 1.3f), punct("•", 1.5f), delete(1.8f)),
        0f to symbolsBar(keypad),
    )))

    val symbols: KeyboardLayout by lazy { buildSymbols(keypad = false) }
    val symbols2: KeyboardLayout by lazy { buildSymbols2(keypad = false) }
    private val symbolsWithKeypad by lazy { buildSymbols(keypad = true) }
    private val symbols2WithKeypad by lazy { buildSymbols2(keypad = true) }

    /**
     * テンキー。欄の種類を問わず同じ配列にして、キーの場所を覚えられるようにする。数字は電話と同じく 123 を上にして並べる。
     * 記号は、数字・電話番号・日付と時刻の欄で打つものだけ。数字のキーを大きくするため、使う欄の少ない * # は置かない (?123 で打つ)。
     */
    val keypad: KeyboardLayout by lazy {
        val side = 1.7f
        fun row(mark: String, digits: String) = listOf(punct(mark, side)) + digits.map { punct("$it", 2.2f) }
        KeyboardLayout(LayoutId.KEYPAD, 10f, 4, build(listOf(
            0f to row("+", "123") + key(KeyAction.Back, "あいう", "前の配列に戻る", side),
            0f to row("/", "456") + symbols(side),
            0f to row(":", "789") + delete(side),
            0f to row(",", "-0.") + enter(side),
        )))
    }

    /** 数字・記号の配列とテンキーの戻るキーに書く文字。行き先（日本語の配列 または 英語の配列）を示す。 */
    fun backLabel(target: LayoutId): String = if (target.isEnglish) "abc" else "あa"

    /**
     * 絵文字の画面の、いちばん下の操作キーの行。[origin] は絵文字の画面を開く前の配列で、左端のキーでそこへ戻る。
     * 空白・削除・確定は、[origin] の配列にあるときと同じ動作をする。
     */
    fun emojiBar(origin: LayoutId): KeyboardLayout = emojiBars.getValue(origin)

    private val emojiBars: Map<LayoutId, KeyboardLayout> by lazy {
        LayoutId.entries.associateWith { origin ->
            val label = when (origin) {
                LayoutId.SYMBOLS, LayoutId.SYMBOLS2 -> "?123"
                LayoutId.ROMAJI, LayoutId.QWERTY -> backLabel(origin)
                LayoutId.KEYPAD -> "1234"
            }
            KeyboardLayout(origin, 10f, 1, build(listOf(
                0f to listOf(key(KeyAction.Switch(origin), label, "キーボードに戻る", 1.5f), space(5.5f), delete(1.5f), enter(1.5f)),
            )))
        }
    }

    /** [keypad] は、いまの入力欄にテンキーがあるか（数字・記号のページに、テンキーへ戻るキーを置く）。[addressMark] は [KeyboardLayout.addressMark]。 */
    fun of(id: LayoutId, keypad: Boolean = false, addressMark: String? = null): KeyboardLayout = when (id) {
        LayoutId.ROMAJI -> romaji(addressMark)
        LayoutId.QWERTY -> english(addressMark)
        LayoutId.SYMBOLS -> if (keypad) symbolsWithKeypad else symbols
        LayoutId.SYMBOLS2 -> if (keypad) symbols2WithKeypad else symbols2
        LayoutId.KEYPAD -> Layouts.keypad
    }
}
