// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

import UIKit

/// docs/dev/VISUAL_DESIGN.md のパレットの色 (名前の後ろは表の名前)。
enum Palette {
    static let key = dynamic(0xFFFFFF, 0x424148) // Field
    static let keyInk = dynamic(0x3A3348, 0xEDEAF1) // Ink
    static let functionKey = dynamic(0xCBE7F9, 0x3D5568) // Button
    static let functionKeyInk = dynamic(0x075985, 0xCBE6F5) // ButtonInk
    static let accent = dynamic(0x09699C, 0x7FC3E8) // Accent
    static let accentInk = dynamic(0xFFFFFF, 0x112333) // AccentInk
    static let muted = dynamic(0x6B6079, 0xB9B4C3) // Muted

    private static func dynamic(_ light: Int, _ dark: Int) -> UIColor {
        UIColor { color($0.userInterfaceStyle == .dark ? dark : light) }
    }

    private static func color(_ rgb: Int) -> UIColor {
        UIColor(red: CGFloat(rgb >> 16 & 0xFF) / 255, green: CGFloat(rgb >> 8 & 0xFF) / 255, blue: CGFloat(rgb & 0xFF) / 255, alpha: 1)
    }
}
