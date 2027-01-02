// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Diagnostics;
using Meltype.Composition;

namespace Meltype.DevTools;

/// <summary>
/// 調査用: クリックの直後に打ち始めたときのフォーカスの判定を、実際のウィンドウで確かめる。
///   Meltype.Windows.DevTools --focus-e2e
///   Meltype.Windows.DevTools --focus-e2e --pending-only (未確認のフォーカスだけを確かめる)
/// マウスを SendInput で動かしてクリックするので、数秒間このウィンドウが前面に出る (キーは送らない)。
/// フォーカスの確認とクリック直後の再確認を直接呼び、入力欄と判定するかと待ち時間を測る。
/// </summary>
internal static class FocusEndToEnd
{
    private sealed record Result(bool Captured, bool Rechecked, long HookMs, long TotalMs, int DelayMs = 0, string Focus = "");

    public static int Run(bool pendingOnly)
    {
        Application.EnableVisualStyles();
        using var form = new Form { Text = "Meltype focus test", Width = 520, Height = 320, StartPosition = FormStartPosition.Manual, Location = new Point(200, 200), TopMost = true };
        var input = new TextBox { Left = 20, Top = 20, Width = 220 };
        var button = new Button { Left = 260, Top = 18, Width = 120, Text = "送信" };
        var password = new TextBox { Left = 20, Top = 70, Width = 220, UseSystemPasswordChar = true };
        // 調べるのが遅いアプリの代わり: フォーカスが来ると UI スレッドが 300ms 止まる (その間 UI Automation の問い合わせも返らない)
        var slow = new TextBox { Left = 20, Top = 120, Width = 220 };
        slow.Enter += (_, _) => Thread.Sleep(300);
        var slowPassword = new TextBox { Left = 260, Top = 120, Width = 220, UseSystemPasswordChar = true };
        form.Controls.AddRange([input, button, password, slow, slowPassword]);
        // 入力欄の無いウィンドウ (ゲームの代わり)
        using var game = new Form { Text = "Meltype focus test (no input)", Width = 300, Height = 200, StartPosition = FormStartPosition.Manual, Location = new Point(760, 200), TopMost = true };
        var gameButton = new Button { Left = 20, Top = 20, Width = 200, Height = 100, Text = "操作" };
        game.Controls.Add(gameButton);

        // 実行中にウィンドウが閉じ、シナリオが終わらなければ成功にしない。
        var failures = 1;
        form.Shown += (_, _) =>
        {
            if (!pendingOnly)
            {
                game.Show();
                Input.ForegroundTracker.TypingAllowedWindows[game.Handle] = true;
            }
            form.Activate();
            Input.ForegroundTracker.TypingAllowedWindows[form.Handle] = true;
            Task.Run(() =>
            {
                using var focus = new FocusInspector();
                try
                {
                    failures = pendingOnly ? PendingFocus(focus, input, slowPassword)
                        : Scenarios(focus, input, button, password, slow, gameButton) + PendingFocus(focus, input, slowPassword);
                }
                catch (Exception ex) { Console.WriteLine($"例外: {ex}"); failures++; }
                if (form.IsHandleCreated) form.BeginInvoke(() => { game.Close(); form.Close(); });
            });
        };
        Application.Run(form);
        Console.WriteLine(failures == 0 ? "すべて期待どおり" : $"期待と違った: {failures} 件");
        return failures == 0 ? 0 : 1;
    }

    private static int Scenarios(FocusInspector focus, TextBox input, Button button, TextBox password, TextBox slow, Button gameButton)
    {
        var failures = 0;
        void Expect(bool ok, string what)
        {
            Console.WriteLine($"  {(ok ? "OK " : "NG ")} {what}");
            if (!ok) failures++;
        }

        // 最初に入力欄を一度選んでおく (ふだん使っているウィンドウ = 入力欄を見たことのあるウィンドウ)
        Settle(focus, input);

        Console.WriteLine("1. ボタンから入力欄をクリックして、すぐ打つ (0・10・30 ms 後、各 10 回)");
        var results = new List<Result>();
        void ExpectHookFree() => Expect(results.All(r => r.HookMs <= 5), $"フックで止まった時間は最大 {results.Max(r => r.HookMs)} ms (5 ms 以下)");
        foreach (var delay in new[] { 0, 10, 30 })
        {
            for (var i = 0; i < 10; i++)
            {
                Settle(focus, button);
                results.Add(KeyAfterClick(focus, input, delay));
            }
        }
        Report(results);
        Expect(results.Count(r => r.Captured) >= 27, "30 回中 27 回以上、変換ボックスに入る");
        ExpectHookFree();

        Console.WriteLine("2. 続けて押した 2 打目は、調べ直さない");
        Settle(focus, button);
        KeyAfterClick(focus, input, 0);
        Expect(!focus.BeginRecheck(missesNotifications: false), "2 打目は調べ直さない");

        Console.WriteLine("3. 入力欄からボタンをクリックして、すぐ打つ (各 10 回)");
        results.Clear();
        foreach (var delay in new[] { 0, 10, 30 })
        {
            for (var i = 0; i < 10; i++)
            {
                Settle(focus, input);
                results.Add(KeyAfterClick(focus, button, delay));
            }
        }
        Report(results);
        Expect(results.All(r => !r.Captured || r.DelayMs == 0), "10 ms 以上後に打って、ボタンを入力欄にしたことは無い");
        Expect(Settled(focus, button) == false, "落ち着いた後、ボタンは入力欄ではない");

        Console.WriteLine("4. 入力欄からパスワード欄をクリックして、すぐ打つ (各 10 回)");
        results.Clear();
        foreach (var delay in new[] { 0, 10, 30 })
        {
            for (var i = 0; i < 10; i++)
            {
                Settle(focus, input);
                results.Add(KeyAfterClick(focus, password, delay));
            }
        }
        Report(results);
        Expect(results.All(r => !r.Captured || r.DelayMs == 0), "10 ms 以上後に打って、パスワード欄を入力欄にしたことは無い");
        Expect(Settled(focus, password) == false, "落ち着いた後、パスワード欄は入力欄ではない");

        Console.WriteLine("5. 調べるのが遅い所 (フォーカスが来ると 300ms 止まる) をクリックして、すぐ打つ (5 回)");
        results.Clear();
        for (var i = 0; i < 5; i++)
        {
            Settle(focus, button);
            results.Add(KeyAfterClick(focus, slow, 0));
            Thread.Sleep(400);
        }
        Report(results);
        ExpectHookFree();
        Expect(results.All(r => r.Captured), "調べ終わるまで待って、変換ボックスに入る");

        Console.WriteLine("6. 入力欄の無いウィンドウ (ゲームの代わり) をクリックして、すぐ打つ (10 回)");
        results.Clear();
        Settle(focus, gameButton);
        for (var i = 0; i < 10; i++)
        {
            results.Add(KeyAfterClick(focus, gameButton, 0));
            Thread.Sleep(200);
        }
        Report(results);
        Expect(results.All(r => !r.Rechecked && !r.Captured), "調べ直さず (待たず)、横取りもしない");
        return failures;
    }

    private static int PendingFocus(FocusInspector focus, TextBox input, TextBox slowPassword)
    {
        var failures = 0;
        void Expect(bool ok, string what)
        {
            Console.WriteLine($"  {(ok ? "OK " : "NG ")} {what}");
            if (!ok) failures++;
        }
        // UI スレッドを止めても UI Automation が答えることがあるため、調査側の先行処理を止めて未確認の状態を作り、
        // move で入力欄を移してから (null なら移さずに)、フォーカスの通知が来たものとして調査を頼む。
        FocusSurvey? WhilePending(Action? move)
        {
            var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            focus.Enqueue(() =>
            {
                blocked.SetResult();
                resume.Task.Wait(TimeSpan.FromSeconds(5));
            });
            Task<FocusSurvey> survey;
            try
            {
                if (!blocked.Task.Wait(TimeSpan.FromSeconds(3)))
                {
                    Expect(false, "フォーカスの調査が待機に入った");
                    return null;
                }
                move?.Invoke();
                focus.Invalidate();
                survey = focus.SurveyAsync();
                Expect(!survey.IsCompleted && !focus.Resolved, "調べ終わるまで完了しない");
            }
            finally
            {
                resume.SetResult();
            }
            return survey.Wait(TimeSpan.FromSeconds(3)) ? survey.Result : null;
        }

        Console.WriteLine("7. 入力欄から、パスワード欄にフォーカスを移して、調べ終わる前に打つ");
        // Windows が別プロセスからの Activate を認めなくても前面に出るよう、最初の欄は実際にクリックする。
        Expect(Settled(focus, input), $"移動の前は入力欄の判定がある (フォーカス: {focus.Current.Description})");
        var moved = true;
        var other = WhilePending(() => moved = slowPassword.Invoke(() => slowPassword.Focus()));
        Expect(moved, "パスワード欄にフォーカスが移った");
        Expect(other is { Focus.IsPassword: true, Text: { Before: null, After: null, Selection: null } }, "移った先のパスワード欄として判定し、文字は読まない");

        Console.WriteLine("8. 入力欄のまま、調べ終わる前にまたフォーカスの通知が来て打つ (Discord の # の候補)");
        Expect(Settled(focus, input), $"通知の前は入力欄の判定がある (フォーカス: {focus.Current.Description})");
        Expect(WhilePending(null) is { Focus: { IsTextInput: true, IsPassword: false } }, "入力欄として判定する");
        return failures;
    }

    /// <summary>
    /// マウスのフックがボタンを押したのを受け取り (NoteClick・Invalidate)、アプリがクリックを処理し、
    /// keyDelayMs 後にキーを押した (フックの BeginRecheck → UI スレッドの SurveyAsync)。
    /// </summary>
    private static Result KeyAfterClick(FocusInspector focus, Control target, int keyDelayMs)
    {
        var point = (Point)target.Invoke(() => target.PointToScreen(new Point(target.Width / 2, target.Height / 2)));
        Cursor.Position = point;
        focus.NoteClick();
        focus.Invalidate();
        Click();
        if (keyDelayMs > 0) Thread.Sleep(keyDelayMs);
        var sw = Stopwatch.StartNew();
        var rechecked = focus.BeginRecheck(missesNotifications: false);
        var hookMs = sw.ElapsedMilliseconds;
        var info = focus.SurveyAsync().GetAwaiter().GetResult().Focus;
        return new Result(info is { IsTextInput: true, IsPassword: false }, rechecked, hookMs, sw.ElapsedMilliseconds, keyDelayMs, info.Description);
    }

    private static void Report(List<Result> results)
    {
        Console.WriteLine($"     変換ボックスに入れた {results.Count(r => r.Captured)}/{results.Count} 回、調べ直した {results.Count(r => r.Rechecked)} 回、" +
            $"調べ終わるまで 平均 {results.Average(r => r.TotalMs):0.0} ms・最大 {results.Max(r => r.TotalMs)} ms");
        foreach (var r in results.Where(r => !r.Captured && r.Rechecked).Take(10))
            Console.WriteLine($"       入れなかった: {r.DelayMs} ms 後のキー、{r.TotalMs} ms で調べ終えた、判定 {r.Focus}");
    }

    /// <summary>target をクリックして、フォーカスを調べ終わるまで待つ。</summary>
    private static void Settle(FocusInspector focus, Control target) => Settled(focus, target);

    private static bool Settled(FocusInspector focus, Control target)
    {
        var point = (Point)target.Invoke(() => target.PointToScreen(new Point(target.Width / 2, target.Height / 2)));
        Cursor.Position = point;
        Click();
        // 次に同じ欄をクリックしたとき、ダブルクリックにならないように待つ (ダブルクリックでは、別の欄にあるフォーカスが移らない)
        Thread.Sleep(SystemInformation.DoubleClickTime + 100);
        focus.Invalidate();
        return focus.SurveyAsync().GetAwaiter().GetResult().Focus is { IsTextInput: true, IsPassword: false };
    }

    private static void Click()
    {
        const uint LeftDown = 0x0002, LeftUp = 0x0004;
        var inputs = new[]
        {
            new Native.INPUT { type = 0, u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = LeftDown } } },
            new Native.INPUT { type = 0, u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = LeftUp } } },
        };
        Native.SendAll(inputs, "クリック");
    }
}
