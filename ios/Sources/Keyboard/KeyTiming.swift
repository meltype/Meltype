// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

#if PREVIEW
import UIKit

/// 試用版で、実機の打鍵の遅れを候補の欄に出す。
final class KeyTiming {
    static let shared = KeyTiming()

    /// 直近の打鍵の、キーに触れてから処理を始めるまでと、処理そのもの (ミリ秒)
    private var recent: [(wait: Double, work: Double)] = []

    func measure(_ event: UIEvent, _ action: () -> Void) {
        let start = ProcessInfo.processInfo.systemUptime
        action()
        let end = ProcessInfo.processInfo.systemUptime
        recent.append((wait: (start - event.timestamp) * 1000, work: (end - start) * 1000))
        if recent.count > 30 { recent.removeFirst() }
    }

    var summary: String {
        func text(_ values: [Double]) -> String {
            let sorted = values.sorted()
            return sorted.isEmpty ? "-" : String(format: "%.0f/%.0f", sorted[sorted.count / 2], sorted[sorted.count - 1])
        }
        return "待ち \(text(recent.map(\.wait)))・処理 \(text(recent.map(\.work))) ms"
    }
}
#endif
