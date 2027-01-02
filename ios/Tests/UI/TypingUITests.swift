// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import XCTest

/// 画面のキーを押して、入力欄に入る文字を確かめる。
final class TypingUITests: XCTestCase {
    private var app = XCUIApplication()

    override func setUp() { continueAfterFailure = false }

    func testTrialField_TypesMixedText() {
        app.launch()
        typeMixedText(in: app.textViews["trial"], name: "trial")
    }

    /// 端末に追加した拡張を、ほかのアプリで使う。拡張はアプリと別のプロセスで動く。
    func testExtension_TypesInAnotherApp() {
        addKeyboardInSettings()
        app = XCUIApplication(bundleIdentifier: "app.meltype.ios.testhost")
        app.launch()
        app.textFields["host"].tap()
        // 追加しただけでは標準のキーボードのままなので、地球儀で切り替える
        let next = app.buttons["Next keyboard"]
        for _ in 0..<4 where !key("k").waitForExistence(timeout: 5) && next.exists { next.tap() }
        typeMixedText(in: app.textFields["host"], name: "extension")
        print("MEMORY 拡張: \(app.staticTexts["bar-message"].firstMatch.label)")
    }

    /// アプリの画面に書いた手順どおりに、キーボードをオンにする。
    private func addKeyboardInSettings() {
        app.launch()
        app.buttons["設定を開く"].tap()
        let settings = XCUIApplication(bundleIdentifier: "com.apple.Preferences")
        let keyboards = settings.staticTexts["Keyboards"]
        let opened = keyboards.waitForExistence(timeout: 20)
        attach("settings")
        add(XCTAttachment(string: settings.debugDescription))
        XCTAssertTrue(opened)
        keyboards.tap()
        let toggle = settings.switches["Meltype"]
        let listed = toggle.waitForExistence(timeout: 10)
        attach("settings-keyboards")
        XCTAssertTrue(listed)
        if toggle.value as? String != "1" {
            // 行の中央では切り替わらないので、右端のスイッチを押す
            toggle.coordinate(withNormalizedOffset: CGVector(dx: 0.92, dy: 0.5)).tap()
        }
        attach("settings-on")
        XCTAssertEqual(toggle.value as? String, "1")
    }

    private func typeMixedText(in field: XCUIElement, name: String) {
        XCTAssertTrue(field.waitForExistence(timeout: 20))
        field.tap()
        let appeared = key("k").waitForExistence(timeout: 20)
        attach("\(name)-keyboard")
        XCTAssertTrue(appeared)
        for character in "kyouhagoogle" { key(String(character)).tap() }
        let converted = expectation(for: NSPredicate(format: "value == %@", "今日はGoogle"), evaluatedWith: field)
        let result = XCTWaiter.wait(for: [converted], timeout: 20)
        attach("\(name)-typing")
        XCTAssertEqual(result, .completed, "表示: \(field.value ?? "")")
        key("enter").tap()
        XCTAssertEqual(field.value as? String, "今日はGoogle")
        attach("\(name)-committed")
    }

    private func key(_ name: String) -> XCUIElement { app.descendants(matching: .any)["key-\(name)"].firstMatch }

    private func attach(_ name: String) {
        let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
