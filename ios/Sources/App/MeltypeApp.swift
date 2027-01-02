// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import SwiftUI

@main
struct MeltypeApp: App {
    var body: some Scene {
        WindowGroup { GuideView() }
    }
}

/// キーボードを追加する手順と、追加したキーボードを試す入力欄。
struct GuideView: View {
    @State private var text = ""

    var body: some View {
        NavigationStack {
            Form {
                // キーボードに隠れないように、いちばん上に置く
                Section {
                    TextField("ここをタップ", text: $text, axis: .vertical).lineLimit(3...).accessibilityIdentifier("trial")
                } header: {
                    Text("ためす")
                } footer: {
                    Text("追加したら、地球儀のキーで Meltype に切り替えて打ってみてください。例: kyouhagoogledekensaku")
                }
                Section("キーボードを追加する") {
                    Text("1. 「設定」アプリで「一般」→「キーボード」→「キーボード」→「新しいキーボードを追加」の順にタップします。")
                    Text("2. 「Meltype」を選びます。「フルアクセスを許可」は要りません。")
                    Text("3. 文字を打つ画面で地球儀のキーを長押しして、「Meltype」を選びます。")
                    Button("設定を開く") {
                        if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) }
                    }
                }
                Section("プライバシー") {
                    Text("変換と学習は、すべてこの端末の中で行います。打った文字を外に送りません。")
                }
            }
            .navigationTitle("Meltype")
        }
    }
}
