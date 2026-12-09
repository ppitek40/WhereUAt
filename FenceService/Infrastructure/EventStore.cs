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
    public async Task<Result> SaveAsync<T>(
        Guid streamId,
        Type streamType,
        T eventData,
        int version,
        CancellationToken cancellationToken)
    {
        var @event = new Event
        {
            EventData = eventData.ToBsonDocument(),
            EventType = eventData!.GetType().AssemblyQualifiedName!,
            StreamId =  streamId,
            StreamType = streamType.Name,
            PublishedAt = DateTime.UtcNow,
            Published = false,
            Version = version
        };
    
        await mongoDatabase.GetCollection<BsonDocument>("fences")
            .InsertOneAsync(@event.ToBsonDocument(), cancellationToken: cancellationToken);

        return Result.Success();
    }

    public async Task<IList<EventStored<IFenceEvent>>> GetAsync(Guid streamId, CancellationToken cancellationToken)
    {
        var collection = mongoDatabase.GetCollection<Event>("fences");

        var events = await collection.Find(x => x.StreamId.ToString() == streamId.ToString())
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
    ];}

    public async Task<IList<FenceInfo>> GetFences(Guid userId, CancellationToken cancellationToken)
    {
        var collection = mongoDatabase.GetCollection<Event>("fences");

        var events = (await collection
            .Find(x => x.EventType == typeof(FenceCreated).AssemblyQualifiedName && x.EventData["TargetId"] == new BsonBinaryData(userId, GuidRepresentation.Standard))
            .Project(x => new {x.StreamId, CreatorId = x.EventData["CreatorId"]})
            .ToListAsync(cancellationToken))
            .Select(x => new FenceInfo(x.StreamId, x.CreatorId.AsGuid));

        return [.. events.DistinctBy(x => x.FenceId)];
    }
}
