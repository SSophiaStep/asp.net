extern alias gateway;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using GatewayProgram = gateway::Program;
using StayHub.Tests.Shared;

namespace StayHub.Platform.Tests;

/// <summary>
/// Gateway (YARP) з реальним проксуванням: «мікросервіс» — маленький Kestrel-сервер на випадковому порту,
/// що повертає шлях і отриманий X-Correlation-Id. Адреси кластерів — через service discovery ("services:*").
/// </summary>
public sealed class GatewayTests : IAsyncLifetime
{
    private WebApplication? _backend;
    private string _backendUrl = "";

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _backend = builder.Build();
        _backend.Map("/{**path}", (HttpContext ctx) => Results.Json(new
        {
            service = "fake",
            path = ctx.Request.Path.Value,
            correlationId = ctx.Request.Headers["X-Correlation-Id"].ToString(),
            userId = ctx.Request.Headers["X-User-Id"].ToString(),                       // Лаб. 09: transforms Gateway
            authorization = ctx.Request.Headers.Authorization.ToString()
        }));
        await _backend.StartAsync();
        _backendUrl = _backend.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    public async Task DisposeAsync()
    {
        if (_backend is not null) await _backend.DisposeAsync();
    }

    private WebApplicationFactory<GatewayProgram> Gateway(string? reviewsUrl = null) => new WebApplicationFactory<GatewayProgram>()
        .WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("Jwt:SecretKey", TestTokens.Secret);                      // Лаб. 09: Gateway валідує JWT
            b.UseSetting("services:auth-service:http:0", _backendUrl);
            b.UseSetting("services:payments-api:http:0", _backendUrl);
            b.UseSetting("services:bookings-api:http:0", _backendUrl);
            b.UseSetting("services:catalog-api:http:0", _backendUrl);
            b.UseSetting("services:reviews-api:http:0", reviewsUrl ?? _backendUrl);
            b.UseSetting("services:aggregator:http:0", _backendUrl);
        });

    [Theory]
    [InlineData("/api/bookings/1")]
    [InlineData("/api/hotels?page=1")]
    [InlineData("/api/reviews")]
    [InlineData("/api/aggregator/bookings/1/full")]
    public async Task Requests_are_proxied_and_CorrelationId_is_generated_and_forwarded(string url)
    {
        using var gateway = Gateway();
        var response = await gateway.CreateClient().AsAdmin().GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var correlationId = response.Headers.GetValues("X-Correlation-Id").Single();
        Assert.True(Guid.TryParse(correlationId, out _));                               // згенеровано на вході
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(correlationId, body.GetProperty("correlationId").GetString());     // дійшов до сервісу
        Assert.Equal(url.Split('?')[0], body.GetProperty("path").GetString());
    }

    [Fact]
    public async Task Client_CorrelationId_is_preserved()
    {
        using var gateway = Gateway();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/rooms/101");
        request.Headers.Add("X-Correlation-Id", "client-supplied-id");

        var response = await gateway.CreateClient().AsAdmin().SendAsync(request);

        Assert.Equal("client-supplied-id", response.Headers.GetValues("X-Correlation-Id").Single());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("client-supplied-id", body.GetProperty("correlationId").GetString());
    }

    [Fact]
    public async Task Unavailable_service_returns_502_with_CorrelationId()
    {
        using var gateway = Gateway(reviewsUrl: "http://127.0.0.1:9");                // нічого не слухає
        var response = await gateway.CreateClient().AsAdmin().GetAsync("/api/reviews");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.True(response.Headers.Contains("X-Correlation-Id"));
    }

    [Fact]
    public async Task Specific_routes_have_priority_over_catch_all()
    {
        using var gateway = Gateway();
        var json = await gateway.CreateClient().AsAdmin().GetFromJsonAsync<JsonElement>("/");
        var routes = json.GetProperty("routes").EnumerateArray()
            .ToDictionary(r => r.GetProperty("routeId").GetString()!, r => r);

        Assert.Equal("reviews", routes["hotel-rating"].GetProperty("clusterId").GetString());
        Assert.Equal("catalog", routes["hotels"].GetProperty("clusterId").GetString());
        Assert.True(routes["hotel-rating"].GetProperty("order").GetInt32() < routes["hotels"].GetProperty("order").GetInt32());
        Assert.Equal(1, routes["aggregator"].GetProperty("order").GetInt32());
    }

    // ---------- Лаб. 09: JWT у Gateway
    [Theory]
    [InlineData("/api/bookings")]
    [InlineData("/api/hotels")]
    [InlineData("/api/payments")]
    [InlineData("/users")]
    public async Task Protected_routes_without_token_are_401_before_proxying(string url)
    {
        using var gateway = Gateway();
        var response = await gateway.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_or_expired_token_is_rejected_by_gateway()
    {
        using var gateway = Gateway();
        var forged = TestTokens.Create(secret: "forged-secret-forged-secret-forged-secret-0123456789");
        Assert.Equal(HttpStatusCode.Unauthorized, (await gateway.CreateClient().WithToken(forged).GetAsync("/api/bookings")).StatusCode);
        var expired = TestTokens.Create(lifetime: TimeSpan.FromMinutes(-10));
        Assert.Equal(HttpStatusCode.Unauthorized, (await gateway.CreateClient().WithToken(expired).GetAsync("/api/bookings")).StatusCode);
    }

    [Fact]
    public async Task Auth_routes_are_anonymous_and_proxied_to_auth_service()
    {
        using var gateway = Gateway();
        var response = await gateway.CreateClient().PostAsJsonAsync("/auth/login", new { login = "x", password = "y" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/auth/login", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("path").GetString());
    }

    [Fact]
    public async Task Authorization_is_forwarded_and_X_User_Id_comes_from_token_not_from_client()
    {
        using var gateway = Gateway();
        var token = TestTokens.Admin();
        var sub = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(token).Subject;
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/bookings/1");
        request.Headers.Add("X-User-Id", "spoofed-admin");                             // підробка клієнтом

        var body = await (await gateway.CreateClient().WithToken(token).SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal($"Bearer {token}", body.GetProperty("authorization").GetString());
        Assert.Equal(sub, body.GetProperty("userId").GetString());
    }

    // ---------- Лаб. 10: /api/products — псевдонім каталогу (для перевірки в Kubernetes)
    [Fact]
    public async Task Products_alias_is_rewritten_to_hotels_of_catalog()
    {
        using var gateway = Gateway();
        var body = await (await gateway.CreateClient().AsAdmin().GetAsync("/api/products/5?x=1")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/api/hotels/5", body.GetProperty("path").GetString());
    }
}
