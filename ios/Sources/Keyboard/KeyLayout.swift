// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation

/// 画面のキー。width は文字のキーを 1 とした幅。
struct Key: Equatable {
    enum Action: Equatable {
        /// send は本体に送る文字
        case character(Character)
        case shift, backspace, nextKeyboard, language, space, enter
        case page(KeyPage)
    }

    let label: String
    let action: Action
    var width: Double = 1

    /// 画面のテストと読み上げで使う名前
    var identifier: String {
        switch action {
        case .character(let character): "key-\(character)"
        case .page(let page): "key-page-\(page)"
        default: "key-\(action)"
        }
    }
}

enum KeyPage: Equatable {
    case letters, numbers, symbols
}

enum KeyLayout {
    static func rows(page: KeyPage, japanese: Bool, showsNextKeyboard: Bool) -> [[Key]] {
        let middle: [[Key]] = switch page {
        case .letters:
            [
                characters("qwertyuiop"),
                // 長音は打つ回数が多いので、日本語では文字のページに置く (Android 版と同じ)
                characters("asdfghjkl") + (japanese ? [Key(label: "ー", action: .character("-"))] : []),
                [Key(label: "⇧", action: .shift, width: 1.4)] + characters("zxcvbnm") + [backspace],
            ]
        case .numbers:
            [
                characters("1234567890"),
                characters("-/:;()&@\"'"),
                [Key(label: "#+=", action: .page(.symbols), width: 1.4)] + punctuation(japanese) + characters("!?~") + [backspace],
            ]
        case .symbols:
            [
                characters("[]{}#%^*+="),
                characters("_\\|<>$`"),
                [Key(label: "123", action: .page(.numbers), width: 1.4)] + punctuation(japanese) + characters("!?~") + [backspace],
            ]
        }
        let pageKey = page == .letters ? Key(label: "123", action: .page(.numbers), width: 1.3) : Key(label: "ABC", action: .page(.letters), width: 1.3)
        let bottom = [pageKey]
            + (showsNextKeyboard ? [Key(label: "🌐", action: .nextKeyboard, width: 1.1)] : [])
            + [Key(label: japanese ? "あ" : "A", action: .language, width: 1.1), Key(label: "空白", action: .space, width: 3.4)]
            + (page == .letters ? punctuation(japanese) : [])
            + [Key(label: "改行", action: .enter, width: 1.8)]
        return middle + [bottom]
    }

    private static func characters(_ text: String) -> [Key] { text.map { Key(label: String($0), action: .character($0)) } }

    /// 句読点の形 (、。 か ，．) は本体の設定で決まるので、本体には , . を送る
    private static func punctuation(_ japanese: Bool) -> [Key] {
        [Key(label: japanese ? "、" : ",", action: .character(",")), Key(label: japanese ? "。" : ".", action: .character("."))]
    }

    private static let backspace = Key(label: "⌫", action: .backspace, width: 1.4)
}
