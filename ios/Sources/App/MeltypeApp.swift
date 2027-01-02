// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import SwiftUI

@main
struct MeltypeApp: App {
    var body: some Scene {
        WindowGroup { GuideView() }
    }
}

/// キーボードを追加する手順と、追加する前に試せる入力欄。
struct GuideView: View {
    @State private var text = ""

    var body: some View {
        NavigationStack {
            Form {
                Section("キーボードを追加する") {
                    Text("1. 「設定」アプリで「一般」→「キーボード」→「キーボード」→「新しいキーボードを追加」の順にタップします。")
                    Text("2. 「Meltype」を選びます。「フルアクセスを許可」は要りません。")
                    Text("3. 文字を打つ画面で地球儀のキーを長押しして、「Meltype」を選びます。")
                    Button("設定を開く") {
                        if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) }
                    }
                }
                Section {
                    TrialField(text: $text).frame(minHeight: 88)
                } header: {
                    Text("ためす")
                } footer: {
                    Text("この欄では、追加する前でも Meltype で打てます。例: kyouhagoogledekensaku")
                }
                Section("プライバシー") {
                    Text("変換と学習は、すべてこの端末の中で行います。打った文字を外に送りません。")
                }
            }
            .navigationTitle("Meltype")
        }
    }
}

private struct TrialField: UIViewRepresentable {
    @Binding var text: String

    func makeUIView(context: Context) -> MeltypeTextView {
        let view = MeltypeTextView()
        view.font = .preferredFont(forTextStyle: .body)
        view.backgroundColor = .clear
        view.accessibilityIdentifier = "trial"
        view.delegate = context.coordinator
        return view
    }

    func updateUIView(_ view: MeltypeTextView, context: Context) {}

    func makeCoordinator() -> Coordinator { Coordinator(text: $text) }

    final class Coordinator: NSObject, UITextViewDelegate {
        private let text: Binding<String>

        init(text: Binding<String>) { self.text = text }

        func textViewDidChange(_ view: UITextView) { text.wrappedValue = view.text }
    }
}

/// 端末で選んでいるキーボードに関係なく、Meltype のキーボードを出す入力欄。
final class MeltypeTextView: UITextView {
    private let keyboard = KeyboardViewController()

    override var inputViewController: UIInputViewController? { keyboard }
}
