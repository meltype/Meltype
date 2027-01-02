// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import SwiftUI

/// 端末に追加したキーボード (拡張) を、ほかのアプリから使うテストのための入力欄。配布しない。
@main
struct HostApp: App {
    @State private var text = ""

    var body: some Scene {
        WindowGroup { TextField("入力", text: $text).accessibilityIdentifier("host").padding() }
    }
}
