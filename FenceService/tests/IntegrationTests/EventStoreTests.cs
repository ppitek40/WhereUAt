using Application.Abstractions;
using Domain.Events;
using Domain.Models;
using Domain.ValueObjects;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace IntegrationTests;

[Collection(nameof(FenceApiCollection))]
public class EventStoreTests(FenceApiFactory factory)
{
    private sealed class FailPoint(IMongoDatabase admin) : IAsyncDisposable
    {
        public static async Task<FailPoint> EnableAsync(IMongoDatabase db, BsonDocument data)
        {
            var admin = db.Client.GetDatabase("admin");
            await admin.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "configureFailPoint", "failCommand" },
                { "mode", "alwaysOn" },
                { "data", data }
            });
            return new FailPoint(admin);
        }

        public async ValueTask DisposeAsync() =>
            await admin.RunCommandAsync<BsonDocument>(new BsonDocument
            {
                { "configureFailPoint", "failCommand" },
                { "mode", "off" }
            });
    }

    private static readonly Location Center = new(Latitude.From(52.2297), Longitude.From(21.0122));
    private static readonly Location FarAway = new(Latitude.From(52.2397), Longitude.From(21.0122)); // ~1.1 km north

    private static FenceCreated Created() =>
        new(
            FenceId.From(Guid.CreateVersion7()),
            FenceName.From("Home"),
            CreatorId.From(Guid.CreateVersion7()),
            TargetId.From(Guid.CreateVersion7()),
            RadiusInMeters.From(100),
            Center);

    [Fact]
    public async Task ShouldBeAbleToSaveAndLoadFence()
    {
        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<IEventStore>();

        var createdEvent = Created();
        await eventStore.SaveAsync(createdEvent.Id.Value, typeof(Fence), createdEvent, 1, CancellationToken.None);
        var fence = Fence.Load([createdEvent]).Value!;

        var e1 = fence.Evaluate(Center, DateTimeOffset.Now);
        await eventStore.SaveAsync(fence.Id.Value, typeof(Fence), e1.Value, 2, CancellationToken.None);

        var e2 = fence.Evaluate(FarAway, DateTimeOffset.Now);
        await eventStore.SaveAsync(fence.Id.Value, typeof(Fence), e2.Value, 3, CancellationToken.None);

        var e3 = fence.Delete();
        await eventStore.SaveAsync(fence.Id.Value, typeof(Fence), e3.Value, 4, CancellationToken.None);

        var loadedEvents = await eventStore.GetAsync(fence.Id.Value, CancellationToken.None);
        loadedEvents.Should().HaveCount(4);

        var loadedFence = Fence.Load([.. loadedEvents.Select(x => x.EventData)]);

        loadedFence.Value.Should().BeEquivalentTo(fence);

        var fences = await eventStore.GetFences(fence.TargetId.Value, CancellationToken.None);
        fences.Should().HaveCount(1);
        fences[0].FenceId.Should().Be(fence.Id.Value);
    }

    [Fact]
    public async Task SaveAsync_CalledTwice_ShouldReturnConcurrencyConflict()
    {
        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<IEventStore>();

        var createdEvent = Created();
        await eventStore.SaveAsync(createdEvent.Id.Value, typeof(Fence), createdEvent, 1, CancellationToken.None);
        var fence = Fence.Load([createdEvent]).Value!;

        var e1 = fence.Evaluate(Center, DateTimeOffset.Now);
        await eventStore.SaveAsync(fence.Id.Value, typeof(Fence), e1.Value, 2, CancellationToken.None);
        var result = await eventStore.SaveAsync(fence.Id.Value, typeof(Fence), e1.Value, 2, CancellationToken.None);

        result.IsConcurrencyConflict().Should().BeTrue();
        (await eventStore.GetAsync(fence.Id.Value, CancellationToken.None)).Should().HaveCount(2);
    }

    [Fact]
    public async Task SaveAsync_WhenConnectionDropsBeforeInsert_ReturnsWriteOutcomeUnknown()
    {
        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<IEventStore>();
        var db = scope.ServiceProvider.GetRequiredService<IMongoDatabase>();
        var created = Created();

        await using var _ = await FailPoint.EnableAsync(db, new BsonDocument
        {
            { "failCommands", new BsonArray { "insert" } },
            { "closeConnection", true }
        });

        var result = await eventStore.SaveAsync(
            created.Id.Value, typeof(Fence), created, 1, CancellationToken.None);

        result.IsWriteOutcomeUnknown().Should().BeTrue();
    }
}