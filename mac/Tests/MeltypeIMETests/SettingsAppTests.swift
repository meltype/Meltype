// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import Foundation
import XCTest
@testable import MeltypeIME

final class SettingsAppTests: XCTestCase {
    private var root: URL!

    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
    }

    override func tearDownWithError() throws {
        try FileManager.default.removeItem(at: root)
    }

    private func install(_ folder: String, version: String) throws -> URL {
        let app = root.appendingPathComponent("\(folder)/Meltype Settings.app", isDirectory: true)
        let contents = app.appendingPathComponent("Contents", isDirectory: true)
        try FileManager.default.createDirectory(at: contents, withIntermediateDirectories: true)
        let info = try PropertyListSerialization.data(
            fromPropertyList: ["CFBundleShortVersionString": version], format: .xml, options: 0)
        try info.write(to: contents.appendingPathComponent("Info.plist"))
        return app
    }

    // issue #3562
    func testFindsSameVersionAmongCopies() throws {
        let old = try install("old", version: "1.8.0-pre.3")
        let current = try install("current", version: "1.8.0")
        XCTAssertEqual(SettingsApp.find(version: "1.8.0", in: [old, current]), current)
        XCTAssertEqual(SettingsApp.find(version: "1.8.0", in: [current, old]), current)
        XCTAssertNil(SettingsApp.find(version: "1.8.0", in: [old]))
    }

    func testFindsAppReplacedAfterFirstLookup() throws {
        let app = try install("app", version: "1.8.0")
        XCTAssertNil(SettingsApp.find(version: "1.9.0", in: [app]))
        XCTAssertEqual(try install("app", version: "1.9.0"), app)
        XCTAssertEqual(SettingsApp.find(version: "1.9.0", in: [app]), app)
    }
}
