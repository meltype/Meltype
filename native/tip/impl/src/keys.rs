// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

//! キーを受け取るか (TSF の OnTestKeyDown で、本体の処理を待たずに決める)。OS から読んだ事実だけを受け取る純粋関数。
//! 受け取ったキーを本体が使わなければ SendInput で送り直すしかなく、送り直したキーは届かないアプリがあり、後から打ったキーと順番が入れ替わる。
//! そのため本体が先に知らせたキー (ImeCapture) だけを受け取り、それ以外はアプリに通す (docs/dev/TSF_DESIGN.md「キーの流れ」)。

use serde::Deserialize;

use crate::protocol::{Capture, Shortcut};

pub const VK_SPACE: u8 = 0x20;
pub const VK_CAPS_LOCK: u8 = 0x14;
/// 半角/全角。JIS の半角/全角キーは単独押しで 0xF3 の解放と 0xF4 の押下、Alt との組み合わせで 0x19 の押下を通知する。US の Alt+` も 0x19 になる
pub const VK_HANKAKU: u8 = 0x19;
pub const VK_GRAVE: u8 = 0xC0;
/// カタカナ/ひらがな キー。Windows は VK_OEM_COPY (0xF2)、ほかの OS のフロントは VK_KANA (0x15) で送るので 0x15 にそろえる
pub const VK_KANA: u8 = 0x15;
pub const VK_EISU: u8 = 0xF0;

/// 押している修飾キー。JSON では Meltype.Input.ShortcutModifiers のビット (Shift=1, Ctrl=2, Alt=4, Win=8)
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize)]
#[serde(try_from = "u8")]
pub struct Modifiers {
    pub shift: bool,
    pub ctrl: bool,
    pub alt: bool,
    pub win: bool,
}

impl Modifiers {
    pub const NONE: Modifiers = Modifiers { shift: false, ctrl: false, alt: false, win: false };
    pub const SHIFT: Modifiers = Modifiers { shift: true, ..Modifiers::NONE };
    pub const ALT: Modifiers = Modifiers { alt: true, ..Modifiers::NONE };

    /// Ctrl・Alt・Windows キーのどれかを押している (ショートカットとしてアプリに渡すキー)
    pub fn system(self) -> bool {
        self.ctrl || self.alt || self.win
    }

    /// TSF の修飾キー (TF_MOD_*: Alt=1, Ctrl=2, Shift=4)。Win は TSF では表せない
    fn tsf(self) -> u32 {
        u32::from(self.alt) | u32::from(self.ctrl) << 1 | u32::from(self.shift) << 2
    }
}

impl TryFrom<u8> for Modifiers {
    type Error = &'static str;

    fn try_from(bits: u8) -> Result<Self, Self::Error> {
        if bits > 0b1111 {
            return Err("修飾キーは Shift・Ctrl・Alt・Win の 4 ビット");
        }
        Ok(Modifiers { shift: bits & 1 != 0, ctrl: bits & 2 != 0, alt: bits & 4 != 0, win: bits & 8 != 0 })
    }
}

pub fn normalize(vk: u8) -> u8 {
    match vk {
        0xF3 | 0xF4 => VK_HANKAKU,
        0xF2 => VK_KANA,
        _ => vk,
    }
}

/// キーボードの物理キー
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ScanCode {
    pub code: u32,
    pub extended: bool,
}

/// キーの通知の段階
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Phase {
    /// OnTestKeyDown・OnTestKeyUp: 受け取るかを答える。false と答えると、ふつうは続く OnKeyDown・OnKeyUp が来ない
    Test,
    /// OnKeyDown・OnKeyUp。OnTest* を経ずに呼ぶアプリもある
    Handle,
}

/// 押下を本体に送ったキー
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Sent {
    /// 押したときの物理キー (解放にも同じものを付ける)
    pub scan: ScanCode,
    /// ImeKeyRelease.Interrupted
    pub interrupted: bool,
}

/// 解放の通知の扱い
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Release {
    /// アプリに渡さない
    pub eat: bool,
    /// 本体に KeyReleased で送る
    pub send: Option<Sent>,
}

/// 押下の通知を受け、解放の通知をまだ受けていないキー。添字は正規化した仮想キー
pub struct DownKeys {
    /// 押下を受け取って送り直していない (解放もアプリに渡さない)
    eaten: [bool; 256],
    sent: [Option<Sent>; 256],
}

impl Default for DownKeys {
    fn default() -> Self {
        DownKeys { eaten: [false; 256], sent: [None; 256] }
    }
}

impl DownKeys {
    /// 押下の通知 (受け取らないキーも)。ほかのキーを押したまま離したかを ImeKeyRelease.Interrupted で送るため、押しているほかのキーに印を付ける
    pub fn pressed(&mut self, vk: u8) {
        for (slot, sent) in self.sent.iter_mut().enumerate() {
            if let Some(sent) = sent
                && slot != usize::from(vk)
            {
                sent.interrupted = true;
            }
        }
    }

    /// 受け取った押下。解放も受け取れるよう記録し、押したままの繰り返しかを返す
    pub fn eat(&mut self, vk: u8) -> bool {
        let was_down = std::mem::replace(&mut self.eaten[usize::from(vk)], true);
        // JIS 配列の英数 (CapsLock の位置) とカタカナ/ひらがな (VK_OEM_COPY -> VK_KANA) は
        // 解放の通知が来ず、押し直しても lParam の bit 30 が立ったままになることがある。
        // 押下ごとに別の打鍵として送る (#2995, #3664)。
        was_down && !matches!(vk, VK_EISU | VK_KANA)
    }

    /// 受け取った押下をアプリに送り直した: 解放もアプリに渡す
    pub fn pass_release(&mut self, vk: u8) {
        self.eaten[usize::from(vk)] = false;
    }

    /// 押下を本体に送った。others_held: ほかの修飾キーを押していた。押したままの繰り返しは、最初の押下の記録のままにする
    pub fn sent(&mut self, vk: u8, scan: ScanCode, others_held: bool) {
        let others_held = others_held || self.sent.iter().enumerate().any(|(slot, s)| s.is_some() && slot != usize::from(vk));
        self.sent[usize::from(vk)].get_or_insert(Sent { scan, interrupted: others_held });
    }

    /// 解放の通知。アプリに渡すかは押下を受け取ったかで決め、本体の答えを待たない (ImeEvent.KeyReleased)。
    /// アプリに渡す解放は、Test で送る (false と答えると Handle が来ない)。渡さない解放は Test では答えるだけにし、続く Handle で送る
    pub fn release(&mut self, vk: u8, phase: Phase) -> Release {
        let slot = usize::from(vk);
        let eat = match phase {
            Phase::Test => self.eaten[slot],
            Phase::Handle => std::mem::take(&mut self.eaten[slot]),
        };
        let send = if phase == Phase::Test && eat { None } else { self.sent[slot].take() };
        Release { eat, send }
    }

    /// 解放の通知が届かなくなった (スレッドが前面でなくなった)
    pub fn clear(&mut self) {
        *self = DownKeys::default();
    }
}

/// US 配列の Alt + ` は 0x19 で届くので、物理キー (スキャンコード 0x29 で、今の配列で修飾なしなら ` を出すキー) なら ` に戻す。
/// grave_key: 今の配列で、スキャンコード 0x29 のキーが出す仮想キー
pub fn normalize_shortcut(vk: u8, scan: ScanCode, grave_key: Option<u8>) -> u8 {
    let grave = scan == ScanCode { code: 0x29, extended: false } && grave_key == Some(VK_GRAVE);
    if grave && normalize(vk) == VK_HANKAKU { VK_GRAVE } else { normalize(vk) }
}

/// 修飾キーだけのキー (Shift・Ctrl・Alt・Windows キー)
pub fn is_modifier(vk: u8) -> bool {
    matches!(vk, 0x10..=0x12 | 0xA0..=0xA5 | 0x5B | 0x5C)
}

impl Shortcut {
    pub fn matches(&self, vk: u8, modifiers: Modifiers) -> bool {
        !is_modifier(self.vk) && self.modifiers == modifiers && normalize(vk) == normalize(self.vk)
    }
}

/// 応答がまだ無い・つながらないときに受け取るキー: 日本語入力として文字と、入力モードのキー
/// (半角/全角・US 配列の Alt + `・JIS の半角/全角の 2 つのコード・英数・かな・Shift+Space)
pub fn fallback_capture() -> Capture {
    let shortcut = |vk, modifiers| Shortcut { vk, modifiers };
    Capture {
        printable_ascii: true,
        layout_keys: Vec::new(),
        shortcuts: vec![
            shortcut(VK_HANKAKU, Modifiers::NONE),
            shortcut(VK_GRAVE, Modifiers::ALT),
            shortcut(0xF3, Modifiers::NONE),
            shortcut(0xF4, Modifiers::NONE),
            shortcut(VK_EISU, Modifiers::NONE),
            shortcut(VK_KANA, Modifiers::NONE),
            shortcut(VK_SPACE, Modifiers::SHIFT),
        ],
        ctrl_keys_while_composing: Vec::new(),
    }
}

pub fn captures(capture: &Capture, vk: u8, modifiers: Modifiers) -> bool {
    capture.shortcuts.iter().any(|s| s.matches(vk, modifiers))
}

/// ITfKeystrokeMgr::PreserveKey に登録するキー
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct PreservedKey {
    pub vk: u8,
    pub edge: Edge,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Edge {
    Down(Modifiers),
    /// 受け取った主キーの解放。Alt を先に離しても対にするので、修飾キーによらない
    Up,
}

impl PreservedKey {
    /// TF_PRESERVEDKEY の uModifiers
    pub fn tsf_modifiers(&self) -> u32 {
        const TF_MOD_ON_KEYUP: u32 = 0x0200;
        const TF_MOD_IGNORE_ALL_MODIFIER: u32 = 0x0400;
        match self.edge {
            Edge::Down(modifiers) => modifiers.tsf(),
            Edge::Up => TF_MOD_ON_KEYUP | TF_MOD_IGNORE_ALL_MODIFIER,
        }
    }
}

/// 修飾キー付きの切り替えキー (Ctrl+Space など)。TSF に登録しないと IME に届かない。
/// grave_key: 今の配列で、スキャンコード 0x29 のキーが出す仮想キー (US 配列の Alt + ` は 0x19 で届く)
pub fn preserved_keys(shortcuts: &[Shortcut], grave_key: Option<u8>) -> Vec<PreservedKey> {
    let mut keys: Vec<PreservedKey> = Vec::new();
    // TSF は Win を表す修飾キーを持たないので、Win を含む組み合わせは通常のキーの通知で受け取る。
    // CapsLock は Meltype.exe のフックが止めて知らせる (TSF に届いた時点で OS がロックを切り替えている)
    for shortcut in shortcuts.iter().filter(|s| s.modifiers != Modifiers::NONE && !s.modifiers.win && !is_modifier(s.vk) && s.vk != VK_CAPS_LOCK) {
        let mut codes = vec![shortcut.vk];
        if normalize(shortcut.vk) == VK_HANKAKU || (shortcut.vk == VK_GRAVE && grave_key == Some(VK_GRAVE)) {
            codes.extend([VK_HANKAKU, 0xF3, 0xF4]);
        }
        if normalize(shortcut.vk) == VK_KANA {
            codes.push(0xF2);
        }
        for vk in codes {
            for edge in [Edge::Down(shortcut.modifiers), Edge::Up] {
                let key = PreservedKey { vk, edge };
                if !keys.contains(&key) {
                    keys.push(key);
                }
            }
        }
    }
    keys
}

/// アプリに通す理由
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Pass {
    Disabled,
    NotHandled,
    Menu,
    Shortcut,
    NoField,
    Numpad,
    NotCaptured,
}

/// 変換していないときのキーの扱い
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Idle {
    /// 受け取るように言われたキー (Space・入力モードのキーなど)。意味は本体が決める
    Shortcut,
    /// 受け取る文字。パスワード欄でなければ受け取る
    Text,
    Pass(Pass),
}

/// 変換中のキーの扱い
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Composing {
    Eat,
    /// Ctrl・Alt・Windows キーとの組み合わせ (Ctrl + S など): その場で確定してアプリに通す
    /// (受け取ってから送り直すと、送り直しが届かないアプリでキーが消える)。確定できなければ受け取り、キーの処理で確定してから送り直す
    CommitAndPass,
}

/// キーを押した時点の、このスレッドのフォーカス
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Focus {
    #[default]
    Window,
    /// タスクバーのメニュー・ボタン (InTaskbar)
    Taskbar,
    /// Win32 のメニューを開いている
    Menu,
}

/// OS から読んだ、キーを押した時点の事実
#[derive(Clone, Copy, Debug, Default)]
pub struct KeyFacts {
    /// 正規化した仮想キー (normalize_shortcut)
    pub vk: u8,
    /// 押している修飾キー。alt は lParam の context code (Alt を押したまま届いた) も含む
    pub modifiers: Modifiers,
    /// そのキーで入力される文字 (Ctrl を除いて ToUnicode)
    pub ch: Option<char>,
    pub scan: ScanCode,
    pub focus: Focus,
}

/// Meltype.exe がこの入力欄を受け持つか
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Server {
    /// まだ応答が無い・つながらない
    Unknown,
    Handles,
    /// 一時停止中・アプリ別設定で OFF など
    Ignores,
}

/// キーが届いた文書
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Document {
    /// 文書が無い (編集できないので、半角/全角 などで開閉だけを切り替える)
    Absent,
    /// IME を使わない文書 (ブラウザーの入力欄でない要素など)
    ImeDisabled,
    Editable,
}

/// タスクバーの XAML メニュー (Win+X など) のアクセスキーと Space による選択を、メニューに渡す (#2000)。
/// Space を入力モードのキーに割り当てていてもメニューを優先するので、ほかの判定より先に調べる
pub fn taskbar_key(key: &KeyFacts) -> bool {
    key.focus == Focus::Taskbar && key.modifiers == Modifiers::NONE && (key.vk == VK_SPACE || key.ch.is_some_and(|c| c.is_ascii_graphic()))
}

pub fn idle(capture: &Capture, server: Server, key: &KeyFacts, document: Document) -> Idle {
    // IME を使わない文書では、受け取るように言われたキーも通す。
    // 受け取っても本体に送らずにアプリへ送り直すだけで、送り直したキーは押したままの扱い (repeat) になり、離したことが二重に届く
    if document == Document::ImeDisabled {
        return Idle::Pass(Pass::Disabled);
    }
    if captures(capture, key.vk, key.modifiers) {
        return Idle::Shortcut;
    }
    if server == Server::Ignores {
        return Idle::Pass(Pass::NotHandled);
    }
    if key.focus == Focus::Menu {
        return Idle::Pass(Pass::Menu);
    }
    if key.modifiers.system() {
        return Idle::Pass(Pass::Shortcut);
    }
    if document == Document::Absent {
        return Idle::Pass(Pass::NoField);
    }
    // テンキーは ImeCapture の契約で受け取らない (受け取ってから入れ直すと、ファイル保存ダイアログのファイル名欄で数字が消える: #2388)
    if (0x60..=0x6F).contains(&key.vk) {
        return Idle::Pass(Pass::Numpad);
    }
    // かなの配列のキーは、出す文字によらず位置で受け取る (JIS 配列の Shift+0 は ASCII の文字を出さない)
    let layout = !key.scan.extended && capture.layout_keys.contains(&key.scan.code);
    let text = capture.printable_ascii && key.ch.is_some_and(|c| c.is_ascii_graphic());
    if layout || text { Idle::Text } else { Idle::Pass(Pass::NotCaptured) }
}

/// held: 実際に押している修飾キー (lParam の context code を含まない)
pub fn composing(capture: &Capture, key: &KeyFacts, held: Modifiers) -> Composing {
    if captures(capture, key.vk, key.modifiers) {
        return Composing::Eat;
    }
    // 変換中に本体が使う Ctrl+Enter・Ctrl+英字 (ctrlKeysWhileComposing) は送る
    let used = held.ctrl && !held.alt && !held.win && capture.ctrl_keys_while_composing.iter().any(|s| s.vk == key.vk);
    if held.system() && !used { Composing::CommitAndPass } else { Composing::Eat }
}

#[cfg(test)]
mod tests {
    use super::*;

    const CTRL: Modifiers = Modifiers { ctrl: true, ..Modifiers::NONE };
    const WIN: Modifiers = Modifiers { win: true, ..Modifiers::NONE };

    fn key(vk: u8, ch: Option<char>) -> KeyFacts {
        KeyFacts { vk, ch, ..KeyFacts::default() }
    }

    fn capture() -> Capture {
        Capture {
            printable_ascii: true,
            layout_keys: vec![0x0B],
            shortcuts: vec![Shortcut { vk: VK_SPACE, modifiers: Modifiers::NONE }, Shortcut { vk: VK_SPACE, modifiers: CTRL }],
            ctrl_keys_while_composing: vec![Shortcut { vk: 0x48, modifiers: CTRL }],
        }
    }

    fn idle_in_field(key: &KeyFacts) -> Idle {
        idle(&capture(), Server::Handles, key, Document::Editable)
    }

    const SCAN_A: ScanCode = ScanCode { code: 0x1E, extended: false };

    #[test]
    fn eisu_presses_without_key_up_are_distinct() {
        let mut down = DownKeys::default();
        assert!(!down.eat(VK_EISU));
        assert!(!down.eat(VK_EISU));
        // 遅れて解放が届いたら、アプリに渡さず受け取る。
        assert!(down.release(VK_EISU, Phase::Handle).eat);
    }

    #[test]
    fn kana_presses_without_key_up_are_distinct() {
        let mut down = DownKeys::default();
        assert!(!down.eat(VK_KANA));
        assert!(!down.eat(VK_KANA));
        // 遅れて解放が届いたら、アプリに渡さず受け取る (#3664)。
        assert!(down.release(VK_KANA, Phase::Handle).eat);
    }

    #[test]
    fn holding_space_is_reported_as_a_repeat() {
        let mut down = DownKeys::default();
        assert!(!down.eat(VK_SPACE));
        assert!(down.eat(VK_SPACE));
    }

    #[test]
    fn eaten_release_is_sent_on_handle_once() {
        let mut down = DownKeys::default();
        down.eat(0x41);
        down.sent(0x41, SCAN_A, false);
        let sent = Some(Sent { scan: SCAN_A, interrupted: false });
        assert_eq!(down.release(0x41, Phase::Test), Release { eat: true, send: None });
        assert_eq!(down.release(0x41, Phase::Handle), Release { eat: true, send: sent });
        assert_eq!(down.release(0x41, Phase::Handle), Release { eat: false, send: None });
    }

    #[test]
    fn reinjected_press_passes_release_and_sends_it_on_test() {
        let mut down = DownKeys::default();
        down.eat(0x41);
        down.sent(0x41, SCAN_A, false);
        down.pass_release(0x41);
        let sent = Some(Sent { scan: SCAN_A, interrupted: false });
        assert_eq!(down.release(0x41, Phase::Test), Release { eat: false, send: sent });
        // OnTestKeyUp で false と答えても OnKeyUp を呼ぶアプリに、二重に送らない
        assert_eq!(down.release(0x41, Phase::Handle), Release { eat: false, send: None });
    }

    #[test]
    fn release_is_interrupted_by_other_keys_held_or_pressed() {
        let mut down = DownKeys::default();
        let interrupted = |down: &mut DownKeys, vk| down.release(vk, Phase::Handle).send.map(|s| s.interrupted);
        down.pressed(0x41);
        down.sent(0x41, SCAN_A, false);
        assert_eq!(interrupted(&mut down, 0x41), Some(false));
        down.pressed(0x41);
        down.sent(0x41, SCAN_A, false);
        down.pressed(0x42);
        down.sent(0x42, ScanCode { code: 0x30, extended: false }, false);
        assert_eq!(interrupted(&mut down, 0x42), Some(true));
        assert_eq!(interrupted(&mut down, 0x41), Some(true));
        down.sent(0x41, SCAN_A, true);
        assert_eq!(interrupted(&mut down, 0x41), Some(true));
    }

    #[test]
    fn captures_printable_text() {
        assert_eq!(idle_in_field(&key(0x41, Some('a'))), Idle::Text);
        assert_eq!(idle_in_field(&key(0x0D, Some('\r'))), Idle::Pass(Pass::NotCaptured));
    }

    #[test]
    fn captures_layout_keys_by_position() {
        // JIS 配列の Shift+0 (かなの配列の を) は ASCII の文字を出さない
        let shift_0 = KeyFacts { modifiers: Modifiers::SHIFT, scan: ScanCode { code: 0x0B, extended: false }, ..key(0x30, None) };
        assert_eq!(idle_in_field(&shift_0), Idle::Text);
        assert_eq!(idle_in_field(&KeyFacts { modifiers: CTRL, ..shift_0 }), Idle::Pass(Pass::Shortcut));
        let extended = KeyFacts { scan: ScanCode { code: 0x0B, extended: true }, ..shift_0 };
        assert_eq!(idle_in_field(&extended), Idle::Pass(Pass::NotCaptured));
    }

    #[test]
    fn passes_numpad_digits() {
        assert_eq!(idle_in_field(&key(0x61, Some('1'))), Idle::Pass(Pass::Numpad));
    }

    #[test]
    fn shortcuts_win_over_not_handled_but_not_over_disabled() {
        let space = key(VK_SPACE, Some(' '));
        assert_eq!(idle(&capture(), Server::Ignores, &space, Document::Editable), Idle::Shortcut);
        assert_eq!(idle(&capture(), Server::Ignores, &key(0x41, Some('a')), Document::Editable), Idle::Pass(Pass::NotHandled));
        assert_eq!(idle(&capture(), Server::Handles, &space, Document::ImeDisabled), Idle::Pass(Pass::Disabled));
    }

    #[test]
    fn passes_ctrl_combinations_unless_listed() {
        let ctrl_s = KeyFacts { modifiers: CTRL, ..key(0x53, Some('s')) };
        assert_eq!(idle_in_field(&ctrl_s), Idle::Pass(Pass::Shortcut));
        let ctrl_space = KeyFacts { modifiers: CTRL, ..key(VK_SPACE, Some(' ')) };
        assert_eq!(idle_in_field(&ctrl_space), Idle::Shortcut);
    }

    #[test]
    fn commits_and_passes_ctrl_keys_while_composing() {
        let ctrl_s = KeyFacts { modifiers: CTRL, ..key(0x53, None) };
        assert_eq!(composing(&capture(), &ctrl_s, CTRL), Composing::CommitAndPass);
        let ctrl_h = KeyFacts { modifiers: CTRL, ..key(0x48, None) };
        assert_eq!(composing(&capture(), &ctrl_h, CTRL), Composing::Eat);
        assert_eq!(composing(&capture(), &key(0x0D, None), Modifiers::NONE), Composing::Eat);
    }

    #[test]
    fn taskbar_menu_gets_unmodified_text_and_space() {
        let a = KeyFacts { focus: Focus::Taskbar, ..key(0x41, Some('a')) };
        assert!(taskbar_key(&a));
        assert!(taskbar_key(&KeyFacts { focus: Focus::Taskbar, ..key(VK_SPACE, Some(' ')) }));
        assert!(!taskbar_key(&KeyFacts { modifiers: Modifiers::SHIFT, ..a }));
    }

    #[test]
    fn hankaku_codes_match_one_shortcut() {
        let hankaku = Shortcut { vk: VK_HANKAKU, modifiers: Modifiers::NONE };
        assert!(hankaku.matches(0xF3, Modifiers::NONE));
        assert!(hankaku.matches(0xF4, Modifiers::NONE));
        let grave_position = ScanCode { code: 0x29, extended: false };
        assert_eq!(normalize_shortcut(VK_HANKAKU, grave_position, Some(VK_GRAVE)), VK_GRAVE);
        assert_eq!(normalize_shortcut(VK_HANKAKU, grave_position, Some(0xF3)), VK_HANKAKU);
    }

    #[test]
    fn reads_modifier_bits() {
        assert_eq!(Modifiers::try_from(0b1010), Ok(Modifiers { ctrl: true, win: true, ..Modifiers::NONE }));
        assert!(Modifiers::try_from(16).is_err());
    }

    #[test]
    fn preserves_modified_shortcuts_with_their_key_ups() {
        let shortcuts = [
            Shortcut { vk: VK_SPACE, modifiers: CTRL },
            Shortcut { vk: VK_SPACE, modifiers: Modifiers::NONE },
            Shortcut { vk: 0x41, modifiers: WIN },
            Shortcut { vk: VK_CAPS_LOCK, modifiers: Modifiers::SHIFT },
        ];
        let keys = preserved_keys(&shortcuts, None);
        assert_eq!(keys, vec![PreservedKey { vk: VK_SPACE, edge: Edge::Down(CTRL) }, PreservedKey { vk: VK_SPACE, edge: Edge::Up }]);
        assert_eq!(keys.iter().map(PreservedKey::tsf_modifiers).collect::<Vec<_>>(), vec![2, 0x0600]);
        let alt_grave = preserved_keys(&[Shortcut { vk: VK_GRAVE, modifiers: Modifiers::ALT }], Some(VK_GRAVE));
        let downs: Vec<u8> = alt_grave.iter().filter(|k| k.edge != Edge::Up).map(|k| k.vk).collect();
        assert_eq!(downs, vec![VK_GRAVE, VK_HANKAKU, 0xF3, 0xF4]);
    }
}
