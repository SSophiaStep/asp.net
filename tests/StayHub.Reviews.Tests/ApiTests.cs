using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Domain.Interfaces;
using StayHub.Tests.Shared;

namespace StayHub.Reviews.Tests;

/// <summary>Web API через WebApplicationFactory; MongoDB замінено in-memory репозиторієм.</summary>
public class ApiTests : IClassFixture<ApiTests.Factory>
{
    private readonly HttpClient _client;

    public ApiTests(Factory factory) => _client = factory.CreateClient();

    public sealed class Factory : WebApplicationFactory<Program>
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
            builder.UseSetting("MongoDb:InitializeOnStartup", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IReviewRepository>();
                services.RemoveAll<IReviewQueries>();
                services.AddSingleton<InMemoryReviewRepository>();
                services.AddSingleton<IReviewRepository>(sp => sp.GetRequiredService<InMemoryReviewRepository>());
                services.AddScoped<IReviewQueries, InMemoryReviewQueries>();
            });
        }
    }

    private static object NewReview(long guestId, int rating = 5) => new
    {
        hotelId = 1, hotelName = "Готель «Буковина»", guestId, authorName = "Тест", rating, text = "Чудово"
    };

    [Fact]
    public async Task Post_returns_201_with_Location_and_string_ObjectId()
    {
        var response = await _client.PostAsJsonAsync("/api/reviews", NewReview(guestId: 501));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        Assert.True(MongoDB.Bson.ObjectId.TryParse(id, out _));
        Assert.EndsWith($"/api/reviews/{id}", response.Headers.Location!.ToString());

        var get = await _client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("\"0\"", get.Headers.ETag?.Tag);
    }

    [Fact]
    public async Task Rating_10_returns_400_ValidationProblemDetails()
    {
        var response = await _client.PostAsJsonAsync("/api/reviews", NewReview(guestId: 502, rating: 10));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("Rating", out _));
    }

    [Fact]
    public async Task Validation_error_is_problem_json_even_when_client_accepts_text_plain()
    {
        // Swagger UI за замовчуванням надсилає Accept: text/plain
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/reviews") { Content = JsonContent.Create(NewReview(guestId: 505, rating: 10)) };
        request.Headers.TryAddWithoutValidation("Accept", "text/plain");
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.True(problem.GetProperty("errors").TryGetProperty("Rating", out _));
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Duplicate_review_is_rejected_not_500()
    {
        Assert.Equal(HttpStatusCode.Created, (await _client.PostAsJsonAsync("/api/reviews", NewReview(guestId: 503))).StatusCode);
        var second = await _client.PostAsJsonAsync("/api/reviews", NewReview(guestId: 503));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task Unknown_id_returns_404_and_invalid_id_returns_400()
    {
        var missing = await _client.GetAsync($"/api/reviews/{MongoDB.Bson.ObjectId.GenerateNewId()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);

        var invalid = await _client.GetAsync("/api/reviews/not-an-object-id");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Stale_If_Match_returns_409()
    {
        var created = await _client.PostAsJsonAsync("/api/reviews", NewReview(guestId: 504));
        var location = created.Headers.Location!;

        var request = new HttpRequestMessage(HttpMethod.Put, location)
        {
            Content = JsonContent.Create(new { rating = 4, text = "Оновлено" })
        };
        request.Headers.TryAddWithoutValidation("If-Match", "\"7\"");
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_is_available_and_shows_If_Match_header()
    {
        var response = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("If-Match", await response.Content.ReadAsStringAsync());
    }
}
