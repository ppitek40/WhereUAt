using WhereUAt.SharedKernel;

namespace Application.Abstractions;

public abstract record TransientError(string Message) : ApplicationError(Message);

public sealed record ConcurrencyConflictError(Guid StreamId, int ExpectedVersion)
    : TransientError($"Stream {StreamId} already has version {ExpectedVersion}.");

public sealed record WriteOutcomeUnknownError(Guid StreamId, int Version)
    : TransientError($"Write of stream {StreamId} version {Version} may or may not have been persisted.");

public sealed record InfrastructureError(string Message) : TransientError(Message);


public sealed record ExecutionTimeoutError() : ApplicationError("Execution timeout.");

public static class EventStoreErrors
{
    public static Result ConcurrencyConflict(Guid streamId, int expectedVersion)
    {
        var result = Result.Success();
        result.AddError(new ConcurrencyConflictError(streamId, expectedVersion));
        return result;
    }

    public static Result WriteOutcomeUnknown(Guid streamId, int version)
    {
        var result = Result.Success();
        result.AddError(new WriteOutcomeUnknownError(streamId, version));
        return result;
    }

    public static Result ExecutionTimeout()
    {
        var result = Result.Success();
        result.AddError(new ExecutionTimeoutError());
        return result;
    }

    public static Result Infrastructure(string message)
    {
        var result = Result.Success();
        result.AddError(new InfrastructureError(message));
        return result;
    }

    public static bool IsTransient(this Result result) =>
        result.Errors.OfType<TransientError>().Any();

    public static bool IsConcurrencyConflict(this Result result) =>
        result.Errors.OfType<ConcurrencyConflictError>().Any();

    public static bool IsExecutionTimeout(this Result result) =>
        result.Errors.OfType<ExecutionTimeoutError>().Any();

    public static bool IsWriteOutcomeUnknown(this Result result) =>
        result.Errors.OfType<WriteOutcomeUnknownError>().Any();
}