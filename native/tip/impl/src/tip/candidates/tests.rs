// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

use std::cell::Cell;

use windows::Win32::Foundation::POINT;
use windows::Win32::Graphics::Gdi::{
    CreateCompatibleBitmap, CreateCompatibleDC, DeleteDC, DeleteObject, GetDC, GetPixel, MONITOR_DEFAULTTOPRIMARY, MonitorFromPoint, ReleaseDC,
    SelectObject,
};
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx};
use windows::Win32::UI::TextServices::CLSID_TF_ThreadMgr;
use windows::Win32::UI::WindowsAndMessaging::{GW_OWNER, GetWindow, SendMessageW};

use super::*;

struct Fixture {
    list: CandidateWindow,
    clicked: Rc<Cell<Option<usize>>>,
    area: RECT,
}

fn fixture() -> Fixture {
    unsafe { CoInitializeEx(None, COINIT_APARTMENTTHREADED) }.ok().unwrap();
    let thread: ITfThreadMgr = unsafe { CoCreateInstance(&CLSID_TF_ThreadMgr, None, CLSCTX_INPROC_SERVER) }.unwrap();
    unsafe { thread.Activate() }.unwrap();
    let clicked = Rc::new(Cell::new(None));
    let record = clicked.clone();
    let list = CandidateWindow::new(thread, Box::new(move |index| record.set(Some(index))));
    let mut info = MONITORINFO { cbSize: size_of::<MONITORINFO>() as u32, ..Default::default() };
    let _ = unsafe { GetMonitorInfoW(MonitorFromPoint(POINT::default(), MONITOR_DEFAULTTOPRIMARY), &mut info) };
    let area = info.rcWork;
    Fixture { list, clicked, area }
}

impl Fixture {
    /// 作業領域の右下の角に出す (下にも右にも入らない)
    fn place(&self, window: Option<HWND>) -> Place {
        let anchor = Rect { left: self.area.right - 20, top: self.area.bottom - 40, right: self.area.right - 10, bottom: self.area.bottom - 20 };
        Place { anchor, window }
    }

    /// 一覧の窓 (テストは並べて流れ、ほかのテストのスレッドも同じクラスの窓を作っては消すので、クラスでは探さない)
    fn window(&self) -> HWND {
        self.list.0.state.borrow().list.as_ref().map(|w| w.hwnd).expect("一覧の窓がありません")
    }

    fn meaning_window(&self) -> HWND {
        self.list.0.state.borrow().meaning.as_ref().map(|w| w.hwnd).expect("意味の窓がありません")
    }

    fn click(&self, y: i32) -> Option<usize> {
        self.clicked.set(None);
        unsafe { SendMessageW(self.window(), WM_LBUTTONUP, None, Some(LPARAM(((y as isize) << 16) | 60))) };
        self.clicked.get()
    }

    /// 一覧の上から下までクリックして、押せた候補
    fn clickable(&self) -> Vec<usize> {
        let mut rect = RECT::default();
        let _ = unsafe { GetWindowRect(self.window(), &mut rect) };
        (0..rect.bottom - rect.top).step_by(8).filter_map(|y| self.click(y)).collect()
    }
}

fn view(selected: usize) -> CandidateView {
    CandidateView {
        candidates: vec![Wide::from("候補"); 11],
        notes: Vec::new(),
        colors: Vec::new(),
        selected: Some(selected),
        suggestion: Wide::default(),
        meaning: Wide::default(),
        // 9 行が画面に収まらない大きさの文字
        font_scale: 8.0,
        font_family: None,
        preset: None,
        numbered: false,
        typed: Wide::default(),
        hint: Wide::default(),
    }
}

/// 9 行が画面に収まらない大きさの文字でも、一覧は画面に収まり、選んでいる候補が見えて押せる (#2151)
#[test]
fn huge_text_stays_inside_the_work_area() {
    let f = fixture();
    for selected in 0..11 {
        f.list.show(view(selected), f.place(None));
        let mut rect = RECT::default();
        let _ = unsafe { GetWindowRect(f.window(), &mut rect) };
        assert!(
            rect.top >= f.area.top && rect.bottom <= f.area.bottom && rect.right <= f.area.right,
            "{selected} 番目を選んだ一覧が画面からはみ出す"
        );
        assert!(f.clickable().contains(&selected), "{selected} 番目を選んだ一覧で、選んでいる候補を押せない");
    }
}

/// 入力欄の代わりの窓
fn input_window() -> HWND {
    unsafe { CreateWindowExW(WS_EX_NOACTIVATE, w!("STATIC"), w!(""), WS_POPUP, 0, 0, 1, 1, None, None, None, None) }.unwrap()
}

fn owner_of(window: HWND) -> HWND {
    unsafe { GetWindow(window, GW_OWNER) }.expect("所有者がありません")
}

/// 一覧と意味は、入力欄の窓が所有する。別の入力欄に移っても、前の入力欄の窓が破棄されても、今の入力欄に出る (#3240)
#[test]
fn windows_are_owned_by_the_current_input_window() {
    let f = fixture();
    let view = CandidateView { meaning: Wide::from("意味"), ..view(0) };
    let show = |input: HWND| {
        f.list.show(view.clone(), f.place(Some(input)));
        for window in [f.window(), f.meaning_window()] {
            assert_eq!(owner_of(window), input);
            assert!(unsafe { IsWindowVisible(window) }.as_bool());
        }
    };
    let (first, second, third) = (input_window(), input_window(), input_window());
    show(first);
    show(second);
    unsafe { DestroyWindow(second) }.unwrap();
    show(third);
    f.list.hide();
    show(third);
}

/// 一覧と意味の中身を、渡された DC に描く。Windows の検索のプロセスでは、窓に直接描けない (#3240)
#[test]
fn draws_into_the_given_dc() {
    // 同じ一覧を出したまま設定を変えても、次に出すときに色が変わる
    let f = fixture();
    let sakura = Preset { background: [0xFF, 0xEF, 0xF5], text: [0x3A, 0x33, 0x48], secondary: [0x5F, 0x55, 0x70], accent: [0x98, 0x22, 0x52] };
    for preset in [None, Some(sakura), None] {
        draws_with(&f, preset);
    }
}

fn draws_with(f: &Fixture, preset: Option<Preset>) {
    f.list.show(CandidateView { meaning: Wide::from("意味"), font_scale: 1.0, preset, ..view(0) }, f.place(None));
    let meaning = f.meaning_window();
    let D2D1_COLOR_F { r, g, b, .. } = Palette::of(preset).background;
    let byte = |v: f32| (v * 255.0).round() as u32;
    let background = COLORREF(byte(r) | byte(g) << 8 | byte(b) << 16);
    for (window, pane) in [(f.window(), Pane::List), (meaning, Pane::Meaning)] {
        let mut client = RECT::default();
        unsafe { GetClientRect(window, &mut client) }.unwrap();
        unsafe {
            let screen = GetDC(None);
            let dc = CreateCompatibleDC(Some(screen));
            let bitmap = CreateCompatibleBitmap(screen, client.right, client.bottom);
            let previous = SelectObject(dc, bitmap.into());
            f.list.0.paint(window, dc, pane);
            let pixels: Vec<COLORREF> = (0..client.bottom).flat_map(|y| (0..client.right).map(move |x| GetPixel(dc, x, y))).collect();
            SelectObject(dc, previous);
            let _ = DeleteObject(bitmap.into());
            let _ = DeleteDC(dc);
            ReleaseDC(None, screen);
            assert_eq!(pixels[0], background, "背景が描かれていない");
            assert!(pixels.iter().any(|p| *p != background), "文字が描かれていない");
        }
    }
}
