using System.Text;
using Application.Abstractions;
using Confluent.Kafka;
using Confluent.SchemaRegistry.Serdes;
using Google.Protobuf;
using Microsoft.Extensions.Options;
using WhereUAt.SharedKernel;

namespace Api.Services;

public abstract class EventConsumerService<T>(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<KafkaSettings> kafkaSettings,
    IEventStore eventStore,
    ILogger logger) : BackgroundService where T : class, IMessage<T>, new()
{
    private const int MaxAttempts = 5;

    protected abstract string TopicId { get; }
    protected abstract string GroupId { get; }
    protected abstract Task<Result> HandleAsync(IServiceScopeFactory serviceScopeFactory, T @event, CancellationToken cancellationToken);

    private readonly IAsyncDeserializer<T> _deserializer = new ProtobufDeserializer<T>();
    private IConsumer<byte[], byte[]>? _consumer;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _consumer = new ConsumerBuilder<byte[], byte[]>(new ConsumerConfig
            {
                BootstrapServers = kafkaSettings.Value.BootstrapServers,
                GroupId = GroupId,
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoOffsetStore = false,
                MaxPollIntervalMs = 900_000
            })
            .Build();

        using var producer = new ProducerBuilder<byte[], byte[]>(new ProducerConfig
        {
            BootstrapServers = kafkaSettings.Value.BootstrapServers,
            EnableIdempotence = true,
            MessageTimeoutMs = 30_000
        }).Build();

        _consumer.Subscribe(TopicId);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<byte[], byte[]> consumed;
                try
                {
                    consumed = _consumer.Consume(stoppingToken);
                }
                catch (ConsumeException e) when (!e.Error.IsFatal)
                {
                    logger.LogWarning(e, "Consume failed on {Topic}", TopicId);
                    continue;
                }

                var result = await ProcessAsync(consumed, stoppingToken);

                if (result.IsFailure)
                    await SendToDlqAsync(producer, consumed, result, stoppingToken);

                try
                {
                    _consumer.StoreOffset(consumed);
                }
                catch (KafkaException e) when (!e.Error.IsFatal)
                {
                    logger.LogWarning(e, "Offset not stored for {Offset}", consumed.TopicPartitionOffset);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Consumer for {Topic} stopping", TopicId);
        }
        finally
        {
            _consumer?.Close();
        }
    }

    public override void Dispose()
    {
        _consumer?.Dispose();
        base.Dispose();
    }

    // TODO - We should handle errors here
    private async Task SendToDlqAsync(
        IProducer<byte[], byte[]> producer,
        ConsumeResult<byte[], byte[]> consumed,
        Result result,
        CancellationToken cancellationToken)
    {
        var error = string.Join("; ", result.Errors.Select(x => x.Message));
        var headers = consumed.Message.Headers;
        headers.Add("dlq-error", Encoding.UTF8.GetBytes(error));
        headers.Add("dlq-source", Encoding.UTF8.GetBytes(consumed.TopicPartitionOffset.ToString()));

        await producer.ProduceAsync($"{TopicId}.dlq", new Message<byte[], byte[]>
        {
            Key = consumed.Message.Key,
            Value = consumed.Message.Value,
            Headers = headers
        }, cancellationToken);

        logger.LogError("Message {Offset} sent to DLQ: {Error}", consumed.TopicPartitionOffset, error);
    }

    private async Task<Result> ProcessAsync(ConsumeResult<byte[], byte[]> consumed, CancellationToken cancellationToken)
    {
        T @event;
        try
        {
            var value = consumed.Message.Value;
            @event = await _deserializer.DeserializeAsync(
                value,
                value is null,
                new SerializationContext(MessageComponentType.Value, TopicId, consumed.Message.Headers));
        }
        catch (Exception e)
        {
            return Result.Failure($"Deserialization failed: {e.Message}");
        }

        for (var attempt = 1;; attempt++)
        {
            Result result;
            try
            {
                result = await HandleAsync(serviceScopeFactory, @event, cancellationToken);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                result = EventStoreErrors.Infrastructure(e.Message);
            }

            if (!result.IsTransient())
                return result;

            var available = await eventStore.IsAvailableAsync(cancellationToken);

            if (available && attempt == MaxAttempts)
                return result;

            logger.LogWarning("Attempt {Attempt} failed for {Offset}, store available: {Available}, error: {Error}",
                attempt, consumed.TopicPartitionOffset, available, string.Join("; ", result.Errors.Select(x => x.Message)));

            var delay = available
                ? TimeSpan.FromSeconds(Math.Pow(2, attempt - 1))
                : TimeSpan.FromSeconds(30);

            if (!available)
                attempt = 0;

            await Task.Delay(delay, cancellationToken);
        }
    }
}