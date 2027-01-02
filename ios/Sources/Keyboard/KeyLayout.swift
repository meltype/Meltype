// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation

/// 画面のキー。width は文字のキーを 1 とした幅 (1 行の幅は 10)。
struct Key: Equatable {
    enum Action: Equatable {
        /// 1 文字ずつ本体に送る
        case text(String)
        case shift, backspace, nextKeyboard, space, enter
        case page(KeyPage)
    }

    let label: String
    let action: Action
    var width: Double = 1
    /// 長押しで入る記号
    var held: String?

    /// 画面のテストで使う名前
    var identifier: String {
        switch action {
        case .text(let text): "key-\(text)"
        case .page(let page): "key-page-\(page)"
        default: "key-\(action)"
        }
    }
}

enum KeyPage: Equatable {
    case letters, symbols, symbols2
}

/// キーの並び。Android 版 (android/.../layout/Layouts.kt) と同じにする。違うのは次の 3 つ。
/// - 数字の段をどのページでも一番上に出し、ページを替えずに数字を打てるようにする。段の数が同じなので、ページを替えても高さが変わらない。
///   記号の 1 ページ目は、段をそろえるために 2 ページ目の括弧の段も出す
/// - 文字のキーの長押しで、右上に書いた記号を入れる。よく使う記号も、ページを替えずに打てるようにする
/// - 地球儀のキー。ホームボタンのある iPhone では、キーボードが自分で出す決まりになっている
enum KeyLayout {
    static func rows(page: KeyPage, japanese: Bool, showsNextKeyboard: Bool) -> [[Key]] {
        let globe: [Key] = showsNextKeyboard ? [Key(label: "", action: .nextKeyboard, width: globeWidth)] : []
        let back = Key(label: japanese ? "あa" : "abc", action: .page(.letters), width: 2.2)
        let symbolsBottom: [Key] = [back] + globe + [space(5.5, showsNextKeyboard), enter(2.3)]
        switch page {
        case .letters:
            let long: [Key] = japanese ? [Key(label: "ー", action: .text("-"), held: "_")] : []
            let shift = Key(label: "", action: .shift, width: 1.5)
            let symbols = Key(label: "?123", action: .page(.symbols), width: 1.65)
            let comma = texts(japanese ? "、" : ",", held: "!")
            let period = texts(japanese ? "。" : ".", held: "?")
            return [
                digits,
                texts("qwertyuiop", held: "%\\|=[]<>{}"),
                texts("asdfghjkl", held: "@#&*-+()/") + long,
                [shift] + texts("zxcvbnm", held: "「」~:;\"'") + [backspace(1.5)],
                [symbols] + globe + comma + [space(4.45, showsNextKeyboard)] + period + [enter(1.9)],
            ]
        case .symbols:
            let more = Key(label: "#+=", action: .page(.symbols2), width: 1.5)
            return [
                digits,
                texts("-/:@()「」¥&"),
                brackets,
                [more] + texts("。、?!", 1.3) + [text("^^", 1.5), backspace(1.8)],
                symbolsBottom,
            ]
        case .symbols2:
            let first = Key(label: "123", action: .page(.symbols), width: 1.5)
            return [
                digits,
                brackets,
                texts("_\\;|<>\"'$€"),
                [first] + texts(".,?!", 1.3) + [text("•", 1.5), backspace(1.8)],
                symbolsBottom,
            ]
        }
    }

    private static let digits = texts("1234567890")
    private static let brackets = texts("[]{}#%^*+=")
    private static let globeWidth = 1.2

    /// 地球儀のキーの幅は、空白キーから取る
    private static func space(_ width: Double, _ showsNextKeyboard: Bool) -> Key {
        Key(label: "", action: .space, width: showsNextKeyboard ? width - globeWidth : width)
    }

    private static func text(_ text: String, _ width: Double = 1) -> Key { Key(label: text, action: .text(text), width: width) }
    private static func texts(_ characters: String, _ width: Double = 1) -> [Key] { characters.map { text(String($0), width) } }
    /// held は、characters と同じ順に並べた長押しの記号
    private static func texts(_ characters: String, held: String) -> [Key] {
        zip(characters, held).map { Key(label: String($0), action: .text(String($0)), held: String($1)) }
    }
    private static func backspace(_ width: Double) -> Key { Key(label: "", action: .backspace, width: width) }
    private static func enter(_ width: Double) -> Key { Key(label: "", action: .enter, width: width) }
}
