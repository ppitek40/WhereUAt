using Application;
using Application.Abstractions;
using Domain.Events;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using WhereUAt.SharedKernel;

namespace Infrastructure;

public class EventStore(IMongoDatabase mongoDatabase) : IEventStore
{
    private readonly TimeSpan _maxTime = TimeSpan.FromSeconds(5);

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_maxTime);

        try
        {
            await mongoDatabase.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cts.Token);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<Result> SaveAsync<T>(
        Guid streamId,
        Type streamType,
        T eventData,
        int version,
        CancellationToken cancellationToken)
    {
        var @event = new Event
        {
            Id = ObjectId.GenerateNewId(),
            EventData = eventData.ToBsonDocument(),
            EventType = eventData!.GetType().AssemblyQualifiedName!,
            StreamId = streamId,
            StreamType = streamType.Name,
            PublishedAt = DateTime.UtcNow,
            Published = false,
            Version = version
        };

        var collection = mongoDatabase.GetCollection<Event>("fences");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_maxTime);

        try
        {
            await collection.InsertOneAsync(@event, cancellationToken: cts.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return await ResolveAmbiguousWriteAsync(collection, @event, cancellationToken);
        }
        catch (MongoWriteException ex)
            when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await ResolveAmbiguousWriteAsync(collection, @event, cancellationToken);
        }
        catch (Exception ex) when (IsAmbiguousWriteFailure(ex))
        {
            return await ResolveAmbiguousWriteAsync(collection, @event, cancellationToken);
        }

        return Result.Success();
    }

    public async Task<IList<EventStored<IFenceEvent>>> GetAsync(Guid streamId, CancellationToken cancellationToken)
    {
        var collection = mongoDatabase.GetCollection<Event>("fences");

        var events = await collection.Find(x => x.StreamId == streamId, new FindOptions
            {
                MaxTime = _maxTime
            })
            .Sort(Builders<Event>.Sort.Ascending(x => x.Version)).ToListAsync(cancellationToken);

        return
        [
            .. events.Select(x =>
            {
                var eventType = Type.GetType(x.EventType)
                                ?? throw new InvalidOperationException($"Cannot resolve event type '{x.EventType}'.");

                var eventData = (IFenceEvent)BsonSerializer.Deserialize(x.EventData, eventType);

                return new EventStored<IFenceEvent>(eventData, x.Version, eventType);
            })
        ];
    }

    public async Task<IList<FenceInfo>> GetFences(Guid userId, CancellationToken cancellationToken)
    {
        var collection = mongoDatabase.GetCollection<Event>("fences");

        var events = (await collection
                .Find(x => x.EventType == typeof(FenceCreated).AssemblyQualifiedName && x.EventData["TargetId"] == new BsonBinaryData(userId, GuidRepresentation.Standard),
                    new FindOptions
                    {
                        MaxTime = _maxTime
                    })
                .Project(x => new { x.StreamId, CreatorId = x.EventData["CreatorId"] })
                .ToListAsync(cancellationToken))
            .Select(x => new FenceInfo(x.StreamId, x.CreatorId.AsGuid));

        return [.. events.DistinctBy(x => x.FenceId)];
    }

    private static async Task<Result> ResolveAmbiguousWriteAsync(
        IMongoCollection<Event> collection,
        Event attempted,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            var storedId = await collection
                .WithReadPreference(ReadPreference.Primary)
                .WithReadConcern(ReadConcern.Majority)
                .Find(x => x.StreamId == attempted.StreamId && x.Version == attempted.Version)
                .Project(x => x.Id)
                .FirstOrDefaultAsync(cts.Token);

            if (storedId == default)
                return EventStoreErrors.WriteOutcomeUnknown(attempted.StreamId, attempted.Version);

            return storedId == attempted.Id
                ? Result.Success()
                : EventStoreErrors.ConcurrencyConflict(attempted.StreamId, attempted.Version);
        }
        catch (Exception ex) when (IsAmbiguousWriteFailure(ex)
                                   || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return EventStoreErrors.WriteOutcomeUnknown(attempted.StreamId, attempted.Version);
        }
    }

    private static bool IsAmbiguousWriteFailure(Exception ex) =>
        ex switch
        {
            MongoConnectionException => true,
            MongoWriteException { WriteError: null, WriteConcernError: not null } =>
                true,
            MongoWriteConcernException => true,
            TimeoutException => true,
            _ => false
        };
}