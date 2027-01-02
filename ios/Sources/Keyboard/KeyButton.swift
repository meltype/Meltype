// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 1 つのキー。隣のキーとの隙間も押せるように、見えるキーより広い範囲で触れる。
final class KeyButton: UIControl {
    /// キーに書くもの。name は読み上げに使う
    enum Face {
        /// held は右上に小さく書く、長押しで入る記号
        case text(String, held: String?)
        case symbol(String, name: String)
        /// 空白キー。mark は右下に小さく書く文字
        case blank(mark: String, name: String)
    }

    let key: Key
    private let face = UIView()
    private let label = UILabel()
    private let icon = UIImageView()
    private let mark = UILabel()

    init(_ key: Key) {
        self.key = key
        super.init(frame: .zero)
        let isAccent = key.action == .enter
        face.backgroundColor = isAccent ? Palette.accent : Palette.key
        face.layer.cornerRadius = 8
        face.isUserInteractionEnabled = false
        addSubview(face)
        label.textColor = Palette.ink
        label.textAlignment = .center
        label.adjustsFontSizeToFitWidth = true
        label.minimumScaleFactor = 0.6
        icon.tintColor = isAccent ? Palette.accentInk : Palette.ink
        icon.contentMode = .center
        icon.preferredSymbolConfiguration = .init(pointSize: 18)
        mark.textColor = Palette.muted
        mark.textAlignment = .right
        mark.font = .systemFont(ofSize: key.action == .space ? 11 : 9)
        [label, icon, mark].forEach(face.addSubview)
        isAccessibilityElement = true
        accessibilityIdentifier = key.identifier
        accessibilityTraits = .keyboardKey
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    func show(_ content: Face) {
        (label.text, icon.image, mark.text) = (nil, nil, nil)
        switch content {
        case .text(let text, let held):
            mark.text = held
            label.text = text
            label.font = .systemFont(ofSize: text.count > 1 ? 16 : 23)
            accessibilityLabel = text
        case .symbol(let symbol, let name):
            icon.image = UIImage(systemName: symbol)
            accessibilityLabel = name
        case .blank(let text, let name):
            mark.text = text
            accessibilityLabel = name
        }
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        face.frame = bounds.insetBy(dx: 3, dy: 5)
        label.frame = face.bounds.insetBy(dx: 2, dy: 0)
        icon.frame = face.bounds
        mark.frame = if key.action == .space {
            CGRect(x: 0, y: face.bounds.height - 20, width: face.bounds.width - 9, height: 16)
        } else {
            CGRect(x: 0, y: 1, width: face.bounds.width - 4, height: 13)
        }
    }

    override var isHighlighted: Bool {
        didSet { face.alpha = isHighlighted ? 0.55 : 1 }
    }
}
