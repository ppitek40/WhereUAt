using Domain.Events;
using Domain.Models;
using Domain.ValueObjects;
using FluentAssertions;

namespace DomainTests;

public class FenceTests
{
    private static readonly Location Center = new(Latitude.From(52.2297), Longitude.From(21.0122));
    private static readonly Location FarAway = new(Latitude.From(52.2397), Longitude.From(21.0122)); // ~1.1 km north

    private static readonly DateTimeOffset At = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static FenceCreated Created() =>
        new(
            FenceId.From(Guid.CreateVersion7()),
            FenceName.From("Home"),
            CreatorId.From(Guid.CreateVersion7()),
            TargetId.From(Guid.CreateVersion7()),
            RadiusInMeters.From(100),
            Center);

    [Fact]
    public void Create_WhenCreatorIsTarget_ReturnsFailure()
    {
        // given
        var userId = Guid.CreateVersion7();

        // when
        var result = Fence.Create(
            FenceName.From("Home"),
            CreatorId.From(userId),
            TargetId.From(userId),
            RadiusInMeters.From(100),
            Center);

        // then
        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Modify_WhenFenceDeleted_ReturnsFailure()
    {
        // given
        var fence = Fence.Load([Created(), new FenceDeleted()]).Value!;

        // when
        var result = fence.Modify(FenceName.From("New"), RadiusInMeters.From(50), FarAway, DateTimeOffset.Now);

        // then
        result.IsFailure.Should().BeTrue();
        fence.Name.Value.Should().Be("Home");
    }

    [Fact]
    public void Delete_WhenFenceAlreadyDeleted_ReturnsFailure()
    {
        // given
        var fence = Fence.Load([Created(), new FenceDeleted()]).Value!;

        // when
        var result = fence.Delete();

        // then
        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_WhenTargetWasOutsideAndMovesInside_EmitsFenceEntered()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceTargetPositionEstablished(TargetPosition.Outside, At)
        ]).Value!;

        // when
        var result = fence.Evaluate(Center, At.AddMinutes(1));

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<FenceEntered>();
        fence.TargetPosition.Should().Be(TargetPosition.Inside);
    }

    [Fact]
    public void Evaluate_WhenTargetWasInsideAndMovesOutside_EmitsFenceExited()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceTargetPositionEstablished(TargetPosition.Inside, DateTimeOffset.Now)
        ]).Value!;

        // when
        var result = fence.Evaluate(FarAway, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<FenceExited>();
        fence.TargetPosition.Should().Be(TargetPosition.Outside);
    }

    [Fact]
    public void Evaluate_WhenTargetWasUnknownAndMovesInside_EmitsFenceTargetPositionEstablished()
    {
        // given
        var fence = Fence.Load([
            Created(),
        ]).Value!;

        // when
        var result = fence.Evaluate(Center, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<FenceTargetPositionEstablished>();
        fence.TargetPosition.Should().Be(TargetPosition.Inside);
    }

    [Fact]
    public void Evaluate_WhenTargetWasUnknownAndMovesOutside_EmitsFenceTargetPositionEstablished()
    {
        // given
        var fence = Fence.Load([
            Created(),
        ]).Value!;

        // when
        var result = fence.Evaluate(FarAway, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<FenceTargetPositionEstablished>();
        fence.TargetPosition.Should().Be(TargetPosition.Outside);
    }

    [Fact]
    public void Evaluate_WhenTargetWasOutsideAndMovesOutside_EmitsNothing()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceTargetPositionEstablished(TargetPosition.Outside, DateTimeOffset.Now)
        ]).Value!;

        // when
        var result = fence.Evaluate(FarAway, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
        fence.TargetPosition.Should().Be(TargetPosition.Outside);
    }

    [Fact]
    public void Evaluate_WhenTargetWasInsideAndMovesInside_EmitsNothing()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceTargetPositionEstablished(TargetPosition.Inside, DateTimeOffset.Now)
        ]).Value!;

        // when
        var result = fence.Evaluate(Center, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
        fence.TargetPosition.Should().Be(TargetPosition.Inside);
    }

    [Fact]
    public void Evaluate_AfterFenceAreaModified_ReestablishesPositionInsteadOfEmittingEntered()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceTargetPositionEstablished(TargetPosition.Outside, DateTimeOffset.Now),
            new FenceModified(FenceName.From("Home"), RadiusInMeters.From(100), FarAway, DateTimeOffset.Now)
        ]).Value!;

        // when
        var result = fence.Evaluate(FarAway, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeOfType<FenceTargetPositionEstablished>()
            .Which.TargetPosition.Should().Be(TargetPosition.Inside);
        fence.TargetPosition.Should().Be(TargetPosition.Inside);
    }

    [Fact]
    public void Evaluate_WhenFenceDeleted_ReturnsSuccess()
    {
        // given
        var fence = Fence.Load([
            Created(),
            new FenceDeleted()
        ]).Value!;

        // when
        var result = fence.Evaluate(Center, DateTimeOffset.Now);

        // then
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeNull();
        fence.TargetPosition.Should().Be(TargetPosition.Unknown);
    }

[Fact]
public void Evaluate_WhenOccurredAtEqualsLastEvaluatedAt_EmitsNothing()
{
    // given
    var fence = Fence.Load([
        Created(),
        new FenceTargetPositionEstablished(TargetPosition.Outside, At)
    ]).Value!;

    // when
    var result = fence.Evaluate(Center, At);

    // then
    result.IsSuccess.Should().BeTrue();
    result.Value.Should().BeNull();
    fence.TargetPosition.Should().Be(TargetPosition.Outside);
}

[Fact]
public void Evaluate_WhenLocationIsOlderThanLastEvaluated_EmitsNothing()
{
    // given
    var fence = Fence.Load([
        Created(),
        new FenceTargetPositionEstablished(TargetPosition.Outside, At)
    ]).Value!;

    // when
    var result = fence.Evaluate(Center, At.AddSeconds(-1));

    // then
    result.IsSuccess.Should().BeTrue();
    result.Value.Should().BeNull();
    fence.TargetPosition.Should().Be(TargetPosition.Outside);
    fence.LastEvaluatedAt.Should().Be(At);
}

[Fact]
public void Evaluate_WhenEnterAndExitAreReplayed_EmitsNothing()
{
    // given
    var fence = Fence.Load([
        Created(),
        new FenceTargetPositionEstablished(TargetPosition.Outside, At)
    ]).Value!;
    var entered = fence.Evaluate(Center, At.AddMinutes(1));
    var exited = fence.Evaluate(FarAway, At.AddMinutes(2));

    // when
    var replayedEnter = fence.Evaluate(Center, At.AddMinutes(1));
    var replayedExit = fence.Evaluate(FarAway, At.AddMinutes(2));

    // then
    entered.Value.Should().BeOfType<FenceEntered>();
    exited.Value.Should().BeOfType<FenceExited>();
    replayedEnter.Value.Should().BeNull();
    replayedExit.Value.Should().BeNull();
    fence.TargetPosition.Should().Be(TargetPosition.Outside);
}

[Fact]
public void Evaluate_WhenLocationIsOlderThanModification_EmitsNothing()
{
    // given
    var fence = Fence.Load([
        Created(),
        new FenceModified(FenceName.From("Home"), RadiusInMeters.From(100), Center, At)
    ]).Value!;

    // when
    var result = fence.Evaluate(Center, At.AddSeconds(-1));

    // then
    result.IsSuccess.Should().BeTrue();
    result.Value.Should().BeNull();
    fence.TargetPosition.Should().Be(TargetPosition.Unknown);
}

[Fact]
public void Modify_ResetsPositionAndMovesLastEvaluatedAt()
{
    // given
    var fence = Fence.Load([
        Created(),
        new FenceTargetPositionEstablished(TargetPosition.Inside, At)
    ]).Value!;

    // when
    var result = fence.Modify(
        FenceName.From("New"), RadiusInMeters.From(50), FarAway, At.AddMinutes(1));

    // then
    result.IsSuccess.Should().BeTrue();
    result.Value!.OccurredAt.Should().Be(At.AddMinutes(1));
    fence.Name.Value.Should().Be("New");
    fence.TargetPosition.Should().Be(TargetPosition.Unknown);
    fence.LastEvaluatedAt.Should().Be(At.AddMinutes(1));
}
}