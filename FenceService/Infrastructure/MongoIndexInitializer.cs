using Domain.Events;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;

namespace Infrastructure;

public class MongoIndexInitializer(IMongoDatabase database) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var streamVersionUnique = new CreateIndexModel<Event>(
            Builders<Event>.IndexKeys
                .Ascending(e => e.StreamId)
                .Ascending(e => e.Version),
            new CreateIndexOptions { Name = "ux_stream_version", Unique = true });

        var fenceCreatedByTarget = new CreateIndexModel<Event>(
            Builders<Event>.IndexKeys.Ascending("EventData.TargetId"),
            new CreateIndexOptions<Event>
            {
                Name = "ix_fencecreated_target",
                PartialFilterExpression = Builders<Event>.Filter
                    .Eq(e => e.EventType, typeof(FenceCreated).AssemblyQualifiedName)
            });

        await database.GetCollection<Event>("fences").Indexes
            .CreateManyAsync([streamVersionUnique, fenceCreatedByTarget],
                cancellationToken: cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}