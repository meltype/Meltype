// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// キーボードの画面。拡張の入口と、アプリの「ためす」欄の両方で使う。
final class KeyboardViewController: UIInputViewController {
    private let bar = CandidateBar()
    private let keys = KeyboardView()
    private lazy var session = InputSession(editor: ProxyEditor(self))
    private var height: NSLayoutConstraint?
    private var document: UUID?

    private static let barHeight: CGFloat = 44

    override func viewDidLoad() {
        super.viewDidLoad()
        // アプリの中の入力欄に出すときは、どちらも無いと高さが 0 になる (拡張では iOS が高さを決めてから、下の制約で広げる)
        inputView?.allowsSelfSizing = true
        view.frame.size.height = keyboardHeight
        for part in [bar, keys] {
            part.translatesAutoresizingMaskIntoConstraints = false
            view.addSubview(part)
        }
        NSLayoutConstraint.activate([
            bar.topAnchor.constraint(equalTo: view.topAnchor),
            bar.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            bar.trailingAnchor.constraint(equalTo: view.trailingAnchor),
            bar.heightAnchor.constraint(equalToConstant: Self.barHeight),
            keys.topAnchor.constraint(equalTo: bar.bottomAnchor),
            keys.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 3),
            keys.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -3),
            keys.bottomAnchor.constraint(equalTo: view.bottomAnchor, constant: -3),
        ])
        bar.chosen = { [weak self] in self?.session.chooseCandidate($0) }
        keys.handler = { [weak self] in self?.handle($0) }
        session.changed = { [weak self] in self?.refresh() }
    }

    override func viewWillAppear(_ animated: Bool) {
        super.viewWillAppear(animated)
        if height == nil {
            let constraint = view.heightAnchor.constraint(equalToConstant: keyboardHeight)
            // iOS が回転の途中で付ける高さの制約とぶつかったときは、iOS のほうを優先する
            constraint.priority = .init(999)
            constraint.isActive = true
            height = constraint
        }
        keys.nextKeyboard = needsInputModeSwitchKey ? (self, #selector(handleInputModeList(from:with:))) : nil
        MeltypeCore.shared.conversionReady = { [weak self] in self?.session.conversionFinished() }
        enterDocument()
    }

    override func viewWillDisappear(_ animated: Bool) {
        super.viewWillDisappear(animated)
        session.focusLeft()
    }

    override func viewWillLayoutSubviews() {
        super.viewWillLayoutSubviews()
        height?.constant = keyboardHeight
    }

    private var keyboardHeight: CGFloat {
        let screen = view.window?.windowScene?.screen.bounds ?? UIScreen.main.bounds
        let isLandscape = screen.width > screen.height
        let row: CGFloat = if traitCollection.userInterfaceIdiom == .pad { isLandscape ? 74 : 62 } else { isLandscape ? 40 : 54 }
        return Self.barHeight + row * 4 + 3
    }

    // ---- 入力欄 ----

    override func textDidChange(_ textInput: UITextInput?) {
        super.textDidChange(textInput)
        if document != textDocumentProxy.documentIdentifier {
            session.focusLeft()
            enterDocument()
        } else {
            session.documentChanged()
        }
        refresh()
    }

    override func selectionDidChange(_ textInput: UITextInput?) {
        super.selectionDidChange(textInput)
        session.documentChanged()
    }

    private func enterDocument() {
        document = textDocumentProxy.documentIdentifier
        let startsWithNumbers = switch textDocumentProxy.keyboardType ?? .default {
        case .numberPad, .decimalPad, .phonePad, .asciiCapableNumberPad, .numbersAndPunctuation: true
        default: false
        }
        keys.reset(page: startsWithNumbers ? .numbers : .letters)
        session.focusEntered()
        refresh()
    }

    // ---- キー ----

    private func handle(_ event: KeyboardView.Event) {
        switch event {
        case .character(let character, let shift): session.type(character, shift: shift)
        case .key(let key): session.press(key)
        case .space: session.type(" ")
        case .language: session.toggleLanguage()
        case .drag(let forward):
            if session.isComposing, session.view?.converting != true {
                // 文節の区切りを動かすには、先に変換を始める (Android 版と同じ)
                session.type(" ")
            } else {
                // 変換中の Shift+←→ は、選んでいる文節の区切りを動かす
                session.press(forward ? .right : .left, shift: session.isComposing)
            }
        }
    }

    private func refresh() {
        keys.update(japanese: session.japanese, enterTitle: session.isComposing ? "確定" : enterTitle)
        bar.show(session.view?.candidates, message: message)
    }

    private var message: String? {
        if MeltypeCore.shared.hasFailed { return "変換の準備ができませんでした。打った文字をそのまま入れます。" }
        #if PREVIEW
        return MemoryUse.summary
        #else
        return nil
        #endif
    }

    private var enterTitle: String {
        switch textDocumentProxy.returnKeyType ?? .default {
        case .go: "開く"
        case .search, .google, .yahoo: "検索"
        case .send: "送信"
        case .next: "次へ"
        case .done: "完了"
        default: "改行"
        }
    }
}
