// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 押している文字のキーの上に出す吹き出し。文字が入るのは指を離したときなので、押した瞬間に反応を見せる (iOS の標準のキーボードと同じ)。
final class KeyPreview: UIView {
    private let label = UILabel()

    override init(frame: CGRect) {
        super.init(frame: frame)
        isUserInteractionEnabled = false
        isHidden = true
        backgroundColor = Palette.menu
        layer.cornerRadius = 10
        layer.shadowOpacity = 0.3
        layer.shadowRadius = 4
        layer.shadowOffset = CGSize(width: 0, height: 1)
        label.textAlignment = .center
        label.textColor = Palette.ink
        label.font = .systemFont(ofSize: 32)
        label.adjustsFontSizeToFitWidth = true
        addSubview(label)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// key はキーの範囲、width はキーの並びの幅。
    func show(_ text: String, above key: CGRect, in width: CGFloat) {
        let size = CGSize(width: key.width + 16, height: key.height)
        frame = CGRect(x: min(max(0, key.midX - size.width / 2), width - size.width), y: key.minY - size.height + 6, width: size.width, height: size.height)
        layer.shadowPath = UIBezierPath(roundedRect: bounds, cornerRadius: layer.cornerRadius).cgPath
        label.frame = bounds.insetBy(dx: 2, dy: 0)
        label.text = text
        isHidden = false
    }
}
