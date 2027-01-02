// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 横に並べた候補。タップした候補の番号を chosen に知らせる。
final class CandidateBar: UIScrollView {
    var chosen: ((Int) -> Void)?
    private var buttons: [UIButton] = []
    private let message = UILabel()

    override init(frame: CGRect) {
        super.init(frame: frame)
        showsHorizontalScrollIndicator = false
        message.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        message.textColor = Palette.muted
        message.accessibilityIdentifier = "bar-message"
        addSubview(message)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// 候補が無いときは text を出す。
    func show(_ candidates: CandidateList?, message text: String?) {
        buttons.forEach { $0.removeFromSuperview() }
        buttons = (candidates?.items ?? []).enumerated().map { index, item in
            let selected = index == candidates?.selected
            var configuration = UIButton.Configuration.plain()
            // 選んでいる候補は、地を塗らずに太字と色で示す (Android 版と同じ)
            configuration.attributedTitle = AttributedString(item, attributes: .init([
                .font: UIFont.systemFont(ofSize: 20, weight: selected ? .bold : .regular),
                .foregroundColor: selected ? Palette.accent : Palette.ink,
            ]))
            configuration.titleLineBreakMode = .byTruncatingTail
            configuration.contentInsets = .init(top: 4, leading: 15, bottom: 4, trailing: 15)
            let button = UIButton(configuration: configuration, primaryAction: UIAction { [weak self] _ in self?.chosen?(index) })
            button.accessibilityIdentifier = "candidate-\(index)"
            addSubview(button)
            return button
        }
        message.text = buttons.isEmpty ? text : nil
        setNeedsLayout()
        layoutIfNeeded()
        if let selected = candidates?.selected, buttons.indices.contains(selected) {
            scrollRectToVisible(buttons[selected].frame, animated: false)
        } else {
            contentOffset = .zero
        }
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        message.frame = CGRect(x: 12, y: 0, width: max(0, frame.width - 24), height: frame.height)
        var x: CGFloat = 4
        for button in buttons {
            let width = min(button.intrinsicContentSize.width, max(44, frame.width - 8))
            button.frame = CGRect(x: x, y: 4, width: width, height: frame.height - 8)
            x += width
        }
        contentSize = CGSize(width: x + 4, height: frame.height)
    }
}
