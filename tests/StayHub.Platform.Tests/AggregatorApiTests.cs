extern alias aggregator;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using AggregatorProgram = aggregator::Program;
using Bk = aggregator::StayHub.Bookings.Grpc;
using Ct = aggregator::StayHub.Catalog.Grpc;
using Rv = aggregator::StayHub.Reviews.Grpc;
using StayHub.Tests.Shared;

namespace StayHub.Platform.Tests;

/// <summary>
/// Aggregator API через WebApplicationFactory: справжні gRPC-клієнти з AddGrpcClient (service discovery за
/// "services:*:grpc", resilience, CorrelationIdHandler), а мережу замінено фейковими gRPC-сервісами.
/// </summary>
public class AggregatorApiTests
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
            // Так Aspire передає адреси endpoint "grpc" (services__catalog-api__grpc__0=...)
            builder.UseSetting("services:bookings-api:grpc:0", "http://bookings.test");
            builder.UseSetting("services:catalog-api:grpc:0", "http://catalog.test");
            builder.UseSetting("services:reviews-api:grpc:0", "http://reviews.test");
            builder.ConfigureServices(s =>
            {
                s.AddGrpcClient<Bk.BookingsService.BookingsServiceClient>().ConfigurePrimaryHttpMessageHandler(() => bookings);
                s.AddGrpcClient<Ct.CatalogService.CatalogServiceClient>().ConfigurePrimaryHttpMessageHandler(() => catalog);
                s.AddGrpcClient<Rv.ReviewsService.ReviewsServiceClient>().ConfigurePrimaryHttpMessageHandler(() => reviews);
                // Лаб. 07: health-клієнти (gRPC Health Checking Protocol) — до тих самих фейкових сервісів
                s.AddGrpcClient<Grpc.Health.V1.Health.HealthClient>("health-bookings-api").ConfigurePrimaryHttpMessageHandler(() => bookings);
                s.AddGrpcClient<Grpc.Health.V1.Health.HealthClient>("health-catalog-api").ConfigurePrimaryHttpMessageHandler(() => catalog);
                s.AddGrpcClient<Grpc.Health.V1.Health.HealthClient>("health-reviews-api").ConfigurePrimaryHttpMessageHandler(() => reviews);
            });
        }
    }

    [Fact]
    public async Task Full_card_via_grpc_and_CorrelationId_is_in_metadata_of_every_call()
    {
        var (bookings, catalog, reviews) = (GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews());
        using var factory = new Factory(bookings, catalog, reviews);

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/aggregator/bookings/1/full");
        request.Headers.Add("X-Correlation-Id", "corr-lab06");
        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("corr-lab06", response.Headers.GetValues("X-Correlation-Id").Single());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("BK-0001", json.GetProperty("booking").GetProperty("bookingNumber").GetString());
        Assert.Equal(0, json.GetProperty("warnings").GetArrayLength());

        var all = bookings.Requests.Concat(catalog.Requests).Concat(reviews.Requests).ToList();
        Assert.Equal(5, all.Count);                                           // booking, rooms, hotels, rating, reviews
        Assert.All(all, r => Assert.Equal("corr-lab06", r.Headers.GetValues("X-Correlation-Id").Single()));
        Assert.All(all, r => Assert.Equal(new Version(2, 0), r.Version));     // gRPC = HTTP/2
        Assert.All(catalog.SentTo, u => Assert.Equal("catalog.test", u.Host)); // service discovery: endpoint "grpc"
    }

    [Fact]
    public async Task Complete_response_is_cached_and_second_request_makes_no_grpc_calls()
    {
        var (bookings, catalog, reviews) = (GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews());
        using var factory = new Factory(bookings, catalog, reviews);
        var client = factory.CreateClient();

        await client.GetAsync("/api/aggregator/bookings/1/full");
        var callsAfterFirst = bookings.Requests.Count + catalog.Requests.Count + reviews.Requests.Count;
        var second = await client.GetAsync("/api/aggregator/bookings/1/full");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(callsAfterFirst, bookings.Requests.Count + catalog.Requests.Count + reviews.Requests.Count);
    }

    [Fact]
    public async Task Partial_response_is_not_cached()
    {
        var bookings = GrpcSample.Bookings();
        using var factory = new Factory(bookings, GrpcSample.Catalog(), GrpcSample.Down());
        var client = factory.CreateClient();

        var first = await client.GetFromJsonAsync<JsonElement>("/api/aggregator/bookings/1/full");
        Assert.Contains("reviews-api", first.GetProperty("warnings")[0].GetString());
        var bookingCalls = bookings.Requests.Count;

        await client.GetAsync("/api/aggregator/bookings/1/full");

        Assert.True(bookings.Requests.Count > bookingCalls);                 // відповідь зібрано заново, а не взято з кешу
    }

    [Fact]
    public async Task Missing_booking_is_404_and_bookings_down_is_503_problem_details()
    {
        using var ok = new Factory(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews());
        var notFound = await ok.CreateClient().GetAsync("/api/aggregator/bookings/42/full");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal("application/problem+json", notFound.Content.Headers.ContentType?.MediaType);

        using var down = new Factory(GrpcSample.Down(), GrpcSample.Catalog(), GrpcSample.Reviews());
        var unavailable = await down.CreateClient().GetAsync("/api/aggregator/bookings/1/full");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal("application/problem+json", unavailable.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Readiness_checks_all_grpc_dependencies_with_json_details()
    {
        using var factory = new Factory(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews());
        var client = factory.CreateClient();

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var json = await ready.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Healthy", json.GetProperty("status").GetString());
        var checks = json.GetProperty("checks").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c);
        Assert.Equal(["bookings-api", "catalog-api", "reviews-api"], checks.Keys.Order().ToArray());
        Assert.All(checks.Values, c => Assert.Contains("ready", c.GetProperty("tags").EnumerateArray().Select(t => t.GetString())));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
    }

    [Fact]
    public async Task Noncritical_reviews_down_is_Degraded_but_critical_catalog_down_is_Unhealthy()
    {
        using var reviewsDown = new Factory(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Down());
        var degraded = await reviewsDown.CreateClient().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, degraded.StatusCode);                       // Degraded → 200, трафік приймається
        Assert.Equal("Degraded", (await degraded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        using var catalogDown = new Factory(GrpcSample.Bookings(), GrpcSample.Down(), GrpcSample.Reviews());
        var client = catalogDown.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);   // liveness — без залежностей
    }
}
