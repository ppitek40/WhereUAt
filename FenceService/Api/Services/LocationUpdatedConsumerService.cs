using Application;
using Application.Abstractions;
using Microsoft.Extensions.Options;
using WhereUAt.Contracts.Location.V1;
using WhereUAt.SharedKernel;

namespace Api.Services;

public class LocationUpdatedConsumerService(IServiceScopeFactory scopeFactory, IOptions<KafkaSettings> kafkaSettings, IEventStore eventStore, ILogger<LocationUpdatedConsumerService> logger)
    : EventConsumerService<LocationUpdated>(scopeFactory, kafkaSettings, eventStore, logger)
{
    protected override string TopicId => "location.location-updated.v1";
    protected override string GroupId => "location-updated.consumer";

    protected override async Task<Result> HandleAsync(IServiceScopeFactory serviceScopeFactory, LocationUpdated @event, CancellationToken cancellationToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<LocationUpdatedHandler>();
        return await handler.Handle(new LocationUpdatedCommand(
                Guid.Parse(@event.UserId),
                @event.Latitude,
                @event.Longitude,
                @event.OccurredAt.ToDateTimeOffset()),
            cancellationToken);
    }
}