using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Tests.Shared;

namespace StayHub.Bookings.Tests;

/// <summary>
/// API-тести через WebApplicationFactory: перевіряють HTTP-контракт (статуси і ProblemDetails).
/// Сервіси BLL замоковані, тому база даних не потрібна.
/// </summary>
public class ApiTests : IClassFixture<ApiTests.Factory>
{
    private readonly Factory _factory;

    public ApiTests(Factory factory)
    {
        _factory = factory;
        _factory.Bookings.Reset();
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        public Mock<IBookingService> Bookings { get; } = new();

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
            builder.UseSetting("ConnectionStrings:BookingDb",
                "Server=127.0.0.1,1;Database=Fake;User Id=x;Password=x;TrustServerCertificate=True");
            builder.UseSetting("Database:InitializeOnStartup", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IBookingService>();
                services.AddSingleton(Bookings.Object);
            });
        }
    }

    [Fact]
    public async Task Unknown_booking_returns_404_problem_details()
    {
        _factory.Bookings.Setup(s => s.GetByIdAsync(999, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NotFoundException("Booking 999 not found"));

        var response = await _factory.CreateClient().GetAsync("/api/bookings/999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
        Assert.Equal("Booking 999 not found", problem.GetProperty("detail").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Confirming_confirmed_booking_returns_409_problem_details()
    {
        _factory.Bookings.Setup(s => s.ConfirmAsync(1, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessConflictException("Invalid status transition: Confirmed -> Confirmed (booking 1)"));

        var response = await _factory.CreateClient().PostAsync("/api/bookings/1/confirm", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(409, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Confirm_returns_204_without_body()
    {
        _factory.Bookings.Setup(s => s.ConfirmAsync(5, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BookingDto { Id = 5, Status = "Confirmed" });

        var response = await _factory.CreateClient().PostAsync("/api/bookings/5/confirm", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_create_request_returns_400_before_service_call()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/bookings", new
        {
            guestId = 1,
            checkInDate = "2027-03-05",
            checkOutDate = "2027-03-01",          // раніше за заїзд
            roomIds = Array.Empty<long>(),       // порожній список
            adultsCount = 0                      // поза діапазоном
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _factory.Bookings.Verify(s => s.CreateAsync(It.IsAny<CreateBookingDto>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Create_returns_201_with_location()
    {
        _factory.Bookings.Setup(s => s.CreateAsync(It.IsAny<CreateBookingDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BookingDto { Id = 12, BookingNumber = "BK-X", Status = "Pending" });

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/bookings", new
        {
            guest = new { email = "sean.obrien@example.com", fullName = "Sean O'Brien", country = "IE" },
            checkInDate = "2027-03-01",
            checkOutDate = "2027-03-04",
            roomIds = new[] { 302 },
            adultsCount = 2
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.EndsWith("/api/bookings/12", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Swagger_document_is_available()
    {
        var response = await _factory.CreateClient().GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/bookings/{id}/confirm", json);
    }

    // ---------- Лаб. 09: JWT + [RequirePermission] (orders-api, таблиця 3.3.1)
    [Fact]
    public async Task Request_without_token_is_401()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/bookings")).StatusCode);
    }

    [Theory]
    [InlineData("manager", "PUT", "/api/bookings/1", HttpStatusCode.OK)]
    [InlineData("manager", "POST", "/api/bookings/1/confirm", HttpStatusCode.NoContent)]          // approve
    [InlineData("manager", "DELETE", "/api/bookings/1", HttpStatusCode.Forbidden)]
    [InlineData("user", "PUT", "/api/bookings/1", HttpStatusCode.Forbidden)]
    [InlineData("user", "DELETE", "/api/bookings/1", HttpStatusCode.Forbidden)]
    [InlineData("user", "POST", "/api/bookings/1/confirm", HttpStatusCode.Forbidden)]
    [InlineData("guest", "GET", "/api/bookings", HttpStatusCode.Forbidden)]
    [InlineData("admin", "DELETE", "/api/bookings/1", HttpStatusCode.NoContent)]
    public async Task Orders_permission_matrix(string role, string method, string url, HttpStatusCode expected)
    {
        _factory.Bookings.Setup(s => s.UpdateAsync(1, It.IsAny<UpdateBookingDto>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BookingDto { Id = 1, Status = "Pending" });
        _factory.Bookings.Setup(s => s.ConfirmAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BookingDto { Id = 1, Status = "Confirmed" });

        var client = _factory.CreateClient().WithToken(TestTokens.ForRole(role));
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "PUT") request.Content = JsonContent.Create(new { adultsCount = 2, specialRequests = "Quiet room" });

        Assert.Equal(expected, (await client.SendAsync(request)).StatusCode);
    }
}
