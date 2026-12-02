extern alias aggregator;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using aggregator::StayHub.Aggregator.Clients;
using AggregatorProgram = aggregator::Program;

namespace StayHub.Platform.Tests;

/// <summary>
/// Aggregator API через WebApplicationFactory: typed HttpClients працюють через service discovery
/// (адреси з конфігурації "services:*"), а мережу замінено фейковими сервісами.
/// </summary>
public class AggregatorApiTests
{
    private sealed class Factory(FakeService bookings, FakeService catalog, FakeService reviews)
        : WebApplicationFactory<AggregatorProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            // Так Aspire передає адреси сервісів (services__bookings-api__http__0=...)
            builder.UseSetting("services:bookings-api:http:0", "http://bookings.test");
            builder.UseSetting("services:catalog-api:http:0", "http://catalog.test");
            builder.UseSetting("services:reviews-api:http:0", "http://reviews.test");
            builder.ConfigureServices(s =>
            {
                s.AddHttpClient<BookingsClient>().ConfigurePrimaryHttpMessageHandler(() => bookings);
                s.AddHttpClient<CatalogClient>().ConfigurePrimaryHttpMessageHandler(() => catalog);
                s.AddHttpClient<ReviewsClient>().ConfigurePrimaryHttpMessageHandler(() => reviews);
            });
        }
    }

    [Fact]
    public async Task Full_card_is_camelCase_and_CorrelationId_reaches_every_service()
    {
        var (bookings, catalog, reviews) = (new FakeService(Sample.Healthy), new FakeService(Sample.Healthy), new FakeService(Sample.Healthy));
        using var factory = new Factory(bookings, catalog, reviews);
        var client = factory.CreateClient();

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/aggregator/bookings/1/full");
        request.Headers.Add("X-Correlation-Id", "corr-lab05");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("corr-lab05", response.Headers.GetValues("X-Correlation-Id").Single());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("BK-0001", json.GetProperty("booking").GetProperty("bookingNumber").GetString());
        Assert.Equal(0, json.GetProperty("warnings").GetArrayLength());

        // service discovery: логічне ім'я → адреса з конфігурації; CorrelationIdHandler — у кожному виклику
        Assert.All(bookings.Requests.Concat(catalog.Requests).Concat(reviews.Requests), r =>
            Assert.Equal("corr-lab05", r.Headers.GetValues("X-Correlation-Id").Single()));
        Assert.All(catalog.SentTo, u => Assert.Equal("catalog.test", u.Host));
        Assert.All(reviews.SentTo, u => Assert.Equal("reviews.test", u.Host));
    }

    [Fact]
    public async Task Reviews_down_returns_200_with_warning_not_500()
    {
        using var factory = new Factory(new FakeService(Sample.Healthy), new FakeService(Sample.Healthy), FakeService.Down());
        var response = await factory.CreateClient().GetAsync("/api/aggregator/bookings/1/full");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("reviews-api", json.GetProperty("warnings")[0].GetString());
        Assert.False(json.GetProperty("hotels")[0].TryGetProperty("rating", out _));      // null не серіалізується
    }

    [Fact]
    public async Task Missing_booking_is_404_and_bookings_down_is_503_problem_details()
    {
        using var ok = new Factory(new FakeService(Sample.Healthy), new FakeService(Sample.Healthy), new FakeService(Sample.Healthy));
        var notFound = await ok.CreateClient().GetAsync("/api/aggregator/bookings/42/full");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal("application/problem+json", notFound.Content.Headers.ContentType?.MediaType);

        using var down = new Factory(FakeService.Down(), new FakeService(Sample.Healthy), new FakeService(Sample.Healthy));
        var unavailable = await down.CreateClient().GetAsync("/api/aggregator/bookings/1/full");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal("application/problem+json", unavailable.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Health_endpoints_from_ServiceDefaults_are_mapped()
    {
        using var factory = new Factory(new FakeService(Sample.Healthy), new FakeService(Sample.Healthy), new FakeService(Sample.Healthy));
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/alive")).StatusCode);
    }
}
