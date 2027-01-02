// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// キーの並び。押したキーを handler に知らせる。シフトとページは画面だけの状態なので、ここで持つ。
final class KeyboardView: UIView {
    enum Event {
        case character(Character, shift: Bool)
        case key(InputSession.VirtualKey)
        case space
        case language
        /// 空白キーを長押しして左右に動かした (1 文字分ごと)
        case drag(forward: Bool)
    }

    private enum Shift { case off, once, locked }

    var handler: ((Event) -> Void)?
    /// 地球儀のキー。長押しの一覧を iOS が出すので、タッチをそのまま渡す
    var nextKeyboard: (target: Any, action: Selector)?

    private var page = KeyPage.letters
    private var shift = Shift.off
    private var lastShiftTap = Date.distantPast
    private var japanese = true
    private var enterTitle = "改行"
    private var rows: [[KeyButton]] = []

    private var repeatTimer: Timer?
    private var spaceTimer: Timer?
    /// 押している空白キー。離したときに入力するが、離す前に次のキーを押したら先に入力する (速く打つと、次のキーのほうが先に届く)
    private var pendingSpace = false
    private var dragOrigin: CGFloat?

    override init(frame: CGRect) {
        super.init(frame: frame)
        rebuild()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    func update(japanese: Bool, enterTitle: String) {
        guard japanese != self.japanese || enterTitle != self.enterTitle else { return }
        (self.japanese, self.enterTitle) = (japanese, enterTitle)
        rebuild()
    }

    /// 入力欄に入ったとき、文字のページに戻す。
    func reset(page: KeyPage) {
        stopTimers()
        (self.page, shift) = (page, .off)
        rebuild()
    }

    private func rebuild() {
        rows.joined().forEach { $0.removeFromSuperview() }
        rows = KeyLayout.rows(page: page, japanese: japanese, showsNextKeyboard: nextKeyboard != nil).map { $0.map(button) }
        rows.joined().forEach(addSubview)
        setNeedsLayout()
    }

    private func button(_ key: Key) -> KeyButton {
        let title = switch key.action {
        case .character where shift != .off: key.label.uppercased()
        case .shift where shift == .locked: "⇪"
        case .enter: enterTitle
        default: key.label
        }
        let button = KeyButton(key, title: title, highlighted: key.action == .shift && shift != .off)
        switch key.action {
        case .nextKeyboard:
            if let nextKeyboard { button.addTarget(nextKeyboard.target, action: nextKeyboard.action, for: .allTouchEvents) }
        case .space:
            button.addTarget(self, action: #selector(spaceDown), for: .touchDown)
            button.addTarget(self, action: #selector(spaceDragged), for: [.touchDragInside, .touchDragOutside])
            button.addTarget(self, action: #selector(spaceUp), for: [.touchUpInside, .touchUpOutside])
            button.addTarget(self, action: #selector(spaceCancelled), for: .touchCancel)
        default:
            button.addTarget(self, action: #selector(down), for: .touchDown)
            button.addTarget(self, action: #selector(up), for: [.touchUpInside, .touchUpOutside, .touchCancel])
        }
        return button
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        guard !rows.isEmpty else { return }
        let height = bounds.height / CGFloat(rows.count)
        for (index, row) in rows.enumerated() {
            let total = row.reduce(0) { $0 + $1.key.width }
            // 短い行 (a〜l) のキーは、上の行と同じ幅にして中央に寄せる
            let unit = bounds.width / max(10, total)
            var x = (bounds.width - unit * total) / 2
            for button in row {
                button.frame = CGRect(x: x, y: CGFloat(index) * height, width: unit * button.key.width, height: height)
                x += button.bounds.width
            }
        }
    }

    // ---- 押したとき ----

    @objc private func down(_ button: KeyButton) {
        flushSpace()
        switch button.key.action {
        case .character(let character):
            let shifted = shift != .off
            handler?(.character(shifted ? Character(character.uppercased()) : character, shift: shifted))
            if shift == .once {
                shift = .off
                rebuild()
            }
        case .backspace:
            handler?(.key(.back))
            repeatTimer?.invalidate()
            repeatTimer = .scheduledTimer(withTimeInterval: 0.4, repeats: false) { [weak self] _ in
                self?.repeatTimer = .scheduledTimer(withTimeInterval: 0.07, repeats: true) { [weak self] _ in self?.handler?(.key(.back)) }
            }
        case .enter:
            handler?(.key(.enter))
        case .language:
            handler?(.language)
        case .shift:
            let isDoubleTap = Date().timeIntervalSince(lastShiftTap) < 0.3
            lastShiftTap = Date()
            shift = isDoubleTap ? .locked : shift == .off ? .once : .off
            rebuild()
        case .page(let page):
            self.page = page
            shift = .off
            rebuild()
        case .space, .nextKeyboard:
            break
        }
    }

    @objc private func up(_ button: KeyButton) {
        if button.key.action == .backspace { repeatTimer?.invalidate() }
    }

    @objc private func spaceDown(_ button: KeyButton, event: UIEvent) {
        flushSpace()
        pendingSpace = true
        let start = event.touches(for: button)?.first?.location(in: self).x ?? 0
        spaceTimer = .scheduledTimer(withTimeInterval: 0.35, repeats: false) { [weak self] _ in
            guard let self, pendingSpace else { return }
            pendingSpace = false
            dragOrigin = start
        }
    }

    @objc private func spaceDragged(_ button: KeyButton, event: UIEvent) {
        guard var origin = dragOrigin, let x = event.touches(for: button)?.first?.location(in: self).x else { return }
        let step: CGFloat = 11
        while abs(x - origin) >= step {
            let forward = x > origin
            handler?(.drag(forward: forward))
            origin += forward ? step : -step
        }
        dragOrigin = origin
    }

    @objc private func spaceUp() {
        flushSpace()
        dragOrigin = nil
    }

    @objc private func spaceCancelled() {
        pendingSpace = false
        stopTimers()
    }

    private func flushSpace() {
        spaceTimer?.invalidate()
        guard pendingSpace else { return }
        pendingSpace = false
        handler?(.space)
    }

    private func stopTimers() {
        repeatTimer?.invalidate()
        spaceTimer?.invalidate()
        dragOrigin = nil
    }

    override func willMove(toWindow newWindow: UIWindow?) {
        super.willMove(toWindow: newWindow)
        if newWindow == nil { stopTimers() }
    }
}
