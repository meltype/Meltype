// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 空白キーの長押しで出す言語のメニュー。指を離さずに行まで動かして選ぶので、タッチは KeyboardView から受け取る。
final class LanguageMenu: UIView {
    private static let items: [(mode: LanguageMode, label: String)] = [(.japanese, "日本語（自動判別）"), (.alphanumeric, "English")]
    private static let rowHeight: CGFloat = 46
    private static let padding: CGFloat = 8
    static let size = CGSize(width: 236, height: rowHeight * CGFloat(items.count) + padding * 2)

    private let rows: [UILabel]
    private var hovered: Int? { didSet { highlight() } }

    var chosen: LanguageMode? { hovered.map { Self.items[$0].mode } }

    init(current: LanguageMode) {
        rows = Self.items.map { item in
            let row = UILabel()
            row.text = (item.mode == current ? "  ✓  " : "       ") + item.label
            row.font = .systemFont(ofSize: 17)
            row.layer.cornerRadius = 10
            row.clipsToBounds = true
            return row
        }
        super.init(frame: CGRect(origin: .zero, size: Self.size))
        isUserInteractionEnabled = false
        backgroundColor = Palette.menu
        layer.cornerRadius = 16
        layer.shadowOpacity = 0.25
        layer.shadowRadius = 10
        layer.shadowOffset = CGSize(width: 0, height: 3)
        for (index, row) in rows.enumerated() {
            row.frame = CGRect(x: Self.padding, y: Self.padding + Self.rowHeight * CGFloat(index), width: Self.size.width - Self.padding * 2, height: Self.rowHeight)
            addSubview(row)
        }
        highlight()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// 指が動いた。point はこの View の座標
    func hover(_ point: CGPoint) {
        let next = rows.firstIndex { $0.frame.contains(point) }
        if next != hovered { hovered = next }
    }

    private func highlight() {
        for (index, row) in rows.enumerated() {
            row.backgroundColor = index == hovered ? Palette.accent : .clear
            row.textColor = index == hovered ? Palette.accentInk : Palette.ink
        }
    }
}
