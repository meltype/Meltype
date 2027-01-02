// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// 横に並べた候補。タップした候補の番号を chosen に知らせる。
final class CandidateBar: UIScrollView {
    var chosen: ((Int) -> Void)?
    private var shown: CandidateList?
    /// 候補のボタン。作るのに時間がかかるので、余った分も隠して使い回す
    private var buttons: [UIButton] = []
    private var placedSize = CGSize.zero
    private let message = UILabel()

    override init(frame: CGRect) {
        super.init(frame: frame)
        showsHorizontalScrollIndicator = false
        message.font = .monospacedDigitSystemFont(ofSize: 12, weight: .regular)
        message.numberOfLines = 2
        message.textColor = Palette.muted
        message.accessibilityIdentifier = "bar-message"
        addSubview(message)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("init(coder:) は使わない") }

    /// 候補が無いときは text を出す。
    func show(_ candidates: CandidateList?, message text: String?) {
        let items = candidates?.items ?? []
        message.text = items.isEmpty ? text : nil
        // 1 打ごとに何度も呼ばれるので、同じ候補なら何もしない
        guard candidates != shown else { return }
        shown = candidates
        while buttons.count < items.count { buttons.append(makeButton(buttons.count)) }
        for (index, button) in buttons.enumerated() {
            button.isHidden = index >= items.count
            guard index < items.count else { continue }
            // 選んでいる候補は、地を塗らずに太字と色で示す (Android 版と同じ)
            let selected = index == candidates?.selected
            button.titleLabel?.font = .systemFont(ofSize: 20, weight: selected ? .bold : .regular)
            button.setTitleColor(selected ? Palette.accent : Palette.ink, for: .normal)
            button.setTitle(items[index], for: .normal)
        }
        place(items)
        if let selected = candidates?.selected, items.indices.contains(selected) {
            scrollRectToVisible(buttons[selected].frame, animated: false)
        } else {
            contentOffset = .zero
        }
    }

    private func makeButton(_ index: Int) -> UIButton {
        let button = UIButton(type: .custom, primaryAction: UIAction { [weak self] _ in self?.chosen?(index) })
        button.titleLabel?.lineBreakMode = .byTruncatingTail
        button.accessibilityIdentifier = "candidate-\(index)"
        addSubview(button)
        return button
    }

    private func place(_ items: [String]) {
        var x: CGFloat = 4
        for (item, button) in zip(items, buttons) {
            let text = (item as NSString).size(withAttributes: [.font: button.titleLabel?.font ?? .systemFont(ofSize: 20)])
            let width = min(max(44, text.width.rounded(.up) + 30), max(44, frame.width - 8))
            button.frame = CGRect(x: x, y: 4, width: width, height: frame.height - 8)
            x += width
        }
        contentSize = CGSize(width: x + 4, height: frame.height)
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        // スクロールのたびにも呼ばれるので、大きさが変わったときだけ並べ直す
        guard bounds.size != placedSize else { return }
        placedSize = bounds.size
        message.frame = CGRect(x: 12, y: 0, width: max(0, bounds.width - 24), height: bounds.height)
        place(shown?.items ?? [])
    }
}
