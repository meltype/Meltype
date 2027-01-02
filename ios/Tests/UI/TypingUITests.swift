// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import XCTest

/// 画面のキーを押して、入力欄に入る文字を確かめる。
final class TypingUITests: XCTestCase {
    private let app = XCUIApplication()

    override func setUp() {
        continueAfterFailure = false
        app.launch()
    }

    func testTrialField_TypesMixedText() {
        let field = app.textViews["trial"]
        XCTAssertTrue(field.waitForExistence(timeout: 20))
        field.tap()
        XCTAssertTrue(key("k").waitForExistence(timeout: 20))
        attach("keyboard")
        for character in "kyouhagoogle" { key(String(character)).tap() }
        let converted = expectation(for: NSPredicate(format: "value == %@", "今日はgoogle"), evaluatedWith: field)
        wait(for: [converted], timeout: 20)
        attach("typing")
        key("enter").tap()
        XCTAssertEqual(field.value as? String, "今日はgoogle")
        attach("committed")
    }

    private func key(_ name: String) -> XCUIElement { app.descendants(matching: .any)["key-\(name)"].firstMatch }

    private func attach(_ name: String) {
        let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
