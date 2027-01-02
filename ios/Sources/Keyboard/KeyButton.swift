// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 1 つのキー。隣のキーとの隙間も押せるように、見えるキーより広い範囲で触れる。
final class KeyButton: UIControl {
    let key: Key
    private let face = UIView()
    private let label = UILabel()

    init(_ key: Key, title: String, highlighted: Bool) {
        self.key = key
        super.init(frame: .zero)
        let isCharacter = if case .character = key.action { true } else { key.action == .space }
        let isAccent = highlighted || key.action == .enter
        face.backgroundColor = isAccent ? Palette.accent : isCharacter ? Palette.key : Palette.functionKey
        label.textColor = isAccent ? Palette.accentInk : isCharacter ? Palette.keyInk : Palette.functionKeyInk
        label.text = title
        label.font = .systemFont(ofSize: isCharacter && key.action != .space ? 23 : 16)
        label.textAlignment = .center
        label.adjustsFontSizeToFitWidth = true
        label.minimumScaleFactor = 0.6
        face.layer.cornerRadius = 7
        face.isUserInteractionEnabled = false
        addSubview(face)
        face.addSubview(label)
        isAccessibilityElement = true
        accessibilityIdentifier = key.identifier
        accessibilityLabel = Self.spokenName(key) ?? title
        accessibilityTraits = .keyboardKey
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    override func layoutSubviews() {
        super.layoutSubviews()
        face.frame = bounds.insetBy(dx: 2.5, dy: 4)
        label.frame = face.bounds.insetBy(dx: 2, dy: 0)
    }

    override var isHighlighted: Bool {
        didSet { face.alpha = isHighlighted ? 0.55 : 1 }
    }

    private static func spokenName(_ key: Key) -> String? {
        switch key.action {
        case .shift: "シフト"
        case .backspace: "削除"
        case .nextKeyboard: "次のキーボード"
        case .language: "日本語と英数の切り替え"
        default: nil
        }
    }
}
