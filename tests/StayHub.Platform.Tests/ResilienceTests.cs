extern alias aggregator;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using aggregator::StayHub.Aggregator.Resilience;
using aggregator::StayHub.Aggregator.Services;
using AggregatorProgram = aggregator::Program;
using Bk = aggregator::StayHub.Bookings.Grpc;
using Ct = aggregator::StayHub.Catalog.Grpc;
using Rv = aggregator::StayHub.Reviews.Grpc;
using StayHub.Tests.Shared;

namespace StayHub.Platform.Tests;

/// <summary>Лаб. 07: retry за gRPC-статусами, circuit breaker некритичного сервісу, бізнес-метрики Aggregator.</summary>
public class ResilienceTests
{
    private sealed class Factory(FakeGrpcService bookings, FakeGrpcService catalog, FakeGrpcService reviews)
        : WebApplicationFactory<AggregatorProgram>
    {
        /// <summary>Лаб. 09: кожен клієнт фабрики — з токеном Admin (усі permissions).</summary>
        protected override void ConfigureClient(HttpClient client)
        {
            base.ConfigureClient(client);
            client.AsAdmin();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Jwt:SecretKey", TestTokens.Secret);                // Лаб. 09: ключ тестових JWT
            builder.UseSetting("services:bookings-api:grpc:0", "http://bookings.test");
            builder.UseSetting("services:catalog-api:grpc:0", "http://catalog.test");
            builder.UseSetting("services:reviews-api:grpc:0", "http://reviews.test");
            builder.ConfigureServices(s =>
            {
                s.AddGrpcClient<Bk.BookingsService.BookingsServiceClient>().ConfigurePrimaryHttpMessageHandler(() => bookings);
                s.AddGrpcClient<Ct.CatalogService.CatalogServiceClient>().ConfigurePrimaryHttpMessageHandler(() => catalog);
                s.AddGrpcClient<Rv.ReviewsService.ReviewsServiceClient>().ConfigurePrimaryHttpMessageHandler(() => reviews);
            });
        }
    }

    [Fact]
    public async Task Transient_grpc_Unavailable_is_retried_by_grpc_retry_policy()
    {
        var catalog = GrpcSample.Catalog();
        catalog.FailNextWithUnavailable = 2;                                  // два тимчасові збої, далі успіх
        using var factory = new Factory(GrpcSample.Bookings(), catalog, GrpcSample.Reviews());

        var card = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/aggregator/bookings/1/full");

        Assert.Equal(0, card.GetProperty("warnings").GetArrayLength());       // клієнт збою не побачив
        Assert.Equal(3, catalog.Requests.Count(r => r.RequestUri!.AbsolutePath == GrpcSample.GetHotels));
    }

    [Fact]
    public async Task Circuit_breaker_of_noncritical_reviews_opens_and_calls_fail_fast()
    {
        var reviews = GrpcSample.Down();
        using var factory = new Factory(GrpcSample.Bookings(), GrpcSample.Catalog(), reviews);
        var client = factory.CreateClient();

        for (var i = 0; i < 4; i++)                                           // серія збоїв → ланцюг розмикається
            await client.GetAsync($"/api/aggregator/hotels/1/overview?n={i}");
        var callsWhenOpened = reviews.Requests.Count;

        for (var i = 0; i < 3; i++)
        {
            var overview = await client.GetFromJsonAsync<JsonElement>("/api/aggregator/hotels/1/overview");
            Assert.Contains("reviews-api", overview.GetProperty("warnings")[0].GetString());   // часткова відповідь
        }

        Assert.Equal(callsWhenOpened, reviews.Requests.Count);                 // сервіс більше не викликався
    }

    [Fact]
    public void Policies_reflect_criticality_and_valid_timeouts()
    {
        foreach (var p in new[] { ServicePolicies.Bookings, ServicePolicies.Catalog, ServicePolicies.Reviews })
        {
            Assert.True(p.SamplingDuration >= 2 * p.AttemptTimeout);          // вимога валідації Polly
            Assert.True(p.TotalTimeout > p.AttemptTimeout);
            Assert.Equal(p.TotalTimeout, p.Deadline);                          // gRPC-дедлайн узгоджено з таймаутом
        }
        Assert.True(ServicePolicies.Catalog.GrpcMaxAttempts > ServicePolicies.Reviews.GrpcMaxAttempts);
        Assert.True(ServicePolicies.Catalog.FailureRatio < ServicePolicies.Reviews.FailureRatio);   // критичний — чутливіший
        Assert.True(ServicePolicies.Reviews.TotalTimeout < ServicePolicies.Catalog.TotalTimeout);   // некритичний — швидко здається
    }

    [Fact]
    public async Task Business_metrics_count_complete_and_partial_aggregations()
    {
        using var factory = new Factory(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Down());
        var meterFactory = factory.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
        using var requests = new MetricCollector<long>(meterFactory, AggregatorMetrics.MeterName, "aggregator.requests");
        using var partial = new MetricCollector<long>(meterFactory, AggregatorMetrics.MeterName, "aggregator.partial_responses");
        using var duration = new MetricCollector<double>(meterFactory, AggregatorMetrics.MeterName, "aggregator.request.duration");

        await factory.CreateClient().GetAsync("/api/aggregator/bookings/1/full");
        await factory.CreateClient().GetAsync("/api/aggregator/bookings/42/full");

        var measurements = requests.GetMeasurementSnapshot();
        Assert.Contains(measurements, m => (string?)m.Tags["result"] == "partial" && (string?)m.Tags["endpoint"] == "booking_card");
        Assert.Contains(measurements, m => (string?)m.Tags["result"] == "not_found");
        Assert.Contains(partial.GetMeasurementSnapshot(), m => (string?)m.Tags["service"] == "reviews-api");
        Assert.Equal(2, duration.GetMeasurementSnapshot().Count);              // тривалість — і для успіху, і для 404
    }
}
