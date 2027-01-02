// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import XCTest

/// 利用者と同じ手順で、キーボードを追加して打つ。
final class TypingUITests: XCTestCase {
    private let app = XCUIApplication()

    override func setUp() { continueAfterFailure = false }

    func testAddedKeyboard_TypesMixedText() {
        addKeyboardInSettings()
        app.launch()
        let field = app.descendants(matching: .any)["trial"].firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 20))
        field.tap()
        switchToMeltype()
        attach("keyboard")
        // 変換中の文字が空になっても ⌫ を押し続け、離したあとに打った文字が消えないことを、下の入力で確かめる
        for character in "ka" { key(String(character)).tap() }
        key("backspace").press(forDuration: 1.5)
        for character in "kyouhagoogle" { key(String(character)).tap() }
        let converted = expectation(for: NSPredicate(format: "value == %@", "今日はGoogle"), evaluatedWith: field)
        let result = XCTWaiter.wait(for: [converted], timeout: 20)
        attach("typing")
        XCTAssertEqual(result, .completed, "表示: \(field.value ?? "")")
        key("enter").tap()
        XCTAssertEqual(field.value as? String, "今日はGoogle")
        attach("committed")
        key("page-symbols").tap()
        attach("symbols")
        key("page-letters").tap()
        // 空白キーを長押しし、指を離さずに、すぐ上の「English」まで動かす
        key("space").press(forDuration: 0.8, thenDragTo: key("b"))
        attach("english")
        // 数字と記号は、文字の画面のまま打てる
        for character in "ok3" { key(String(character)).tap() }
        // press は離すまで戻らないので、押している間の画面は別のスレッドで撮る
        for second in 1...3 {
            DispatchQueue.global().asyncAfter(deadline: .now() + .seconds(second)) { self.attach("held-\(second)") }
        }
        key("a").press(forDuration: 4)
        XCTAssertEqual(field.value as? String, "今日はGoogleok3@")
        print("MEMORY 拡張: \(app.staticTexts["bar-message"].firstMatch.label)")
    }

    /// 追加しただけでは標準のキーボードのままなので、地球儀で切り替える。
    private func switchToMeltype() {
        for _ in 0..<8 {
            if key("k").waitForExistence(timeout: 10) { return }
            // 初めて切り替えたときに iOS が出す案内
            let guide = button(["続ける", "Continue"])
            if guide.exists { guide.tap() } else { button(["次のキーボード", "Next keyboard"]).tap() }
        }
        attach("not-switched")
        XCTFail("Meltype のキーボードに切り替わらない")
    }

    /// アプリの画面に書いた手順どおりに、キーボードを追加する。
    private func addKeyboardInSettings() {
        let settings = XCUIApplication(bundleIdentifier: "com.apple.Preferences")
        settings.launch()
        for (index, title) in ["General", "Keyboard", "Keyboards", "Add New Keyboard", "Meltype"].enumerated() {
            // 「Keyboard」と「Keyboards, 2」を取り違えないように、後ろに付くのは件数か「…」だけにする
            let row = settings.cells.containing(NSPredicate(format: "label MATCHES %@", "\(title)(…|\\.\\.\\.|, .*)?")).firstMatch
            for _ in 0..<6 where !(row.waitForExistence(timeout: 3) && row.isHittable) { settings.swipeUp(velocity: .slow) }
            attach("settings-\(index)")
            add(XCTAttachment(string: settings.debugDescription))
            XCTAssertTrue(row.isHittable, title)
            row.tap()
        }
        attach("settings-added")
    }

    /// iOS のキーボードの部品は、アプリの言語で名前が変わる。
    private func button(_ labels: [String]) -> XCUIElement { app.buttons.matching(NSPredicate(format: "label IN %@", labels)).firstMatch }

    private func key(_ name: String) -> XCUIElement { app.descendants(matching: .any)["key-\(name)"].firstMatch }

    private func attach(_ name: String) {
        let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
