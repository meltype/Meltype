// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// キーボードの画面。拡張の入口 (ios/project.yml の NSExtensionPrincipalClass)。
final class KeyboardViewController: UIInputViewController {
    private let bar = CandidateBar()
    private let keys = KeyboardView()
    private lazy var session = InputSession(editor: ProxyEditor(self))
    private var height: NSLayoutConstraint?
    private var document: UUID?

    private static let barHeight: CGFloat = 44

    override func viewDidLoad() {
        super.viewDidLoad()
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

    override func viewDidAppear(_ animated: Bool) {
        super.viewDidAppear(animated)
        // iOS は画面の端のスワイプと見分けるために、端のキーのタッチを遅らせて届ける。キーボードでは打鍵が遅れるだけなので、待たせない
        view.window?.gestureRecognizers?.forEach { $0.delaysTouchesBegan = false }
    }

    override func viewWillDisappear(_ animated: Bool) {
        super.viewWillDisappear(animated)
        session.focusLeft()
    }

    override func viewWillLayoutSubviews() {
        super.viewWillLayoutSubviews()
        height?.constant = keyboardHeight
        keys.status = .init(language: session.language, isComposing: session.isComposing, returnKey: textDocumentProxy.returnKeyType ?? .default)
        bar.show(session.view?.candidates, message: message)
    }

    private var keyboardHeight: CGFloat {
        let screen = view.window?.windowScene?.screen.bounds ?? UIScreen.main.bounds
        let isLandscape = screen.width > screen.height
        let row: CGFloat = if traitCollection.userInterfaceIdiom == .pad { isLandscape ? 64 : 56 } else { isLandscape ? 34 : 48 }
        return Self.barHeight + row * 5 + 3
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
        keys.reset(page: startsWithNumbers ? .symbols : .letters)
        session.focusEntered()
        refresh()
    }

    // ---- キー ----

    private func handle(_ event: KeyboardView.Event) {
        switch event {
        case .character(let character, let shift): session.type(character, shift: shift)
        case .replaceLast(let character): session.replaceLast(with: character)
        case .key(let key): session.press(key)
        case .space: session.type(" ")
        case .language(let language): session.select(language)
        case .drag(let forward): session.drag(forward: forward)
        }
    }

    /// 1 打の中で何度も呼ばれるので、画面を描く直前に 1 回だけ表示を合わせる (viewWillLayoutSubviews)。
    private func refresh() { view.setNeedsLayout() }

    private var message: String? {
        if MeltypeCore.shared.hasFailed { return "変換の準備ができませんでした。打った文字をそのまま入れます。" }
        #if PREVIEW
        return KeyTiming.shared.summary + "・" + MemoryUse.summary
        #else
        return nil
        #endif
    }
}
