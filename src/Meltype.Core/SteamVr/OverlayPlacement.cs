// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Numerics;

namespace Meltype.SteamVr;

/// <summary>
/// 変換ボックスを VR の空間のどこに置くか。長さはメートル、+Y が上、-Z が正面。
/// 出すたびに、そのとき向いている方向の同じ位置に置き、出ている間は部屋に固定する。
/// 変換ボックスの近くでグリップを握ると手に付き、離した位置を次から使う。
/// </summary>
internal sealed class OverlayPlacement
{
    // 手を伸ばせばつかめる距離。視線をふさがないように少し下げる
    private static readonly Matrix4x4 InFront = Matrix4x4.CreateTranslation(0, -0.05f, -0.55f);

    // 変換ボックスからこの距離までの手でつかめる。離れた手のグリップは、ゲームの中で物を持つ操作なので使わない
    private const float Reach = 0.1f;

    /// <summary>頭から見た、変換ボックスの上の端の真ん中。</summary>
    private Matrix4x4 _fromHead = InFront;

    /// <summary>変換ボックスの上の端の真ん中。上の端を基準にして、候補の一覧が出て下に伸びても、打った文字の高さを変えない。</summary>
    private Matrix4x4 _top;

    private (uint Device, Matrix4x4 FromHand)? _held;
    private readonly HashSet<uint> _gripped = [];

    /// <summary>付いているコントローラー。null なら <see cref="Transform"/> は部屋の中の位置、あればコントローラーから見た位置。</summary>
    public uint? Device => _held?.Device;

    /// <summary>高さが height の変換ボックスの真ん中 (OpenVR はオーバーレイを真ん中で置く)。</summary>
    public Matrix4x4 Transform(float height) => Matrix4x4.CreateTranslation(0, -height / 2, 0) * (_held?.FromHand ?? _top);

    public void Show(Matrix4x4 head, IEnumerable<Controller> controllers)
    {
        _held = null;
        _top = _fromHead * Facing(head);
        // 出したときにもう握っていたグリップでは、離して握り直すまでつかまない
        _gripped.Clear();
        _gripped.UnionWith(controllers.Where(c => c.Grip).Select(c => c.Device));
    }

    /// <summary>コントローラーの今の状態を反映する。付いているコントローラーが変わったら true。</summary>
    public bool Update(Matrix4x4? head, IReadOnlyList<Controller> controllers, float width, float height)
    {
        var before = Device;
        if (_held is { } held)
        {
            foreach (var c in controllers)
            {
                // 位置が分からなくなったコントローラーは controllers に無いので、付けたまま待つ
                if (c.Device == held.Device && !c.Grip) Release(held.FromHand * c.Pose, head);
            }
        }
        else
        {
            foreach (var c in controllers)
            {
                if (!c.Grip || _gripped.Contains(c.Device) || !IsInReach(c.Pose.Translation, width, height)) continue;
                if (!Matrix4x4.Invert(c.Pose, out var toHand)) continue;
                _held = (c.Device, _top * toHand);
                break;
            }
        }
        foreach (var c in controllers)
        {
            if (c.Grip) _gripped.Add(c.Device);
            else _gripped.Remove(c.Device);
        }
        return before != Device;
    }

    private void Release(Matrix4x4 top, Matrix4x4? head)
    {
        _held = null;
        _top = top;
        if (head is { } h && Matrix4x4.Invert(Facing(h), out var toHead)) _fromHead = top * toHead;
    }

    private bool IsInReach(Vector3 hand, float width, float height)
    {
        if (!Matrix4x4.Invert(Transform(height), out var toBox)) return false;
        var p = Vector3.Transform(hand, toBox);
        return Math.Abs(p.X) <= width / 2 + Reach && Math.Abs(p.Y) <= height / 2 + Reach && Math.Abs(p.Z) <= Reach;
    }

    /// <summary>
    /// 頭の位置と、水平に向いている方向。手元のキーボードを見下ろして打ち始めても、変換ボックスを足元に出さない。
    /// 真下を向くと正面は水平の成分を持たないので、うなずいても変わらない右の方向から求める。
    /// </summary>
    private static Matrix4x4 Facing(Matrix4x4 head)
    {
        var right = new Vector3(head.M11, 0, head.M13);
        // 首を真横に倒していると右の方向も決まらない
        right = right.LengthSquared() > 0.01f ? Vector3.Normalize(right) : Vector3.UnitX;
        var back = Vector3.Cross(right, Vector3.UnitY);
        return new Matrix4x4(
            right.X, right.Y, right.Z, 0,
            0, 1, 0, 0,
            back.X, back.Y, back.Z, 0,
            head.M41, head.M42, head.M43, 1);
    }
}
