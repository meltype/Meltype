// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.Versioning;
using Meltype.Diagnostics;

namespace Meltype.SteamVr;

/// <summary>変換ボックスの画像。</summary>
/// <param name="Rgba">上の行から順に、1 ピクセル 4 バイト (R・G・B・A)。</param>
/// <param name="Scale">画面の拡大率 (96 dpi なら 1)。拡大率の違うモニターでも、VR の中では同じ大きさに見せる。</param>
public sealed record OverlayFrame(byte[] Rgba, int Width, int Height, float Opacity, float Scale);

/// <summary>
/// 変換ボックスを SteamVR の中にも出す。フロントは出した・消したを知らせ、頼まれたら画像を渡す。
/// SteamVR とのやり取りは専用のスレッドで行う (キーを処理するスレッドでは待たない)。
/// SteamVR を探すのは変換ボックスを出したときだけで、つながっていない間は定期的な処理をしない。
/// </summary>
public sealed class SteamVrOverlay : IDisposable
{
    // 96 dpi の 1 ピクセルの大きさ。変換ボックスを置く距離 (55 cm) で、候補の文字 (15px) が 1.3 度ほどに見える
    private const float MetersPerPixel = 0.00085f;

    // 長い文でも端まで視界に入る幅 (55 cm の距離で 57 度ほど)
    private const float MaxWidth = 0.6f;

    // 変換ボックスが出ている間に、グリップを読む間隔
    private static readonly TimeSpan GripInterval = TimeSpan.FromMilliseconds(20);

    // 変換ボックスが消えている間に、SteamVR の終了を確かめる間隔
    private static readonly TimeSpan QuitInterval = TimeSpan.FromMilliseconds(500);

    // つながらなかったとき・切れたときに、次につなぐまで空ける時間 (打つたびにプロセスを調べない)
    private const long RetryMilliseconds = 5000;

    private abstract record Message
    {
        public sealed record Shown : Message;
        public sealed record Drawn(OverlayFrame Frame) : Message;
        public sealed record Hidden : Message;
    }

    private readonly BlockingCollection<Message> _messages = [];
    private readonly Thread _thread;
    private readonly Func<OpenVr?> _connect;
    private readonly Action _requestFrame;

    // ここから下は専用のスレッドだけが使う
    private readonly OverlayPlacement _placement = new();
    private OpenVr? _vr;
    private long _retryAt;
    private bool _unsupported;
    private bool _visible;
    private float _width, _height;

    /// <param name="requestFrame">画像が要るときに専用のスレッドから呼ぶ。変換ボックスが出ていれば <see cref="Draw"/> で渡す。</param>
    [SupportedOSPlatform("windows")]
    public SteamVrOverlay(Action requestFrame) : this(requestFrame, OpenVr.ConnectToRunning) { }

    internal SteamVrOverlay(Action requestFrame, Func<OpenVr?> connect)
    {
        _requestFrame = requestFrame;
        _connect = connect;
        _thread = new Thread(Run) { IsBackground = true, Name = "SteamVR" };
        _thread.Start();
    }

    /// <summary>変換ボックスを出した・中身が変わった。</summary>
    public void Show() => _messages.Add(new Message.Shown());

    /// <summary>頼まれた画像を渡す。</summary>
    public void Draw(OverlayFrame frame) => _messages.Add(new Message.Drawn(frame));

    /// <summary>変換ボックスを消した。</summary>
    public void Hide() => _messages.Add(new Message.Hidden());

    /// <summary>接続を切り終えるまで待つ。</summary>
    public void Dispose()
    {
        _messages.CompleteAdding();
        _thread.Join();
        _messages.Dispose();
    }

    private void Run()
    {
        while (!_messages.IsCompleted)
        {
            var wait = _vr is null ? Timeout.InfiniteTimeSpan : _visible ? GripInterval : QuitInterval;
            _messages.TryTake(out var message, wait);
            try
            {
                Step(message);
            }
            catch (InvalidOperationException ex)
            {
                Log.Warn($"SteamVR に変換ボックスを出せませんでした: {ex.Message}");
                Disconnect();
            }
        }
        Disconnect();
    }

    private void Step(Message? message)
    {
        if (_vr?.IsQuitting() == true)
        {
            Log.Info("SteamVR が終了するので、接続を切ります。");
            Disconnect();
        }
        switch (message)
        {
            case Message.Shown:
                if (_vr is null) Connect();
                if (_vr is not null) _requestFrame();
                break;
            case Message.Drawn(var frame):
                if (_vr is not null) Present(_vr, frame);
                break;
            case Message.Hidden:
                if (_visible) _vr?.Hide();
                _visible = false;
                break;
            case null:
                if (_vr is not null && _visible) FollowGrip(_vr);
                break;
        }
    }

    private void Connect()
    {
        if (_unsupported || Environment.TickCount64 < _retryAt) return;
        _retryAt = Environment.TickCount64 + RetryMilliseconds;
        try
        {
            _vr = _connect();
            if (_vr is not null) Log.Info("SteamVR につなぎました。変換ボックスを VR の中にも出します。");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException)
        {
            // DLL が無い・CPU の種類が違う (ARM64 版の Meltype と x64 の SteamVR)・関数表が無い: 何度試しても変わらない
            _unsupported = true;
            Log.Warn($"この SteamVR には変換ボックスを出せません: {ex.Message}");
        }
        catch (Win32Exception ex)
        {
            // 管理者として動いている SteamVR のプロセスは読めない
            Log.Warn($"SteamVR の場所が分かりませんでした: {ex.Message}");
        }
    }

    private void Disconnect()
    {
        _vr?.Dispose();
        _vr = null;
        _visible = false;
        _retryAt = Environment.TickCount64 + RetryMilliseconds;
    }

    private void Present(OpenVr vr, OverlayFrame frame)
    {
        _width = Math.Min(frame.Width / frame.Scale * MetersPerPixel, MaxWidth);
        _height = _width * frame.Height / frame.Width;
        if (!_visible)
        {
            var (head, controllers) = vr.ReadDevices();
            // ヘッドセットの位置が分かるまでは出せない。次に打ったときにもう一度試す
            if (head is not { } h) return;
            _placement.Show(h, controllers);
        }
        vr.SetImage(frame, _width);
        Place(vr);
        if (!_visible) vr.Show();
        _visible = true;
    }

    private void FollowGrip(OpenVr vr)
    {
        var (head, controllers) = vr.ReadDevices();
        if (_placement.Update(head, controllers, _width, _height)) Place(vr);
    }

    private void Place(OpenVr vr)
    {
        var transform = _placement.Transform(_height);
        if (_placement.Device is { } device) vr.Attach(device, transform);
        else vr.Place(transform);
    }
}
