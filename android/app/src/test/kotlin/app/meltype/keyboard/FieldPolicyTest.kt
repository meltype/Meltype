// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors
package app.meltype.keyboard

import android.text.InputType
import android.view.inputmethod.EditorInfo
import app.meltype.keyboard.input.FieldPolicy
import app.meltype.keyboard.input.enterAction
import app.meltype.keyboard.input.EnterKind
import app.meltype.keyboard.input.enterKind
import app.meltype.keyboard.input.fieldPolicy
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

class FieldPolicyTest {
    private fun text(variation: Int) = InputType.TYPE_CLASS_TEXT or variation
    private fun traits(inputType: Int, imeOptions: Int = 0) = fieldPolicy(inputType, imeOptions).traits

    @Test fun normal_text_has_no_traits() {
        assertEquals(FieldPolicy(emptyList()), fieldPolicy(text(InputType.TYPE_TEXT_VARIATION_NORMAL), 0))
        assertEquals(FieldPolicy(emptyList()), fieldPolicy(0, 0))
    }
    @Test fun passwords() {
        for (v in listOf(InputType.TYPE_TEXT_VARIATION_PASSWORD, InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD, InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD))
            assertEquals(listOf("Password"), traits(text(v)))
        assertEquals(listOf("Password", "Numeric"), traits(InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD))
    }
    @Test fun email() {
        for (v in listOf(InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS, InputType.TYPE_TEXT_VARIATION_WEB_EMAIL_ADDRESS))
            assertEquals(FieldPolicy(listOf("Email"), addressMark = "@"), fieldPolicy(text(v), 0))
    }
    @Test fun only_email_and_url_fields_replace_the_punctuation() {
        val url = InputType.TYPE_TEXT_VARIATION_URI
        for (flags in listOf(0, InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS, InputType.TYPE_TEXT_FLAG_MULTI_LINE))
            assertEquals(FieldPolicy(listOf("Url"), addressMark = "/"), fieldPolicy(text(url) or flags, EditorInfo.IME_ACTION_GO))
        val email = setOf(InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS, InputType.TYPE_TEXT_VARIATION_WEB_EMAIL_ADDRESS)
        for (variation in 0..InputType.TYPE_MASK_VARIATION step 0x10)
            if (variation != url && variation !in email) assertNull(fieldPolicy(text(variation), 0).addressMark, "$variation")
        // 0x10・0x20 は、文字の欄でだけ URL・メールアドレス。
        for (cls in listOf(InputType.TYPE_CLASS_NUMBER, InputType.TYPE_CLASS_PHONE, InputType.TYPE_CLASS_DATETIME))
            for (variation in listOf(0x10, 0x20)) assertNull(fieldPolicy(cls or variation, 0).addressMark)
    }
    @Test fun numeric_fields_are_told_by_their_class_alone() {
        val number = InputType.TYPE_CLASS_NUMBER
        val signed = InputType.TYPE_NUMBER_FLAG_SIGNED
        val decimal = InputType.TYPE_NUMBER_FLAG_DECIMAL
        val datetime = InputType.TYPE_CLASS_DATETIME
        for (inputType in listOf(
            number, number or signed, number or decimal, number or signed or decimal, InputType.TYPE_CLASS_PHONE,
            datetime, datetime or InputType.TYPE_DATETIME_VARIATION_DATE, datetime or InputType.TYPE_DATETIME_VARIATION_TIME,
            // 決まっていない値
            number or 0x20, datetime or 0x30, InputType.TYPE_CLASS_PHONE or 0x3000,
        )) {
            val policy = fieldPolicy(inputType, EditorInfo.IME_ACTION_NEXT)
            assertEquals(listOf("Numeric"), policy.traits, "$inputType")
            assertEquals(true, policy.isNumeric, "$inputType")
        }
        val pin = number or InputType.TYPE_NUMBER_VARIATION_PASSWORD
        for (inputType in listOf(pin, pin or signed, pin or decimal, pin or signed or decimal))
            assertEquals(true, fieldPolicy(inputType, 0).run { isNumeric && isPassword }, "$inputType")
        // 0x1000・0x2000 は数字の欄でだけ「符号」「小数点」。5 から上の種類は決まっていない。
        for (inputType in listOf(InputType.TYPE_CLASS_TEXT, InputType.TYPE_CLASS_TEXT or 0x3000) + (5..InputType.TYPE_MASK_CLASS))
            assertEquals(FieldPolicy(emptyList()), fieldPolicy(inputType, 0), "$inputType")
    }
    @Test fun phone_and_datetime_variations_are_not_mistaken_for_passwords() {
        // 種類ごとに同じ数値が別の意味になる（数字のパスワード 0x10 は、日付と時刻では「日付」）。
        assertEquals(listOf("Numeric"), traits(InputType.TYPE_CLASS_DATETIME or InputType.TYPE_DATETIME_VARIATION_DATE))
        assertEquals(listOf("Numeric"), traits(InputType.TYPE_CLASS_PHONE or 0x10))
    }
    @Test fun no_learning_flag() {
        val privateFlag = EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        for (variation in listOf(InputType.TYPE_TEXT_VARIATION_NORMAL, InputType.TYPE_TEXT_VARIATION_WEB_EDIT_TEXT))
            assertEquals(listOf("Private"), traits(text(variation), privateFlag))
        assertEquals(listOf("Url", "Private"), traits(text(InputType.TYPE_TEXT_VARIATION_URI), privateFlag))
        assertEquals(listOf("Password", "Private"), traits(text(InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD), privateFlag))
    }

    @Test fun enter_action_follows_the_field() {
        assertEquals(EditorInfo.IME_ACTION_SEARCH, enterAction(EditorInfo.IME_ACTION_SEARCH or EditorInfo.IME_FLAG_NO_EXTRACT_UI))
        assertEquals(null, enterAction(EditorInfo.IME_ACTION_SEND or EditorInfo.IME_FLAG_NO_ENTER_ACTION))
        assertEquals(null, enterAction(EditorInfo.IME_ACTION_UNSPECIFIED))
        assertEquals(null, enterAction(EditorInfo.IME_ACTION_NONE))
    }
    /** 絵文字の「最近使ったもの」（spec 04・09）: 覚えないのはパスワードの欄と覚えないように求める欄。見せないのはパスワードの欄だけ。 */
    @Test fun emoji_picks_are_not_recorded_in_password_or_private_fields_and_recents_are_hidden_only_in_password_fields() {
        val text = InputType.TYPE_CLASS_TEXT
        val private = EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING
        // 入力欄, 覚えるか, 見せるか
        val rows = listOf(
            Triple(fieldPolicy(text, 0), true, true),
            Triple(fieldPolicy(text or InputType.TYPE_TEXT_FLAG_MULTI_LINE, 0), true, true),
            Triple(fieldPolicy(text, private), false, true),                                             // シークレットモードなど
            Triple(fieldPolicy(text or InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS, 0), true, true),
            Triple(fieldPolicy(InputType.TYPE_CLASS_NUMBER, 0), true, true),
            Triple(fieldPolicy(text or InputType.TYPE_TEXT_VARIATION_PASSWORD, 0), false, false),
            Triple(fieldPolicy(text or InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD, private), false, false),
            Triple(fieldPolicy(InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD, 0), false, false),
        )
        for ((policy, records, shows) in rows) {
            assertEquals(records, policy.recordsEmoji, "$policy"); assertEquals(shows, policy.showsRecentEmoji, "$policy")
        }
    }
    @Test fun enter_kind_follows_the_action() {
        assertEquals(
            listOf(EnterKind.GO, EnterKind.SEARCH, EnterKind.SEND, EnterKind.NEXT, EnterKind.DONE, EnterKind.NEWLINE, EnterKind.NEWLINE, EnterKind.OTHER),
            listOf(
                EditorInfo.IME_ACTION_GO, EditorInfo.IME_ACTION_SEARCH, EditorInfo.IME_ACTION_SEND, EditorInfo.IME_ACTION_NEXT,
                EditorInfo.IME_ACTION_DONE, EditorInfo.IME_ACTION_NONE,
                EditorInfo.IME_ACTION_SEARCH or EditorInfo.IME_FLAG_NO_ENTER_ACTION, EditorInfo.IME_ACTION_PREVIOUS,
            ).map(::enterKind),
        )
    }
}
