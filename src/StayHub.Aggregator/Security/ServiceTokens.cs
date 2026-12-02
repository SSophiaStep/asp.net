using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace StayHub.Aggregator.Security;

/// <summary>Налаштування Client Credentials (Лаб. 09, Ч. 2): клієнт aggregator_service у Duende IdentityServer.</summary>
public sealed class ServiceClientOptions
{
    public const string Section = "ServiceClient";
    public string ClientId { get; set; } = "aggregator_service";
    /// <summary>Секрет — параметр-секрет AppHost (aggregator-client-secret), не в репозиторії.</summary>
    public string? ClientSecret { get; set; }
    public string Scope { get; set; } = "orders.read products.read reviews.read";
}

/// <summary>
/// OAuth 2.0 Client Credentials: POST {Authority}/connect/token (grant_type=client_credentials, client_id, client_secret, scope).
/// Токен кешується до закінчення строку дії (мінус 60 с) — не запитується на кожен виклик. У токені НЕМАЄ sub — лише client_id.
/// </summary>
public sealed class ClientCredentialsTokenProvider(
    HttpClient http, IConfiguration config, Microsoft.Extensions.Options.IOptions<ServiceClientOptions> options,
    TimeProvider clock, ILogger<ClientCredentialsTokenProvider> logger)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public bool IsConfigured => config["IdentityServer:Authority"] is not null && !string.IsNullOrEmpty(options.Value.ClientSecret);

    public async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        if (!IsConfigured) return null;
        if (_token is not null && clock.GetUtcNow() < _expiresAt) return _token;

        await _lock.WaitAsync(ct);
        try
        {
            if (_token is not null && clock.GetUtcNow() < _expiresAt) return _token;

            var o = options.Value;
            var endpoint = $"{config["IdentityServer:Authority"]!.TrimEnd('/')}/connect/token";
            using var response = await http.PostAsync(endpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = o.ClientId,
                ["client_secret"] = o.ClientSecret!,
                ["scope"] = o.Scope
            }), ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("Client credentials token request failed: {Status} {Body}", (int)response.StatusCode,
                    await response.Content.ReadAsStringAsync(ct));
                return null;
            }
            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
            _token = token!.AccessToken;
            _expiresAt = clock.GetUtcNow().AddSeconds(Math.Max(token.ExpiresIn - 60, 10));
            logger.LogInformation("Client credentials token issued for {ClientId} (scopes: {Scope}, expires in {Expires}s)",
                o.ClientId, token.Scope, token.ExpiresIn);
            return _token;
        }
        finally { _lock.Release(); }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("scope")] string? Scope);
}

/// <summary>
/// Додає Authorization до кожного gRPC-виклику Aggregator → сервіси:
/// IdentityServer налаштовано → токен сервісу (Client Credentials); інакше — пересилає токен користувача (token propagation).
/// </summary>
public sealed class ServiceAuthorizationHandler(ClientCredentialsTokenProvider tokens, IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(ct);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        else if (accessor.HttpContext?.Request.Headers.Authorization.ToString() is { Length: > 0 } incoming
                 && AuthenticationHeaderValue.TryParse(incoming, out var header))
            request.Headers.Authorization = header;
        return await base.SendAsync(request, ct);
    }
}
