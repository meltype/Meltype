// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

//! 窓に出す・隠す・意味の窓・UI Element の表示の切り替え。

use super::*;

impl Shared {
    pub(super) fn set_view(&self, view: CandidateView, place: Place) {
        let mut state = self.state.borrow_mut();
        match &mut state.layout {
            Some(layout) => {
                layout.view = view;
                layout.place = place;
            }
            None => {
                state.layout = Some(Layout { view, place, visible_rows: PAGE, hover: None, scale: 1.0, width: MIN_WIDTH });
            }
        }
    }

    pub(super) fn hide_windows(&self) {
        let (list, meaning) = {
            let mut state = self.state.borrow_mut();
            if let Some(layout) = &mut state.layout {
                layout.hover = None;
            }
            (state.list.as_ref().map(|w| w.hwnd), state.meaning.as_ref().map(|w| w.hwnd))
        };
        unsafe {
            if let Some(list) = list {
                let _ = ShowWindow(list, SW_HIDE);
            }
            if let Some(meaning) = meaning {
                let _ = ShowWindow(meaning, SW_HIDE);
            }
        }
    }

    /// owner が所有する窓。所有者は後から安全に変えられないので、別の入力欄に移ったら作り直す。
    /// 所有者が破棄されると Windows がこの窓も破棄するので、そのときも作り直す
    fn window(self: &Rc<Self>, pane: Pane, owner: Option<HWND>) -> Option<HWND> {
        let existing = self.state.borrow_mut().pane(pane).take();
        let window = match existing {
            Some(window) if window.owner == owner && unsafe { IsWindow(Some(window.hwnd)) }.as_bool() => window,
            stale => {
                if let Some(stale) = stale {
                    if matches!(pane, Pane::List) {
                        // 意味の窓も前の入力欄が所有しているので隠し、今の入力欄で出し直す
                        self.hide_windows();
                    }
                    let _ = unsafe { DestroyWindow(stale.hwnd) };
                }
                let class = match pane {
                    Pane::List => CLASS,
                    Pane::Meaning => MEANING_CLASS,
                };
                Window { hwnd: self.create_window(class, owner)?, owner, target: None }
            }
        };
        let hwnd = window.hwnd;
        *self.state.borrow_mut().pane(pane) = Some(window);
        Some(hwnd)
    }

    fn create_window(self: &Rc<Self>, class: PCWSTR, owner_window: Option<HWND>) -> Option<HWND> {
        if factories().is_none() || !register_classes() {
            return None;
        }
        let owner = Box::into_raw(Box::new(Rc::downgrade(self)));
        let hwnd = unsafe {
            CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                class,
                w!(""),
                WS_POPUP,
                0,
                0,
                1,
                1,
                owner_window,
                None,
                Some(instance()),
                Some(owner.cast()),
            )
        };
        match hwnd {
            Ok(hwnd) => Some(hwnd),
            Err(error) => {
                log!("候補の窓を作れません (所有者 {owner_window:?}): {error}");
                // WM_NCCREATE が来なかった・失敗した: 渡したものはウィンドウに渡っていない
                drop(unsafe { Box::from_raw(owner) });
                None
            }
        }
    }

    /// 窓に出す (大きさと位置を決め直す)
    pub(super) fn render(self: &Rc<Self>, view: CandidateView, place: Place) {
        let Some(hwnd) = self.window(Pane::List, place.window) else { return };
        let anchor = place.anchor;
        let scale = match unsafe { GetDpiForWindow(hwnd) } {
            0 => 1.0,
            dpi => dpi as f32 / 96.0,
        };
        let visible = unsafe { IsWindowVisible(hwnd) }.as_bool();
        let same_place = {
            let state = self.state.borrow();
            state.layout.as_ref().is_some_and(|l| {
                // DPI が変わったときも、描画 (render target) と当たり判定の scale がずれないように置き直す
                visible
                    && l.place == place
                    && l.scale == scale
                    && l.view.candidates == view.candidates
                    && l.view.suggestion == view.suggestion
                    && l.view.numbered == view.numbered
                    && l.view.typed == view.typed
                    && l.view.hint == view.hint
                    && l.view.font_scale == view.font_scale
                    && l.view.font_family == view.font_family
                    && l.view.preset == view.preset
            })
        };
        let preset = view.preset;
        let empty_list = view.candidates.is_empty();
        self.set_view(view, place);
        if !same_place {
            prepare_window(hwnd, Palette::of(preset).border);
            {
                let mut state = self.state.borrow_mut();
                if let Some(list) = &mut state.list {
                    list.target = None;
                }
                if let Some(layout) = &mut state.layout {
                    layout.scale = scale;
                }
            }
            // DPI の違うモニターへ移すと、ウィンドウの DPI も変わる。変わったら、その DPI で大きさを決め直す
            for _ in 0..2 {
                let placement = {
                    let mut state = self.state.borrow_mut();
                    let Some(layout) = &mut state.layout else { return };
                    layout.width = layout.measure_width();
                    layout.visible_rows = layout.measure_rows();
                    let width = (layout.width * layout.scale + 0.5) as i32;
                    let height = (layout.height() * layout.scale + 0.5) as i32;
                    // 候補の文字の左端を、選んでいる文節の左端にそろえる。「もしかして」・打ったキーだけのときは、その文字の左端をそろえる
                    let inset = if empty_list { PADDING + 12.0 } else { PADDING + TEXT_INSET + NUMBER_WIDTH };
                    let mut x = anchor.left.saturating_sub((inset * layout.scale) as i32);
                    let mut y = anchor.bottom.saturating_add((4.0 * layout.scale) as i32);
                    // 画面からはみ出さない位置にする。下に入らなければ上
                    let area = work_area(&win_rect(anchor));
                    if y.saturating_add(height) > area.bottom {
                        y = anchor.top.saturating_sub(height).saturating_sub(4);
                    }
                    y = y.max(area.top);
                    if x.saturating_add(width) > area.right {
                        x = area.right - width;
                    }
                    x = x.max(area.left);
                    (x, y, width, height, layout.scale, area)
                };
                let (x, y, width, height, current, area) = placement;
                log!("候補の窓: ({x},{y}) {width}x{height}、画面の作業領域 ({},{},{},{})", area.left, area.top, area.right, area.bottom);
                let _ = unsafe { SetWindowPos(hwnd, Some(HWND_TOPMOST), x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW) };
                let moved = unsafe { GetDpiForWindow(hwnd) } as f32 / 96.0;
                if moved <= 0.0 || moved == current {
                    break;
                }
                if let Some(layout) = &mut self.state.borrow_mut().layout {
                    layout.scale = moved;
                }
            }
        }
        let _ = unsafe { InvalidateRect(Some(hwnd), None, false) };
        self.show_meaning();
    }

    /// 選んでいる候補に意味があれば、その行の右に出す。無ければ消す
    fn show_meaning(self: &Rc<Self>) {
        let (list, place, existing) = {
            let state = self.state.borrow();
            let place = state.layout.as_ref().filter(|l| l.view.selected.is_some() && !l.view.meaning.is_empty()).map(|l| (l.place, l.view.preset));
            (state.list.as_ref().map(|w| w.hwnd), place, state.meaning.as_ref().map(|w| w.hwnd))
        };
        let Some(list) = list else { return };
        let Some((place, preset)) = place.filter(|_| unsafe { IsWindowVisible(list) }.as_bool()) else {
            if let Some(meaning) = existing {
                let _ = unsafe { ShowWindow(meaning, SW_HIDE) };
            }
            return;
        };
        let Some(meaning) = self.window(Pane::Meaning, place.window) else { return };
        prepare_window(meaning, Palette::of(preset).border);
        self.place_meaning();
        unsafe {
            let _ = ShowWindow(meaning, SW_SHOWNOACTIVATE);
            let _ = InvalidateRect(Some(meaning), None, false);
        }
    }

    /// 意味の窓を、選んでいる候補の行の右に置く (画面に入らなければ左)
    fn place_meaning(&self) {
        let placement = {
            let mut state = self.state.borrow_mut();
            let (Some(list), Some(layout)) = (state.list.as_ref().map(|w| w.hwnd), state.layout.as_ref()) else { return };
            let (w, h) = layout.meaning_size();
            // 切り捨てると幅が足りずに折り返し、最後の行が切れるので切り上げる
            let (pw, ph) = (((w + 2.0) * layout.scale).ceil() as i32, ((h + 2.0) * layout.scale).ceil() as i32);
            let mut own = RECT::default();
            let _ = unsafe { GetWindowRect(list, &mut own) };
            let row = layout.view.selected.unwrap_or(0).saturating_sub(layout.first());
            let mut x = own.right + (4.0 * layout.scale) as i32;
            let y = own.top + ((PADDING + layout.header_height() + row as f32 * layout.row_height()) * layout.scale) as i32;
            let area = work_area(&own);
            if x + pw > area.right {
                x = own.left - pw - (4.0 * layout.scale) as i32;
            }
            let y = y.clamp(area.top, area.top.max(area.bottom - ph));
            let Some(meaning) = &mut state.meaning else { return };
            meaning.target = None;
            (meaning.hwnd, x, y, pw, ph)
        };
        let (hwnd, x, y, w, h) = placement;
        let _ = unsafe { SetWindowPos(hwnd, Some(HWND_TOPMOST), x, y, w, h, SWP_NOACTIVATE) };
    }

    /// アプリが UI Element の表示を切り替えた (ITfUIElement::Show)
    pub(super) fn set_drawer(self: &Rc<Self>, drawer: Drawer) {
        self.state.borrow_mut().drawer = drawer;
        if drawer == Drawer::App {
            self.hide_windows();
            return;
        }
        let current = {
            let state = self.state.borrow();
            state.element_id.and(state.layout.as_ref().map(|l| (l.view.clone(), l.place)))
        };
        if let Some((view, place)) = current {
            self.render(view, place);
        }
    }

    pub(super) fn paint(&self, hwnd: HWND, dc: HDC, pane: Pane) {
        let mut state = self.state.borrow_mut();
        let State { list, meaning: meaning_window, layout, .. } = &mut *state;
        let (Some(layout), Some(window)) = (
            layout.as_ref(),
            match pane {
                Pane::List => list.as_mut(),
                Pane::Meaning => meaning_window.as_mut(),
            },
        ) else {
            return;
        };
        if window.hwnd != hwnd {
            return;
        }
        let mut client = RECT::default();
        let _ = unsafe { GetClientRect(hwnd, &mut client) };
        if window.target.is_none() {
            // ワークアラウンド: 窓に直接描く ID2D1HwndRenderTarget は、Windows の検索のプロセスで作れず、枠だけの窓になる (#3240)
            let properties = D2D1_RENDER_TARGET_PROPERTIES {
                pixelFormat: D2D1_PIXEL_FORMAT { format: DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode: D2D1_ALPHA_MODE_IGNORE },
                dpiX: 96.0 * layout.scale,
                dpiY: 96.0 * layout.scale,
                ..Default::default()
            };
            let Some(factories) = factories() else { return };
            let target = match unsafe { factories.d2d.CreateDCRenderTarget(&properties) } {
                Ok(target) => target,
                Err(error) => {
                    log!("候補の窓の描画先を作れません: {error}");
                    return;
                }
            };
            unsafe { target.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE) };
            window.target = Some(target);
        }
        let Some(target) = &window.target else { return };
        if let Err(error) = unsafe { target.BindDC(dc, &client) } {
            log!("候補の窓の描画先を DC につなげません: {error}");
            window.target = None;
            return;
        }
        let Ok(render) = target.cast::<ID2D1RenderTarget>() else { return };
        unsafe { render.BeginDraw() };
        match pane {
            Pane::List => layout.paint(&render),
            Pane::Meaning => {
                let p = Palette::of(layout.view.preset);
                unsafe { render.Clear(Some(&p.background)) };
                let format = layout.meaning_format();
                let area = rect_f(12.0, 10.0, client.right as f32 / layout.scale - 12.0, client.bottom as f32 / layout.scale - 10.0);
                draw_text(&render, format.as_ref(), layout.view.meaning.as_slice(), area, p.text, true);
            }
        }
        // D2DERR_RECREATE_TARGET (表示のデバイスが変わった): 次に描くときに作り直す
        if let Err(error) = unsafe { render.EndDraw(None, None) } {
            log!("候補の窓を描けません: {error}");
            window.target = None;
        }
    }

    pub(super) fn hover(&self, hwnd: HWND, y: f32) {
        let changed = {
            let mut state = self.state.borrow_mut();
            let Some(layout) = &mut state.layout else { return };
            let hit = layout.hit(y / layout.scale);
            let changed = hit != layout.hover;
            layout.hover = hit;
            changed
        };
        if changed {
            let _ = unsafe { InvalidateRect(Some(hwnd), None, false) };
            let mut track = TRACKMOUSEEVENT { cbSize: size_of::<TRACKMOUSEEVENT>() as u32, dwFlags: TME_LEAVE, hwndTrack: hwnd, dwHoverTime: 0 };
            let _ = unsafe { TrackMouseEvent(&mut track) };
        }
    }

    pub(super) fn hit(&self, y: f32) -> Option<usize> {
        let state = self.state.borrow();
        let layout = state.layout.as_ref()?;
        layout.hit(y / layout.scale)
    }
}
