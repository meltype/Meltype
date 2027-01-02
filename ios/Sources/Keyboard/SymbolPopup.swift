// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 文字のキーの長押しで、キーの上に出す記号。指を離すと入り、指を外へ動かすとやめる。タッチは KeyboardView から受け取る。
final class SymbolPopup: UIView {
    let symbol: String
    private let label = UILabel()
    /// 指を離したら symbol を入れるか
    private(set) var isChosen = true { didSet { highlight() } }

    /// key はキーの範囲、width はキーの並びの幅。
    init(_ symbol: String, above key: CGRect, in width: CGFloat) {
        self.symbol = symbol
        let size = CGSize(width: key.width + 16, height: key.height)
        super.init(frame: CGRect(x: min(max(0, key.midX - size.width / 2), width - size.width), y: key.minY - size.height, width: size.width, height: size.height))
        isUserInteractionEnabled = false
        backgroundColor = Palette.menu
        layer.cornerRadius = 10
        layer.shadowOpacity = 0.3
        layer.shadowRadius = 4
        layer.shadowOffset = CGSize(width: 0, height: 1)
        layer.shadowPath = UIBezierPath(roundedRect: bounds, cornerRadius: layer.cornerRadius).cgPath
        label.frame = bounds.insetBy(dx: 4, dy: 4)
        label.layer.cornerRadius = 7
        label.clipsToBounds = true
        label.textAlignment = .center
        label.font = .systemFont(ofSize: 26)
        label.text = symbol
        addSubview(label)
        highlight()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// 指が動いた。point はこの View の座標
    func hover(_ point: CGPoint) {
        // 指はキーの上にあるままなので、すぐ下のキーの範囲も選んでいるとみなす。左右と上の余裕は、押している間の指のずれの分
        let area = CGRect(x: 0, y: 0, width: bounds.width, height: bounds.height * 2).insetBy(dx: -20, dy: -20)
        if area.contains(point) != isChosen { isChosen.toggle() }
    }

    private func highlight() {
        label.backgroundColor = isChosen ? Palette.accent : .clear
        label.textColor = isChosen ? Palette.accentInk : Palette.ink
    }
}
