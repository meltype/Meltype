// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation

/// 打ったキーを本体に送り、応答を入力欄に適用する。どう変換するか・どのキーを使うかは本体が決める。
final class InputSession {
    /// Windows の仮想キーコード (本体の VirtualKeys と同じ値)
    enum VirtualKey: Int {
        case back = 0x08, enter = 0x0D, left = 0x25, right = 0x27
    }

    private let editor: Editor
    private let core: MeltypeCore
    /// 入力欄に出している変換中の文字 (無ければ空)
    private var shown = ""
    private var shownSelection = NSRange()
    /// 自分で書き換えたあとにキャレットの前にあるはずの文字。iOS は書き換えを遅れて知らせるので、知らせに追いつくまで残す
    private var expected: [String] = []

    private(set) var view: CompositionView?
    private(set) var language = LanguageMode.japanese
    /// view・language が変わった
    var changed: (() -> Void)?

    init(editor: Editor, core: MeltypeCore = .shared) {
        self.editor = editor
        self.core = core
    }

    var isComposing: Bool { !shown.isEmpty }

    // ---- キー ----

    func type(_ character: Character, shift: Bool = false) {
        core.whenReady { [self] in
            guard let scalar = character.unicodeScalars.first else { return }
            // 画面のキーには離したときに決まる配列 (同時打鍵) が無いので、KeyReleased は送らない
            if !send("KeyPressed", ["key": ["ch": Int(scalar.value), "shift": shift]]) { edit { editor.insert(String(character)) } }
        }
    }

    /// 直前に打った 1 文字を取り消して、character を打つ。
    func replaceLast(with character: Character) {
        core.whenReady { [self] in
            // 本体が戻せないのは、変換中にならずに入力欄に入った文字 (英数・パスワード欄など)
            if !send("LastKeyUndone") { edit { editor.deleteBackward() } }
            type(character)
        }
    }

    func press(_ key: VirtualKey, shift: Bool = false) {
        core.whenReady { [self] in
            if send("KeyPressed", ["key": ["vk": key.rawValue, "shift": shift]]) { return }
            switch key {
            case .back: edit { editor.deleteBackward() }
            case .enter: edit { editor.insert("\n") }
            case .left: edit { editor.moveCaret(by: -1) }
            case .right: edit { editor.moveCaret(by: 1) }
            }
        }
    }

    func select(_ language: LanguageMode) {
        core.whenReady { [self] in _ = send(language == .japanese ? "JapaneseModeSelected" : "AlphanumericModeSelected") }
    }

    /// 空白キーの長押しで動かした。変換中は選んでいる文節の区切りを、変換していなければカーソルを動かす。
    func drag(forward: Bool) {
        // 打っている途中なら、まず → で変換を始めて先頭の文節を選ぶ (Android 版と同じ)
        if isComposing, view?.converting != true { press(.right) }
        press(forward ? .right : .left, shift: isComposing && view?.converting == true)
    }

    func chooseCandidate(_ index: Int) {
        core.whenReady { [self] in _ = send("CandidateClicked", ["index": index, "commitThroughClause": true]) }
    }

    func conversionFinished() {
        if isComposing { _ = send("ConversionFinished") }
    }

    // ---- 入力欄 ----

    func focusEntered() {
        core.whenReady { [self] in
            expected = []
            _ = send("CaretMoved", ["caret": ["moved": true, "passedKey": 0, "focusEntered": true]])
        }
    }

    /// キーボードを閉じる・入力欄が替わる。変換中の文字は見えているまま残す。
    func focusLeft() {
        core.whenReady { [self] in endComposition(["moved": true, "passedKey": 0, "focusLeft": true]) }
    }

    /// 入力欄の文字かキャレットが変わった。自分の書き換えの知らせなら何もしない。
    func documentChanged() {
        core.whenReady { [self] in
            let now = editor.before ?? ""
            if let index = expected.lastIndex(where: { Self.isSameContext($0, now) }) {
                expected.removeFirst(index)
                return
            }
            expected = []
            let moved: [String: Any] = ["moved": true, "passedKey": 0]
            if isComposing { endComposition(moved) } else { _ = send("CaretMoved", ["caret": moved]) }
        }
    }

    private func endComposition(_ caret: [String: Any]) {
        if isComposing { editor.unmark() }
        shown = ""
        _ = send("CommittedByApp", ["caret": caret])
    }

    /// iOS が返すキャレットの前の文字は、行や長さで途中から始まるので、短いほうが長いほうの末尾と同じなら同じとみなす。
    static func isSameContext(_ expected: String, _ now: String) -> Bool {
        if expected.isEmpty || now.isEmpty { return (expected.isEmpty || expected.hasSuffix("\n")) && (now.isEmpty || now.hasSuffix("\n")) }
        return expected.hasSuffix(now) || now.hasSuffix(expected)
    }

    // ---- 本体とのやり取り ----

    private func send(_ type: String, _ body: [String: Any] = [:]) -> Bool {
        var event = body
        event["version"] = 1
        event["type"] = type
        // iOS の入力欄はすべて 1 つのインスタンスで受け持つ
        event["instance"] = "ios"
        event["field"] = field
        guard let output = core.send(event) else { return false }
        apply(output)
        return output.result.consumed
    }

    private var field: [String: Any] {
        var field: [String: Any] = ["composing": isComposing, "traits": editor.traits, "showTypingCandidates": true]
        field["before"] = committedBefore
        field["after"] = editor.after
        if !isComposing, let selection = editor.selection, !selection.isEmpty { field["selection"] = selection }
        return field
    }

    /// キャレットの前の確定した文字。変換中の文字が含まれるかはアプリによるので、含まれていれば除く。
    private var committedBefore: String? {
        guard let before = editor.before else { return nil }
        return isComposing && before.hasSuffix(shown) ? String(before.dropLast(shown.count)) : before
    }

    private func apply(_ output: ImeOutput) {
        edit {
            for commit in output.result.commits {
                // 変換中の文字を確定する文字に替えてから印を外す (insertText は、変換中の文字を置き換えないアプリがある)
                if isComposing {
                    editor.setMarked(commit.text, selected: NSRange(location: commit.text.utf16.count, length: 0))
                    editor.unmark()
                } else {
                    editor.insert(commit.text)
                }
                shown = ""
                if commit.moveCaretBack > 0 { editor.moveCaret(by: -commit.moveCaretBack) }
            }
            if let view = output.result.view, !view.text.isEmpty {
                // 背景の変換が終わるたびに同じ表示が返ることがある。入力欄の書き換えはアプリとの通信になるので、変わらなければ送らない
                let selection = Self.selectedRange(view)
                if view.text != shown || selection != shownSelection { editor.setMarked(view.text, selected: selection) }
                (shown, shownSelection) = (view.text, selection)
            } else if isComposing {
                editor.setMarked("", selected: NSRange(location: 0, length: 0))
                editor.unmark()
                shown = ""
            }
        }
        view = output.result.view
        language = output.state.languageMode
        changed?()
    }

    /// 変換中は選んでいる文節を選択して区切りを見せ、打っている間はカーソルの位置にする。
    static func selectedRange(_ view: CompositionView) -> NSRange {
        let length = view.text.utf16.count
        if view.converting, view.clauses.indices.contains(view.selectedClause), view.clauses.joined() == view.text {
            let start = view.clauses.prefix(view.selectedClause).reduce(0) { $0 + $1.utf16.count }
            return NSRange(location: start, length: view.clauses[view.selectedClause].utf16.count)
        }
        return NSRange(location: max(0, length - view.caretBack), length: 0)
    }

    private func edit(_ action: () -> Void) {
        let committed = committedBefore ?? ""
        expected += [committed, committed + shown]
        action()
        let after = committedBefore ?? ""
        expected += [after, after + shown]
        // 知らせが来ないアプリで増え続けないようにする
        if expected.count > 64 { expected.removeFirst(expected.count - 64) }
    }
}
