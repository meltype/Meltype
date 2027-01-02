// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 入力欄。テストでは偽物に替える。
protocol Editor: AnyObject {
    var before: String? { get }
    var after: String? { get }
    var selection: String? { get }
    /// 本体に送る入力欄の性質 (ImeTrait の名前)
    var traits: [String] { get }
    /// 変換中の文字を置き換える。selected は UTF-16 の範囲
    func setMarked(_ text: String, selected: NSRange)
    /// 変換中の文字を、見えているまま確定する
    func unmark()
    func insert(_ text: String)
    func deleteBackward()
    func moveCaret(by offset: Int)
}

/// UIInputViewController の textDocumentProxy。入力欄が替わると別のものになるので、使うたびに取り直す。
final class ProxyEditor: Editor {
    private unowned let controller: UIInputViewController

    init(_ controller: UIInputViewController) { self.controller = controller }

    private var proxy: UITextDocumentProxy { controller.textDocumentProxy }

    var before: String? { proxy.documentContextBeforeInput }
    var after: String? { proxy.documentContextAfterInput }
    var selection: String? { proxy.selectedText }

    var traits: [String] {
        // パスワードの欄では iOS が標準のキーボードに替えるが、替えないアプリもあるので知らせる
        if proxy.isSecureTextEntry ?? false { return ["Password"] }
        return switch proxy.keyboardType ?? .default {
        case .emailAddress: ["Email"]
        case .numberPad, .decimalPad, .phonePad, .asciiCapableNumberPad: ["Numeric"]
        default: []
        }
    }

    func setMarked(_ text: String, selected: NSRange) { proxy.setMarkedText(text, selectedRange: selected) }
    func unmark() { proxy.unmarkText() }
    func insert(_ text: String) { proxy.insertText(text) }
    func deleteBackward() { proxy.deleteBackward() }
    func moveCaret(by offset: Int) { proxy.adjustTextPosition(byCharacterOffset: offset) }
}
