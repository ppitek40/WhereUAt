using Application.Abstractions;
using Domain.ValueObjects;
using WhereUAt.SharedKernel;

namespace Application;

public record LocationUpdatedCommand(
    Guid UserId,
    double Latitude,
    double Longitude,
    DateTimeOffset OccurredAt);

public class LocationUpdatedHandler(
    IEventStore eventStore,
    IPermissionService permissionService,
    FenceEvaluateHandler fenceEvaluateHandler)
{
    public async Task<Result> Handle(LocationUpdatedCommand location, CancellationToken cancellationToken)
    {
        var fences = await eventStore.GetFences(location.UserId, cancellationToken);
        var outcome = Result.Success();

        foreach (var fenceInfo in fences)
        {
            if (permissionService.CanWatch(CreatorId.From(fenceInfo.CreatorId), TargetId.From(location.UserId)).IsFailure)
                continue;

            try
            {
                var result = await EvaluateWithRetryAsync(fenceInfo.FenceId, location, cancellationToken);
                result.Errors.ForEach(outcome.AddError);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                outcome.AddError(new InfrastructureError(ex.Message));
            }
        }

        return outcome;
    }

    private async Task<Result> EvaluateWithRetryAsync(
        Guid fenceId,
        LocationUpdatedCommand location,
        CancellationToken cancellationToken)
    {
        var command = new FenceEvaluateCommand(
            fenceId,
            new Location(Latitude.From(location.Latitude), Longitude.From(location.Longitude)),
            location.OccurredAt);

        for (var attempt = 1;; attempt++)
        {
            var result = await fenceEvaluateHandler.Handle(command, cancellationToken);

            if (result.IsSuccess)
                return result;

            if (attempt == 3)
                return result;

            if (!result.IsConcurrencyConflict() && !result.IsWriteOutcomeUnknown())
                return result;

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken);
        }
    }
}