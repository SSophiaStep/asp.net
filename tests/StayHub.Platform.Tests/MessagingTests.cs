using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using StayHub.Messaging;

namespace StayHub.Platform.Tests;

/// <summary>Лаб. 08: контракти подій, рішення ack/retry/DLQ, передача контексту трасування.</summary>
public class MessagingTests
{
    [Fact]
    public void Events_are_immutable_records_serialized_as_camelCase_json()
    {
        var e = new RoomTypePriceChangedEvent(1, "Готель", 2, "Deluxe", 2900m, 3100m);
        var withCorrelation = e.WithCorrelationId("corr-1");

        Assert.IsType<RoomTypePriceChangedEvent>(withCorrelation);            // with зберігає похідний тип
        Assert.Null(e.CorrelationId);                                         // оригінал не змінено
        var json = JsonSerializer.Serialize(withCorrelation, withCorrelation.GetType(), MessagingJson.Options);
        Assert.Contains("\"eventId\"", json);
        Assert.Contains("\"newPrice\":3100", json);
        Assert.Contains("\"correlationId\":\"corr-1\"", json);
        Assert.Equal(e with { }, e);                                          // порівняння за значенням
    }

    [Theory]
    [InlineData(null, 0, DeliveryDecision.Ack)]
    [InlineData("timeout", 0, DeliveryDecision.Retry)]
    [InlineData("timeout", 2, DeliveryDecision.Retry)]
    [InlineData("timeout", 3, DeliveryDecision.DeadLetter)]
    [InlineData("json", 0, DeliveryDecision.DeadLetter)]
    [InlineData("permanent", 0, DeliveryDecision.DeadLetter)]
    public void Delivery_policy_retries_transient_and_dead_letters_permanent_failures(string? error, int attempt, DeliveryDecision expected)
    {
        Exception? ex = error switch
        {
            null => null,
            "json" => new JsonException("bad json"),
            "permanent" => new PermanentMessageException("unsupported version"),
            _ => new TimeoutException("db timeout")
        };
        Assert.Equal(expected, DeliveryPolicy.Decide(ex, attempt));
    }

    [Fact]
    public void Retry_count_is_read_from_header()
    {
        Assert.Equal(0, DeliveryPolicy.ReadAttempt(null));
        Assert.Equal(2, DeliveryPolicy.ReadAttempt(new Dictionary<string, object?> { ["x-retry-count"] = 2 }));
    }

    [Fact]
    public void Trace_context_survives_the_broker_as_w3c_traceparent()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == TracePropagation.SourceName || s.Name == "test",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("test");

        var headers = new Dictionary<string, object?>();
        ActivityTraceId traceId;
        using (var http = source.StartActivity("PUT /api/room-types/1/price"))
        {
            traceId = http!.TraceId;
            TracePropagation.Inject(headers);
        }
        Assert.True(headers.ContainsKey("traceparent"));

        // з брокера заголовки приходять як byte[]
        var received = headers.ToDictionary(h => h.Key, h => (object?)System.Text.Encoding.UTF8.GetBytes((string)h.Value!));
        using var consumer = TracePropagation.StartConsumerActivity(received, "bookings.catalog-sync", "m1", "RoomTypePriceChangedEvent");

        Assert.Equal(traceId, consumer!.TraceId);                             // той самий trace
        Assert.Equal(ActivityKind.Consumer, consumer.Kind);
        Assert.Equal("rabbitmq", consumer.GetTagItem("messaging.system"));
    }

    [Fact]
    public void Each_consumer_queue_has_its_own_dead_letter_queue()
    {
        Assert.Equal("bookings.catalog-sync.dlq", CatalogTopology.BookingsSync.DeadLetterQueue);
        Assert.Contains("room_type.*", CatalogTopology.BookingsSync.Bindings);
        Assert.Contains(RoutingKeys.HotelRenamed, CatalogTopology.ReviewsSync.Bindings);
    }
}

/// <summary>
/// Наскрізна перевірка зі справжнім RabbitMQ (STAYHUB_TEST_RABBIT, напр. amqp://guest:guest@localhost:5672):
/// publish → consume → ack; збій обробника → 3 повтори з x-retry-count → DLQ; некоректний JSON → одразу DLQ.
/// </summary>
public sealed class RabbitMqIntegrationTests : IAsyncLifetime
{
    private static readonly string? Uri = Environment.GetEnvironmentVariable("STAYHUB_TEST_RABBIT");
    private IConnection? _connection;
    private readonly QueueDefinition _queue = new($"test.{Guid.NewGuid():N}", RoutingKeys.HotelRenamed);

    public async Task InitializeAsync()
    {
        if (Uri is not null) _connection = await new ConnectionFactory { Uri = new Uri(Uri) }.CreateConnectionAsync();
    }

    public async Task DisposeAsync()
    {
        if (_connection is null) return;
        await using var ch = await _connection.CreateChannelAsync();
        await ch.QueueDeleteAsync(_queue.Name);
        await ch.QueueDeleteAsync(_queue.DeadLetterQueue);
        await _connection.DisposeAsync();
    }

    private sealed class Handler : IIntegrationEventHandler<HotelRenamedEvent>
    {
        public static int Calls;
        public static bool Fail;
        public Task HandleAsync(HotelRenamedEvent e, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Fail ? throw new TimeoutException("database is down (test)") : Task.CompletedTask;
        }
    }

    private EventConsumer CreateConsumer()
    {
        var services = new ServiceCollection().AddMetrics().AddScoped<Handler>().BuildServiceProvider();
        var options = new EventConsumerOptions { Queue = _queue }.On<HotelRenamedEvent, Handler>();
        return new EventConsumer(_connection!, services.GetRequiredService<IServiceScopeFactory>(), options,
            NullLogger<EventConsumer>.Instance, services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());
    }

    private async Task<uint> CountAsync(string queue)
    {
        await using var ch = await _connection!.CreateChannelAsync();
        return await ch.MessageCountAsync(queue);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 60; i++)
        {
            try { if (await condition()) return; }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException) { }      // черга ще не оголошена
            await Task.Delay(250);
        }
    }

    [SkippableFact]
    public async Task Published_event_is_consumed_retried_and_dead_lettered()
    {
        Skip.If(Uri is null, "STAYHUB_TEST_RABBIT is not set");
        var consumer = CreateConsumer();
        await consumer.StartAsync(default);
        var publisher = new RabbitMqEventPublisher(_connection!, new HttpContextAccessor(), NullLogger<RabbitMqEventPublisher>.Instance);
        await WaitUntilAsync(async () => { await using var ch = await _connection!.CreateChannelAsync(); return await ch.ConsumerCountAsync(_queue.Name) > 0; });

        // 1) успіх → ack
        Handler.Calls = 0; Handler.Fail = false;
        await publisher.PublishAsync(new HotelRenamedEvent(1, "A", "B"), RoutingKeys.HotelRenamed);
        await WaitUntilAsync(() => Task.FromResult(Handler.Calls == 1));
        Assert.Equal(1, Handler.Calls);

        // 2) тимчасовий збій: 1 спроба + 3 повтори → DLQ
        Handler.Calls = 0; Handler.Fail = true;
        await publisher.PublishAsync(new HotelRenamedEvent(1, "B", "C"), RoutingKeys.HotelRenamed);
        await WaitUntilAsync(async () => await CountAsync(_queue.DeadLetterQueue) == 1);
        Assert.Equal(1 + DeliveryPolicy.MaxRetries, Handler.Calls);

        // 3) некоректний JSON → одразу DLQ, обробник не викликається
        Handler.Calls = 0;
        await using (var ch = await _connection!.CreateChannelAsync())
            await ch.BasicPublishAsync(CatalogTopology.Exchange, RoutingKeys.HotelRenamed, false,
                new BasicProperties { Type = nameof(HotelRenamedEvent), MessageId = "bad" }, "{not json"u8.ToArray());
        await WaitUntilAsync(async () => await CountAsync(_queue.DeadLetterQueue) == 2);
        Assert.Equal(2u, await CountAsync(_queue.DeadLetterQueue));
        Assert.Equal(0, Handler.Calls);

        await consumer.StopAsync(default);
    }
}
