using Application;
using Application.Abstractions;
using Domain.Events;
using Domain.Models;
using Domain.ValueObjects;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using WhereUAt.SharedKernel;

namespace ApplicationTests;

public class LocationUpdatedHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Location Center = new(Latitude.From(52.2297), Longitude.From(21.0122));
    private static readonly TargetId Target = TargetId.From(Guid.CreateVersion7());

    private readonly IEventStore _store = Substitute.For<IEventStore>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();

    [Fact]
    public async Task Handle_WhenFirstSaveConflicts_ReloadsFenceAndSavesNextVersion()
    {
        // given
        var created = Created();
        var fenceId = created.Id.Value;
        GivenFences(created);

        var v1 = new EventStored<IFenceEvent>(created, 1, typeof(FenceCreated));
        var v2 = new EventStored<IFenceEvent>(
            new FenceTargetPositionEstablished(TargetPosition.Outside, Now.AddMinutes(-1)),
            2,
            typeof(FenceTargetPositionEstablished));
        IList<EventStored<IFenceEvent>> firstLoad = [v1];
        IList<EventStored<IFenceEvent>> secondLoad = [v1, v2];

        _store.GetAsync(fenceId, Arg.Any<CancellationToken>()).Returns(firstLoad, secondLoad);
        _store.SaveAsync(fenceId, typeof(Fence), Arg.Any<IFenceEvent>(), 2, Arg.Any<CancellationToken>())
            .Returns(EventStoreErrors.ConcurrencyConflict(fenceId, 2));
        _store.SaveAsync(fenceId, typeof(Fence), Arg.Any<IFenceEvent>(), 3, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        // when
        var result = await HandleAsync();

        // then
        Assert.True(result.IsSuccess);
        await _store.Received(2).GetAsync(fenceId, Arg.Any<CancellationToken>());
        await _store.Received(1).SaveAsync(
            fenceId,
            typeof(Fence),
            Arg.Is<IFenceEvent>(e => e is FenceTargetPositionEstablished),
            2,
            Arg.Any<CancellationToken>());
        await _store.Received(1).SaveAsync(
            fenceId,
            typeof(Fence),
            Arg.Is<IFenceEvent>(e => e is FenceEntered),
            3,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenSaveAlwaysConflicts_GivesUpAfterThreeAttempts()
    {
        // given
        var fence = Created();
        GivenFences(fence);
        GivenSaveReturns(EventStoreErrors.ConcurrencyConflict(fence.Id.Value, 2));

        // when
        var result = await HandleAsync();

        // then
        Assert.True(result.IsConcurrencyConflict());
        await _store.Received(3).GetAsync(fence.Id.Value, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenOneFenceThrows_StillSavesOthersAndReturnsFailure()
    {
        // given
        var broken = Created();
        var healthy = Created();
        GivenFences(broken, healthy);
        GivenSaveReturns(Result.Success());
        _store.GetAsync(broken.Id.Value, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        // when
        var result = await HandleAsync();

        // then
        Assert.True(result.IsFailure);
        await _store.Received(1).SaveAsync(
            healthy.Id.Value,
            typeof(Fence),
            Arg.Any<IFenceEvent>(),
            2,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenFenceNotFound_DoesNotRetry()
    {
        // given
        var fence = Created();
        GivenFences(fence);
        IList<EventStored<IFenceEvent>> empty = [];
        _store.GetAsync(fence.Id.Value, Arg.Any<CancellationToken>()).Returns(empty);

        // when
        var result = await HandleAsync();

        // then
        Assert.True(result.IsFailure);
        await _store.Received(1).GetAsync(fence.Id.Value, Arg.Any<CancellationToken>());
        await _store.DidNotReceive().SaveAsync(
            Arg.Any<Guid>(),
            Arg.Any<Type>(),
            Arg.Any<IFenceEvent>(),
            Arg.Any<int>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenCreatorCannotWatch_SkipsFence()
    {
        // given
        var fence = Created();
        GivenFences(fence);
        _permissions.CanWatch(fence.CreatorId, fence.TargetId).Returns(Result.Failure("No permission"));

        // when
        var result = await HandleAsync();

        // then
        Assert.True(result.IsSuccess);
        await _store.DidNotReceive().GetAsync(fence.Id.Value, Arg.Any<CancellationToken>());
    }

    private static FenceCreated Created() =>
        new(
            FenceId.From(Guid.CreateVersion7()),
            FenceName.From("Home"),
            CreatorId.From(Guid.CreateVersion7()),
            Target,
            RadiusInMeters.From(100),
            Center);

    private void GivenFences(params FenceCreated[] created)
    {
        IList<FenceInfo> infos = [.. created.Select(c => new FenceInfo(c.Id.Value, c.CreatorId.Value))];
        _store.GetFences(Target.Value, Arg.Any<CancellationToken>()).Returns(infos);

        foreach (var c in created)
        {
            IList<EventStored<IFenceEvent>> events = [new EventStored<IFenceEvent>(c, 1, typeof(FenceCreated))];
            _store.GetAsync(c.Id.Value, Arg.Any<CancellationToken>()).Returns(events);
            _permissions.CanWatch(c.CreatorId, c.TargetId).Returns(Result.Success());
        }
    }

    private void GivenSaveReturns(Result result) =>
        _store.SaveAsync(
                Arg.Any<Guid>(),
                Arg.Any<Type>(),
                Arg.Any<IFenceEvent>(),
                Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(result);

    private Task<Result> HandleAsync() =>
        new LocationUpdatedHandler(_store, _permissions, new FenceEvaluateHandler(_store))
            .Handle(new LocationUpdatedCommand(Target.Value, 52.2297, 21.0122, Now), CancellationToken.None);
}