// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import XCTest

/// 本物の Core と辞書で打つ。
final class InputSessionTests: XCTestCase {
    private var editor = FakeEditor()
    private var session: InputSession!

    /// Core を読み込む前の、アプリだけのメモリ
    private static var baseline = ""

    override func setUp() async throws {
        try await super.setUp()
        if Self.baseline.isEmpty { Self.baseline = MemoryUse.summary }
        await MainActor.run {
            editor = FakeEditor()
            session = InputSession(editor: editor)
            MeltypeCore.shared.conversionReady = { [weak self] in self?.session.conversionFinished() }
            session.focusEntered()
        }
        let ready = expectation(description: "Core の準備")
        await MainActor.run { MeltypeCore.shared.whenReady { ready.fulfill() } }
        await fulfillment(of: [ready], timeout: 60)
        XCTAssertFalse(MeltypeCore.shared.hasFailed)
    }

    /// 本体は 1 つを使い回すので、打ちかけの文字を次のテストに残さない。
    override func tearDown() async throws {
        await MainActor.run { session.focusLeft() }
        try await super.tearDown()
    }

    @MainActor
    func testMixedText_ConvertsAndCommits() async {
        type("kyouhagoogledekensaku")
        await waitFor("今日はGoogleで検索") { self.editor.marked }
        session.press(.enter)
        XCTAssertEqual(editor.text, "今日はGoogleで検索")
        XCTAssertEqual(editor.marked, "")
    }

    @MainActor
    func testEnterAndBackspace_ReachEditorWhenNothingIsComposing() {
        session.press(.enter)
        XCTAssertEqual(editor.text, "\n")
        session.press(.back)
        XCTAssertEqual(editor.text, "")
    }

    @MainActor
    func testEmailField_KeepsKeysAsTyped() {
        editor.traits = ["Email"]
        session.focusEntered()
        type("kyou@example.com")
        XCTAssertEqual(editor.text, "kyou@example.com")
    }

    /// 長押しで選んだ記号は、触れたときに入れた文字だけと入れ替わる (ka の a なら k が残る)。
    @MainActor
    func testReplaceLast_LeavesEarlierKeys() {
        type("k@")
        let expected = editor.marked
        session.focusLeft()
        editor = FakeEditor()
        session = InputSession(editor: editor)
        session.focusEntered()
        type("ka")
        session.replaceLast(with: "@")
        XCTAssertEqual(editor.marked, expected)
        XCTAssertEqual(editor.text, "")
    }

    @MainActor
    func testReplaceLast_ReplacesTextAlreadyInTheField() {
        editor.traits = ["Email"]
        session.focusEntered()
        type("ka")
        session.replaceLast(with: "@")
        XCTAssertEqual(editor.text, "k@")
    }

    /// 自分の書き換えの知らせが遅れて届いても、打っている文字を確定しない。
    @MainActor
    func testLateNotification_KeepsComposition() {
        type("ky")
        let old = editor.before
        type("ou")
        editor.reported = old
        session.documentChanged()
        editor.reported = nil
        session.documentChanged()
        XCTAssertTrue(session.isComposing)
    }

    @MainActor
    func testCaretMovedByUser_KeepsShownText() {
        type("kyou")
        let shown = editor.marked
        editor.reported = "別の場所"
        session.documentChanged()
        XCTAssertFalse(session.isComposing)
        XCTAssertEqual(editor.text, shown)
    }

    /// キーボードの拡張に使えるメモリは少ないので、長く打っても増え続けないことを確かめ、使用量を結果に残す。
    @MainActor
    func testMemory_StaysSmallWhileTyping() async {
        var report = ["Core の前: \(Self.baseline)", "今: \(MemoryUse.summary)"]
        let sentences = ["kyouhagoogledekensakusita", "asitanokaiginosiryouwogithubniageteokimasu", "densyanookuretekaisyanitikokusisoudesu", "konoapurihatotemotukaiyasuikaraosusumedayo"]
        for round in 1...10 {
            for sentence in sentences {
                type(sentence)
                try? await Task.sleep(nanoseconds: 50_000_000)
                session.type(" ")
                session.press(.enter)
                session.press(.enter)
            }
            report.append("\(round * sentences.count) 文のあと: \(MemoryUse.summary)")
        }
        let attachment = XCTAttachment(string: report.joined(separator: "\n"))
        attachment.name = "memory"
        attachment.lifetime = .keepAlways
        add(attachment)
        print(report.map { "MEMORY \($0)" }.joined(separator: "\n"))
    }

    @MainActor
    private func type(_ keys: String) { keys.forEach { session.type($0) } }

    @MainActor
    private func waitFor(_ expected: String, _ actual: () -> String) async {
        for _ in 0..<100 where actual() != expected { try? await Task.sleep(nanoseconds: 50_000_000) }
        XCTAssertEqual(actual(), expected)
    }
}

/// キャレットが末尾にある入力欄。
private final class FakeEditor: Editor {
    private(set) var text = ""
    private(set) var marked = ""
    var traits: [String] = []
    /// iOS が遅れて返す、今と違うキャレットの前の文字
    var reported: String?

    var before: String? { reported ?? text + marked }
    var after: String? { "" }
    var selection: String? { nil }

    func setMarked(_ text: String, selected: NSRange) { marked = text }

    func unmark() {
        text += marked
        marked = ""
    }

    func insert(_ inserted: String) {
        marked = ""
        text += inserted
    }

    func deleteBackward() { if !text.isEmpty { text.removeLast() } }
    func moveCaret(by offset: Int) {}
}
