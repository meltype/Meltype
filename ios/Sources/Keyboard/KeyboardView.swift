// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// キーの並び。押したキーを handler に知らせる。シフトとページは画面だけの状態なので、ここで持つ。
final class KeyboardView: UIView {
    enum Event {
        case character(Character, shift: Bool)
        /// 長押しで記号を選んだ。触れたときに入れた文字と入れ替える
        case replaceLast(Character)
        case key(InputSession.VirtualKey)
        case space
        case language(LanguageMode)
        /// 空白キーを長押しして左右に動かした (1 文字分ごと)
        case drag(forward: Bool)
    }

    /// 入力の状態のうち、キーの見た目と空白キーの長押しを決めるもの
    struct Status: Equatable {
        var language = LanguageMode.japanese
        var isComposing = false
        var returnKey = UIReturnKeyType.default
    }

    private enum Shift { case off, once, locked }

    /// 文字のキーか空白キーを押している間の状態
    private enum Press {
        case none
        /// 文字は触れた瞬間に入れてある。長押しすると記号を出す
        case typed(KeyButton)
        /// 空白は長押しで別の働きをするので、離したときに入れる。離す前に次のキーを押したら、先に入れる
        /// (速く打つと、前のキーを離すより次のキーのほうが先に届く)
        case space(start: CGPoint)
        case symbol(SymbolPopup)
        /// 空白キーの長押しで、カーソルか文節の区切りを動かしている
        case dragging(origin: CGFloat)
        case choosing(LanguageMenu)
    }

    var handler: ((Event) -> Void)?
    /// 地球儀のキー。長押しの一覧を iOS が出すので、タッチをそのまま渡す
    var nextKeyboard: (target: Any, action: Selector)?
    var status = Status() {
        // isComposing は長押しの働きだけを決め、見た目は変えない
        didSet { if status.language != oldValue.language || status.returnKey != oldValue.returnKey { refresh() } }
    }

    private var page = KeyPage.letters
    private var shift = Shift.off
    private var lastShiftTap = Date.distantPast
    private var rows: [[KeyButton]] = []
    private var repeatTimer: Timer?
    private var holdTimer: Timer?
    private var press = Press.none
    /// press のキー。次のキーを押したあとに届く、前のキーを離した知らせと区別する
    private var pressed: KeyButton?

    override init(frame: CGRect) {
        super.init(frame: frame)
        refresh()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// 入力欄に入ったとき、そのページから始める。
    func reset(page: KeyPage) {
        cancelPress()
        (self.page, shift) = (page, .off)
        refresh()
    }

    /// 並びと表示を今の状態に合わせる。同じキーのボタンは使い回す。押している間に作り直すと、
    /// 指を離したことが届かず、⌫ の連続削除が止まらなくなる。
    private func refresh() {
        let old: [String: KeyButton] = rows.joined().reduce(into: [:]) { $0[$1.key.identifier] = $1 }
        rows = KeyLayout.rows(page: page, japanese: status.language == .japanese, showsNextKeyboard: nextKeyboard != nil).map { row in
            row.map { key in
                if let button = old[key.identifier], button.key == key { button } else { makeButton(key) }
            }
        }
        let current = Set(rows.joined())
        old.values.filter { !current.contains($0) }.forEach { $0.removeFromSuperview() }
        for button in rows.joined() {
            button.show(face(button.key))
            if button.superview == nil { addSubview(button) }
        }
        setNeedsLayout()
    }

    private func face(_ key: Key) -> KeyButton.Face {
        switch key.action {
        case .text, .page: .text(shift == .off ? key.label : key.label.uppercased(), held: key.held)
        case .shift:
            switch shift {
            case .off: .symbol("shift", name: "シフト")
            case .once: .symbol("shift.fill", name: "シフト、次の 1 文字")
            case .locked: .symbol("capslock.fill", name: "シフト、固定")
            }
        case .backspace: .symbol("delete.left", name: "削除")
        case .nextKeyboard: .symbol("globe", name: "次のキーボード")
        case .space: .blank(mark: page == .letters && status.language == .japanese ? "あ" : "", name: "空白")
        case .enter: returnFace
        }
    }

    private var returnFace: KeyButton.Face {
        switch status.returnKey {
        case .search, .google, .yahoo: .symbol("magnifyingglass", name: "検索")
        case .send: .symbol("paperplane.fill", name: "送信")
        case .done: .symbol("checkmark", name: "完了")
        case .go, .join, .route: .symbol("arrow.right", name: "開く")
        case .next, .continue: .symbol("arrow.right", name: "次へ")
        default: .symbol("return", name: "改行")
        }
    }

    private func makeButton(_ key: Key) -> KeyButton {
        let button = KeyButton(key)
        switch key.action {
        case .nextKeyboard:
            if let nextKeyboard { button.addTarget(nextKeyboard.target, action: nextKeyboard.action, for: .allTouchEvents) }
        case .text, .space:
            button.addTarget(self, action: #selector(pressDown), for: .touchDown)
            button.addTarget(self, action: #selector(pressMoved), for: [.touchDragInside, .touchDragOutside])
            // iOS が画面の端の操作のためにタッチを取り消しても、空白は落とさない
            button.addTarget(self, action: #selector(pressUp), for: [.touchUpInside, .touchUpOutside, .touchCancel])
        default:
            button.addTarget(self, action: #selector(down), for: .touchDown)
            button.addTarget(self, action: #selector(up), for: [.touchUpInside, .touchUpOutside, .touchCancel])
        }
        return button
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        let height = bounds.height / CGFloat(rows.count)
        for (index, row) in rows.enumerated() {
            let total = row.reduce(0) { $0 + $1.key.width }
            // 短い行 (英語の a〜l) のキーは、上の行と同じ幅にして中央に寄せる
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
        finishPress()
        switch button.key.action {
        case .backspace:
            handler?(.key(.back))
            repeatTimer?.invalidate()
            repeatTimer = .scheduledTimer(withTimeInterval: 0.4, repeats: false) { [weak self] _ in
                self?.repeatTimer = .scheduledTimer(withTimeInterval: 0.05, repeats: true) { [weak self] _ in self?.handler?(.key(.back)) }
            }
        case .enter:
            handler?(.key(.enter))
        case .shift:
            let isDoubleTap = Date().timeIntervalSince(lastShiftTap) < 0.3
            lastShiftTap = Date()
            shift = isDoubleTap && shift == .once ? .locked : shift == .off ? .once : .off
            refresh()
        case .page(let page):
            self.page = page
            shift = .off
            refresh()
        case .text, .space, .nextKeyboard:
            break
        }
    }

    @objc private func up(_ button: KeyButton) {
        if button.key.action == .backspace { repeatTimer?.invalidate() }
    }

    // ---- 文字のキーと空白キー ----

    @objc private func pressDown(_ button: KeyButton, event: UIEvent) {
        finishPress()
        pressed = button
        if case .text(let text) = button.key.action {
            press = .typed(button)
            #if PREVIEW
            KeyTiming.shared.measure(event) { type(text) }
            #else
            type(text)
            #endif
        } else {
            press = .space(start: position(button, event) ?? button.center)
        }
        holdTimer = .scheduledTimer(withTimeInterval: 0.3, repeats: false) { [weak self] _ in self?.held() }
    }

    private func held() {
        switch press {
        case .space(let start): spaceHeld(start)
        case .typed(let button):
            guard let symbol = button.key.held else { return }
            let popup = SymbolPopup(symbol, above: button.frame, in: bounds.width)
            addSubview(popup)
            press = .symbol(popup)
        case .none, .symbol, .dragging, .choosing: break
        }
    }

    /// 文字のページでは言語のメニューを出す。変換中と記号のページでは、カーソルか文節の区切りを動かす (Android 版と同じ)。
    private func spaceHeld(_ start: CGPoint) {
        guard page == .letters, !status.isComposing else {
            press = .dragging(origin: start.x)
            return
        }
        let menu = LanguageMenu(current: status.language)
        let size = LanguageMenu.size
        menu.frame.origin = CGPoint(
            x: min(max(0, start.x - size.width / 2), bounds.width - size.width),
            y: bounds.height * CGFloat(rows.count - 1) / CGFloat(rows.count) - size.height
        )
        addSubview(menu)
        press = .choosing(menu)
    }

    @objc private func pressMoved(_ button: KeyButton, event: UIEvent) {
        guard button === pressed, let position = position(button, event) else { return }
        switch press {
        case .none, .typed, .space:
            break
        case .symbol(let popup):
            popup.hover(convert(position, to: popup))
        case .dragging(var origin):
            let step: CGFloat = 12
            while abs(position.x - origin) >= step {
                let forward = position.x > origin
                handler?(.drag(forward: forward))
                origin += forward ? step : -step
            }
            press = .dragging(origin: origin)
        case .choosing(let menu):
            menu.hover(convert(position, to: menu))
        }
    }

    @objc private func pressUp(_ button: KeyButton) {
        if button === pressed { finishPress() }
    }

    private func finishPress() {
        let finished = press
        cancelHold()
        switch finished {
        case .space: handler?(.space)
        case .symbol(let popup): if popup.isChosen, let symbol = popup.symbol.first { handler?(.replaceLast(symbol)) }
        case .choosing(let menu): if let language = menu.chosen { handler?(.language(language)) }
        case .none, .typed, .dragging: break
        }
    }

    private func type(_ text: String) {
        for character in text {
            let shifted = shift != .off && character.isASCII && character.isLetter
            handler?(.character(shifted ? Character(character.uppercased()) : character, shift: shifted))
        }
        if shift == .once {
            shift = .off
            refresh()
        }
    }

    private func cancelHold() {
        holdTimer?.invalidate()
        switch press {
        case .symbol(let popup): popup.removeFromSuperview()
        case .choosing(let menu): menu.removeFromSuperview()
        case .none, .typed, .space, .dragging: break
        }
        press = .none
        pressed = nil
    }

    private func cancelPress() {
        repeatTimer?.invalidate()
        cancelHold()
    }

    private func position(_ button: KeyButton, _ event: UIEvent) -> CGPoint? { event.touches(for: button)?.first?.location(in: self) }

    override func willMove(toWindow newWindow: UIWindow?) {
        super.willMove(toWindow: newWindow)
        if newWindow == nil { cancelPress() }
    }
}
