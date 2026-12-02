extern alias identityserver;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Config = identityserver::StayHub.IdentityServer.Config;
using IdentityServerProgram = identityserver::Program;

namespace StayHub.Auth.Tests;

/// <summary>Duende IdentityServer (Ч. 2): EF-сховища на InMemory, справжні endpoints /connect/token і /connect/authorize.</summary>
public sealed class IdentityServerTests : IClassFixture<IdentityServerTests.Factory>
{
    private const string AggregatorSecret = "aggregator-test-secret";
    private readonly Factory _factory;
    public IdentityServerTests(Factory factory) => _factory = factory;

    public sealed class Factory : WebApplicationFactory<IdentityServerProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Clients:Postman:Secret", "postman-test-secret");
            builder.UseSetting("Clients:Aggregator:Secret", AggregatorSecret);
            builder.UseSetting("Seed:DemoPassword", "Demo#Pass123");
        }
    }

    private static IConfiguration TestConfig() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Clients:Postman:Secret"] = "x", ["Clients:Aggregator:Secret"] = "y"
    }).Build();

    [Fact]
    public void Clients_postman_auth_code_aggregator_client_credentials_swagger_public_pkce()
    {
        var clients = Config.Clients(TestConfig()).ToDictionary(c => c.ClientId);

        Assert.Equal(GrantTypes.Code, clients["postman"].AllowedGrantTypes);
        Assert.True(clients["postman"].RequireClientSecret);
        Assert.Equal(GrantTypes.ClientCredentials, clients["aggregator_service"].AllowedGrantTypes);
        Assert.DoesNotContain(clients["aggregator_service"].AllowedScopes, s => s.EndsWith(".write"));
        Assert.Equal(GrantTypes.Code, clients["swagger"].AllowedGrantTypes);
        Assert.True(clients["swagger"].RequirePkce);
        Assert.False(clients["swagger"].RequireClientSecret);
    }

    [Fact]
    public void Api_resources_and_scopes_are_defined_per_microservice()
    {
        Assert.Equal(["orders_api", "payments_api", "products_api", "reviews_api"], Config.ApiResources.Select(r => r.Name).Order());
        Assert.Contains("orders.read", Config.ApiResources.Single(r => r.Name == "orders_api").Scopes);
        Assert.Contains("orders.write", Config.ApiScopes.Select(s => s.Name));
    }

    [Fact]
    public async Task Discovery_document_is_served()
    {
        var discovery = await _factory.CreateClient().GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.EndsWith("/connect/token", discovery.GetProperty("token_endpoint").GetString());
        Assert.Contains("client_credentials", discovery.GetProperty("grant_types_supported").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Client_credentials_token_has_scopes_and_audience_but_no_sub()
    {
        var response = await _factory.CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "aggregator_service", ["client_secret"] = AggregatorSecret,
            ["scope"] = "orders.read products.read"
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString();
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);

        Assert.Null(jwt.Subject);                                                      // немає user context
        Assert.Equal("aggregator_service", jwt.Claims.Single(c => c.Type == "client_id").Value);
        Assert.Contains("orders_api", jwt.Audiences);
        Assert.Contains("products_api", jwt.Audiences);
        Assert.Equal(["orders.read", "products.read"], jwt.Claims.Where(c => c.Type == "scope").Select(c => c.Value).Order());
    }

    [Fact]
    public async Task Client_credentials_with_wrong_secret_or_disallowed_scope_is_rejected()
    {
        var client = _factory.CreateClient();
        var wrongSecret = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "aggregator_service", ["client_secret"] = "wrong"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, wrongSecret.StatusCode);

        var writeScope = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = "aggregator_service", ["client_secret"] = AggregatorSecret, ["scope"] = "orders.write"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, writeScope.StatusCode);
    }

    [Fact]
    public async Task Public_swagger_client_without_pkce_is_rejected()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var url = "/connect/authorize?client_id=swagger&response_type=code&scope=openid%20orders.read" +
                  "&redirect_uri=" + Uri.EscapeDataString("http://localhost:5080/swagger/oauth2-redirect.html");
        var response = await client.GetAsync(url);

        // Без code_challenge IdentityServer не видає код: редирект на сторінку помилки (а не на login)
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/home/error", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        var withPkce = await client.GetAsync(url + "&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256");
        Assert.Contains("/Account/Login", withPkce.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
