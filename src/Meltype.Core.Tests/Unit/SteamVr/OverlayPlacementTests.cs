// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Meltype Contributors

using System.Numerics;
using Meltype.SteamVr;

namespace Meltype.Tests;

/// <summary>変換ボックスを VR の空間に置く位置 (<see cref="OverlayPlacement"/>)。</summary>
public static class OverlayPlacementTests
{
    private const float Width = 0.2f, Height = 0.1f;
    private static readonly Vector3 Eyes = new(1, 1.6f, 2);

    private static Matrix4x4 Head(float yaw = 0, float pitch = 0) =>
        Matrix4x4.CreateRotationX(pitch) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(Eyes);

    private static Controller Hand(Vector3 at, bool grip, float yaw = 0) => new(3, Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at), grip);

    private static OverlayPlacement Shown(Matrix4x4 head, params Controller[] controllers)
    {
        var placement = new OverlayPlacement();
        placement.Show(head, controllers);
        return placement;
    }

    private static Vector3 Center(OverlayPlacement placement) => placement.Transform(Height).Translation;

    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 0.001f, $"{expected} のはずが {actual}");

    [Theory]
    [InlineData(0, 0, 0, -1)]
    [InlineData(MathF.PI / 2, 0, -1, 0)] // 左を向く
    [InlineData(0, -1.2f, 0, -1)] // 手元のキーボードを見下ろす
    [InlineData(0, -MathF.PI / 2, 0, -1)] // 真下
    public static void AppearsInTheDirectionTheHeadFaces_NearEyeLevel(float yaw, float pitch, float x, float z)
    {
        var offset = Center(Shown(Head(yaw, pitch))) - Eyes;
        AssertNear(new Vector3(x, 0, z), Vector3.Normalize(offset with { Y = 0 }));
        Assert.InRange(offset.Y, -0.3f, 0);
    }

    [Fact]
    public static void FacesTheUser()
    {
        var placement = Shown(Head(yaw: 1));
        // オーバーレイの表は +Z を向く
        var front = Vector3.TransformNormal(Vector3.UnitZ, placement.Transform(Height));
        var toEyes = Eyes - Center(placement);
        AssertNear(Vector3.Normalize(toEyes with { Y = 0 }), front);
    }

    [Fact]
    public static void GrowingDownward_KeepsTheTopEdge()
    {
        var placement = Shown(Head());
        Assert.Equal(Top(0.05f), Top(0.3f), 0.001f);

        float Top(float height) => placement.Transform(height).Translation.Y + height / 2;
    }

    [Fact]
    public static void GrippingNearby_MovesWithTheHand_AndIsRememberedRelativeToTheHead()
    {
        var placement = Shown(Head());
        var start = Center(placement);
        var move = new Vector3(0.3f, 0.2f, 0.1f);

        Assert.False(placement.Update(Head(), [Hand(start, grip: false)], Width, Height));
        Assert.True(placement.Update(Head(), [Hand(start, grip: true)], Width, Height));
        Assert.Equal(3u, placement.Device);
        Assert.False(placement.Update(Head(), [Hand(start + move, grip: true)], Width, Height));
        Assert.True(placement.Update(Head(), [Hand(start + move, grip: false)], Width, Height));
        Assert.Null(placement.Device);
        AssertNear(start + move, Center(placement));

        // 次に出すときは、向いている方向から見て同じ位置に出る
        placement.Show(Head(yaw: MathF.PI / 2), []);
        AssertNear(Vector3.Transform(start + move - Eyes, Matrix4x4.CreateRotationY(MathF.PI / 2)), Center(placement) - Eyes);
    }

    [Fact]
    public static void TurningTheHand_TurnsTheBoxAroundTheHand()
    {
        var placement = Shown(Head());
        var hand = Center(placement) + new Vector3(0.1f, 0, 0);
        placement.Update(Head(), [Hand(hand, grip: true)], Width, Height);
        placement.Update(Head(), [Hand(hand, grip: false, yaw: MathF.PI / 2)], Width, Height);
        // 手の左 10 cm にあったので、左へ 90 度回すと手前に来る
        AssertNear(hand + new Vector3(0, 0, 0.1f), Center(placement));
    }

    [Fact]
    public static void GrippingFarAway_DoesNotGrab()
    {
        // ゲームの中で物を持つ操作
        var placement = Shown(Head());
        Assert.False(placement.Update(Head(), [Hand(Center(placement) + new Vector3(0, -0.5f, 0.2f), grip: true)], Width, Height));
        // 握ったまま近づけてもつかまない
        Assert.False(placement.Update(Head(), [Hand(Center(placement), grip: true)], Width, Height));
    }

    [Fact]
    public static void GripHeldBeforeShowing_DoesNotGrabUntilGrippedAgain()
    {
        var at = Center(Shown(Head()));
        var placement = Shown(Head(), Hand(at, grip: true));
        Assert.False(placement.Update(Head(), [Hand(at, grip: true)], Width, Height));
        Assert.False(placement.Update(Head(), [Hand(at, grip: false)], Width, Height));
        Assert.True(placement.Update(Head(), [Hand(at, grip: true)], Width, Height));
    }

    [Fact]
    public static void LosingTheControllerWhileHolding_KeepsHolding()
    {
        var placement = Shown(Head());
        placement.Update(Head(), [Hand(Center(placement), grip: true)], Width, Height);
        Assert.False(placement.Update(Head(), [], Width, Height));
        Assert.Equal(3u, placement.Device);
    }
}
