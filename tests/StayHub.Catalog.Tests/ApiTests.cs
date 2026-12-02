using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Catalog.Dal;
using StayHub.Catalog.Dal.Seeding;
using StayHub.Tests.Shared;

namespace StayHub.Catalog.Tests;

/// <summary>API-тести (WebApplicationFactory): SQL Server замінено InMemory-базою з тим самим сідінгом.</summary>
public class ApiTests : IClassFixture<ApiTests.Factory>
{
    private readonly HttpClient _client;

    public ApiTests(Factory factory) => _client = factory.CreateClient();

    public sealed class Factory : WebApplicationFactory<Program>
    {
        private readonly string _dbName = $"catalog-api-{Guid.NewGuid():N}";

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
            builder.UseSetting("ConnectionStrings:CatalogDb", "Server=unused;Database=unused");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<CatalogDbContext>>();
                services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(_dbName));

                using var scope = services.BuildServiceProvider().CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
                db.Database.EnsureCreated();
                DbInitializer.SeedAsync(db, NullLogger.Instance).GetAwaiter().GetResult();
            });
        }
    }

    [Fact]
    public async Task Paged_list_returns_total_count_and_metadata()
    {
        var response = await _client.GetAsync("/api/hotels?page=2&pageSize=5&publishedOnly=false");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, body.GetProperty("items").GetArrayLength());
        Assert.True(body.GetProperty("totalCount").GetInt32() >= 12);
        Assert.Equal(2, body.GetProperty("page").GetInt32());
        Assert.True(body.GetProperty("hasPrevious").GetBoolean());
        Assert.True(response.Headers.Contains("X-Total-Count"));
    }

    [Fact]
    public async Task Post_with_empty_name_returns_400_with_field_errors()
    {
        var response = await _client.PostAsJsonAsync("/api/hotels", new
        {
            name = "", slug = "Bad Slug", city = "Київ", address = "вул. 1", starRating = 7
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("Name", out _));
        Assert.True(errors.TryGetProperty("StarRating", out _));
    }

    [Fact]
    public async Task Fluent_validation_errors_are_returned_as_ValidationProblemDetails()
    {
        var response = await _client.PostAsJsonAsync("/api/hotels", new
        {
            name = "Valid name", slug = "Bad Slug!", city = "Київ", address = "вул. 1", starRating = 3
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("Slug", out _));
    }

    [Fact]
    public async Task Create_returns_201_and_duplicate_slug_returns_409()
    {
        var hotel = new { name = "Duplicate Test", slug = "duplicate-test", city = "Київ", address = "вул. 1", starRating = 3 };

        var first = await _client.PostAsJsonAsync("/api/hotels", hotel);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.NotNull(first.Headers.Location);

        var get = await _client.GetAsync(first.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);

        var second = await _client.PostAsJsonAsync("/api/hotels", hotel);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unknown_id_returns_404_problem_details()
    {
        var response = await _client.GetAsync("/api/hotels/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Invalid_sort_field_returns_400()
    {
        var response = await _client.GetAsync("/api/hotels?sortBy=password");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Room_types_can_be_filtered_by_amenity_and_price()
    {
        var response = await _client.GetAsync("/api/room-types?amenity=wifi&maxPrice=2000&sortBy=price&sortDir=desc");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var prices = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("basePrice").GetDecimal()).ToList();
        Assert.NotEmpty(prices);
        Assert.All(prices, p => Assert.True(p <= 2000));
        Assert.Equal(prices.OrderByDescending(p => p), prices);
    }

    [Fact]
    public async Task Swagger_is_available()
    {
        var response = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
