// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

//! 応答を入力欄に反映する。

use super::*;

/// 確定した文字を書けた
pub(super) struct Written {
    /// 確定した文字の内側に置いたキャレット (caret_back)。1 つの応答の続きの確定は、ここから入れる
    pub(super) caret: Option<ITfRange>,
}

impl Ime {
    /// 応答を入力欄に反映する (編集セッションの中で)。使ったキーなら true。
    /// 入力欄への書き込み (StartComposition・SetText など) に失敗したときは、Core の未確定入力を閉じて false を返し、キーをアプリへ送り直す (#2990)。
    /// trigger: 確定するきっかけ (キャレットを確定した文字の後ろに置くか)
    pub(super) fn apply_output(&self, cookie: u32, context: &ITfContext, output: &Output, field: Option<&Field>, trigger: Trigger) -> bool {
        self.apply_state(&output.state, field);
        let applied = self.apply(cookie, context, &output.result, trigger);
        if !applied {
            if output.result.view.as_ref().is_some_and(|v| !v.text.is_empty()) {
                self.committed_outside(field);
            }
            return false;
        }
        output.result.consumed
    }

    /// アプリ (や、確定できない前の入力欄) が変換中の文字を表示のまま確定した: Meltype.exe も確定したことにする
    pub(super) fn committed_outside(&self, field: Option<&Field>) {
        if self.secure {
            return;
        }
        if let Some(output) = self.send(EventKind::CommittedByApp { caret: Caret::moved() }, field, KEY, None) {
            self.apply_state(&output.state, field);
        }
    }

    pub(super) fn apply(&self, cookie: u32, context: &ITfContext, result: &Outcome, trigger: Trigger) -> bool {
        // 1 つの応答の中の確定は、前の確定の後ろに続けて入れる (クリックで確定したときは、キャレットがもうクリックした所にあるので、
        // キャレットの位置に入れると、クリックした所に入ったり、選んでいた文字を上書きしたりする)
        let mut next: Option<ITfRange> = None;
        let continues_after = result.view.as_ref().is_some_and(|v| !v.text.is_empty());
        let mut any_commit_written = false;
        for (i, commit) in result.commits.iter().enumerate() {
            // (同じ編集セッションでキャレットを戻す数, 確定の後でアプリに送る左キーの数)
            let (caret_back, left_keys) = if commit.move_caret_back > 0 && tsf::transitory(context) {
                // Chromium は次の変換の開始位置を確定範囲の境界に使う。続きがあるときは閉じ括弧の後ろから入力する。
                // 一時的なコンテキストでは選択位置を移せないので、入力を消費して括弧だけを確定したときは、確定の後でアプリに左キーを送る
                let continues = i + 1 != result.commits.len() || continues_after;
                let last_bracket = !continues && !trigger.keeps_caret() && result.consumed;
                (0, last_bracket.then_some(commit.move_caret_back))
            } else {
                (commit.move_caret_back, None)
            };
            let range = match (self.composing(), &next) {
                (Some(c), _) => unsafe { c.composition.GetRange() }.ok(),
                (None, Some(next)) => tsf::clone(next),
                (None, None) => tsf::selection(cookie, context).map(|s| s.range),
            };
            let Some(range) = range else { continue };
            let Some(written) = self.write_commit(cookie, context, &range, commit.text.as_slice(), caret_back, trigger) else { continue };
            any_commit_written = true;
            if let Some(count) = left_keys {
                self.move_caret_after_commit(cookie, context, &range, &commit.text, count);
            }
            next = written.caret.or_else(|| tsf::collapsed(cookie, &range, true));
        }
        let mut applied = result.commits.is_empty() || any_commit_written;
        match &result.view {
            Some(view) if !view.text.is_empty() => {
                if self.apply_composition(cookie, context, view) {
                    self.show_candidates(cookie, context, view);
                } else {
                    self.end_composition(cookie);
                    self.candidates.hide();
                    applied = false;
                }
            }
            _ => {
                // 変換中の文字を消した (BackSpace で全部消した・Esc で取り消した)。
                // Meltype.exe がこの入力を受け持っていない (一時停止した・つなぎ直して入力の続きが無い) ときは、消さずにそのまま確定する
                if let Some(c) = self.composing() {
                    if self.active()
                        && let Ok(range) = unsafe { c.composition.GetRange() }
                    {
                        tsf::set_text(cookie, &range, &[]);
                    }
                    self.end_composition(cookie);
                }
                self.candidates.hide();
            }
        }
        self.start_conversion_wait();
        applied
    }

    /// 一時的なコンテキストで括弧だけを確定したとき、確定の後にアプリへ左キーを送って括弧の中にキャレットを入れる。
    /// 修飾キー・マウスのボタンを押していたら、左キーによる選択範囲の変更やショートカットの実行を避けるため送らない
    fn move_caret_after_commit(&self, cookie: u32, context: &ITfContext, range: &ITfRange, text: &Wide, count: usize) {
        let window = unsafe { GetFocus() };
        let Some(committed) = tsf::clone(range) else { return };
        if window.is_invalid() || count > text.len() || unsafe { committed.SetGravity(cookie, TF_GRAVITY_BACKWARD, TF_GRAVITY_BACKWARD) }.is_err() {
            return;
        }
        let me = self.me.clone();
        let target = context.clone();
        let text = text.clone();
        session::later(context, self.client, Access::Read, When::Async, move |cookie| {
            let Some(ime) = me.upgrade() else { return };
            // 動くまでに次の入力を始めた・ほかの入力欄に移った・キャレットが動いた・アプリが文字を書き換えたら送らない
            if ime.composing().is_some() || !tsf::focused(&ime.thread).is_some_and(|f| tsf::same(&f, &target)) {
                return;
            }
            let Some(selection) = tsf::selection(cookie, &target) else { return };
            if !tsf::caret_at_end(cookie, &selection.range, &committed) || !tsf::text_is(cookie, &committed, &text) {
                return;
            }
            let mut foreground = GUITHREADINFO { cbSize: size_of::<GUITHREADINFO>() as u32, ..Default::default() };
            let pressed = [VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN, VK_LBUTTON, VK_RBUTTON]
                .iter()
                .any(|k| unsafe { GetAsyncKeyState(i32::from(k.0)) } as u16 & 0x8000 != 0);
            if unsafe { GetGUIThreadInfo(0, &mut foreground) }.is_err() || foreground.hwndFocus != window || pressed {
                return;
            }
            for _ in 0..count {
                if !ime.reinject(VK_LEFT.0 as u8) {
                    return;
                }
            }
        });
    }

    /// 確定する。書けなければ None。
    /// caret_back: 確定した文字の末尾から、キャレットを左へ戻す数。キャレットを動かさないきっかけなら、選択位置を設定しない (アプリが動かした所のまま)
    pub(super) fn write_commit(
        &self,
        cookie: u32,
        context: &ITfContext,
        range: &ITfRange,
        text: &[u16],
        caret_back: usize,
        trigger: Trigger,
    ) -> Option<Written> {
        // Tk には、変換中の文字を消して変換を終えてから、文字を送る (keyboard::is_tk のワークアラウンド)
        if let Some(window) = tsf::window_of(context).filter(|w| keyboard::is_tk(*w)) {
            if let Some(c) = self.composing()
                && let Ok(composing) = unsafe { c.composition.GetRange() }
            {
                tsf::set_text(cookie, &composing, &[]);
            }
            self.end_composition(cookie);
            keyboard::send_text_to_tk(window, text);
            return Some(Written { caret: None });
        }
        if self.composing().is_none() {
            self.start_composition(cookie, context, range, Wide::default());
        }
        tsf::clear_attribute(cookie, context, range);
        let written = tsf::set_text(cookie, range, text);
        let moves_caret = written && !trigger.keeps_caret();
        if moves_caret && let Some(caret) = tsf::collapsed(cookie, range, true) {
            tsf::select_caret(cookie, context, &caret);
        }
        self.end_composition(cookie);
        // 内側へは変換を終えてから移す。Firefox は、変換中に設定した選択位置を変換の終わりに捨て、キャレットを確定した文字の後ろに置く。
        // 続きの入力も内側に入れるため、同じ編集セッションで移す。移せなければ、キャレットは確定した文字の後ろのまま
        let caret_inside = (moves_caret && caret_back > 0 && caret_back <= text.len())
            .then(|| {
                let offset = text.len() - caret_back;
                let target = tsf::collapsed(cookie, range, false)?;
                let mut shifted = 0;
                unsafe { target.ShiftEnd(cookie, offset as i32, &mut shifted, std::ptr::null()) }.ok()?;
                (shifted as usize == offset).then_some(())?;
                unsafe { target.Collapse(cookie, TF_ANCHOR_END) }.ok()?;
                tsf::select(cookie, context, &target, TF_AE_END).then_some(target)
            })
            .flatten();
        written.then_some(Written { caret: caret_inside })
    }

    pub(super) fn start_composition(&self, cookie: u32, context: &ITfContext, range: &ITfRange, shown: Wide) -> bool {
        let Ok(contexts) = context.cast::<ITfContextComposition>() else { return false };
        match unsafe { contexts.StartComposition(cookie, range, &self.sinks.composition) } {
            Ok(composition) => {
                self.input.replace(Input::Composing(Composition { composition, context: context.clone(), shown, converting: false }));
                true
            }
            Err(_) => false,
        }
    }

    fn apply_composition(&self, cookie: u32, context: &ITfContext, view: &View) -> bool {
        if self.composing().is_none() {
            let started = tsf::selection(cookie, context).is_some_and(|s| self.start_composition(cookie, context, &s.range, Wide::default()));
            if !started {
                log!("変換中の文字を置けません");
                return false;
            }
        }
        let Some(c) = self.composing() else { return false };
        let Ok(range) = (unsafe { c.composition.GetRange() }) else { return false };
        let written = tsf::set_text(cookie, &range, view.text.as_slice());
        if !written {
            log!("変換中の文字を書き込めません");
            return false;
        }
        if let Input::Composing(c) = &mut *self.input.borrow_mut() {
            c.shown = view.text.clone();
            c.converting = view.converting;
        }
        // 下線: 変換中は文節ごと (選んでいる文節は太線)、打っている途中は点線
        if view.converting && !view.clauses.is_empty() {
            let mut offset = 0;
            for (i, clause) in view.clauses.iter().enumerate() {
                if let Some(part) = tsf::sub_range(cookie, &range, offset, clause.len()) {
                    let attribute = if view.selected_clause == Some(i) { Attribute::Target } else { Attribute::Converted };
                    tsf::set_attribute(cookie, context, &part, self.atoms.get(attribute));
                }
                offset += clause.len();
            }
        } else {
            tsf::set_attribute(cookie, context, &range, self.atoms.get(Attribute::Input));
        }
        // キャレットは変換中の文字の後ろ。読みの途中を直している間は、末尾から caretBack 文字 (UTF-16) 前
        if let Some(caret) = tsf::collapsed(cookie, &range, true) {
            if view.caret_back > 0 {
                tsf::extend_back(cookie, &caret, view.caret_back);
                let _ = unsafe { caret.Collapse(cookie, windows::Win32::UI::TextServices::TF_ANCHOR_START) };
            }
            tsf::select_caret(cookie, context, &caret);
        }
        true
    }

    pub(super) fn end_composition(&self, cookie: u32) {
        let Some(c) = self.composing() else { return };
        self.input.replace(Input::Idle);
        if let Ok(range) = unsafe { c.composition.GetRange() } {
            tsf::clear_attribute(cookie, &c.context, &range);
        }
        let _ = unsafe { c.composition.EndComposition(cookie) };
    }
}
