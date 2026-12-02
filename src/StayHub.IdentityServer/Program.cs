using StayHub.IdentityServer;

// =====================================================================
// Лаб. 09, Ч. 2 — Duende IdentityServer: OAuth 2.0 / OpenID Connect provider.
//   Authorization Code (postman — confidential; swagger — public + PKCE), Client Credentials (aggregator_service).
//   Discovery: /.well-known/openid-configuration; токени: /connect/authorize, /connect/token.
// =====================================================================
var builder = WebApplication.CreateBuilder(args);
var app = builder.ConfigureServices().ConfigurePipeline();

await SeedData.InitializeAsync(app);
app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
