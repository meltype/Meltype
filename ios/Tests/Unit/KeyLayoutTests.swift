// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import XCTest

final class KeyLayoutTests: XCTestCase {
    /// ページを替えたときに、キーの高さと数字の位置が変わらない。
    func testPages_KeepDigitsOnTopAndSameHeight() {
        for page in [KeyPage.letters, .symbols, .symbols2] {
            let rows = KeyLayout.rows(page: page, japanese: true, showsNextKeyboard: false)
            XCTAssertEqual(rows.count, 5, "\(page)")
            XCTAssertEqual(rows[0].map(\.label).joined(), "1234567890", "\(page)")
        }
    }

    /// 幅が 10 を超えた行だけキーが細くなり、行ごとに幅がずれる。
    func testRows_FitInTenColumns() {
        for page in [KeyPage.letters, .symbols, .symbols2] {
            for japanese in [true, false] {
                for globe in [true, false] {
                    for row in KeyLayout.rows(page: page, japanese: japanese, showsNextKeyboard: globe) {
                        XCTAssertLessThanOrEqual(row.reduce(0) { $0 + $1.width }, 10.0001, "\(page) \(row.map(\.label))")
                    }
                }
            }
        }
    }
}
