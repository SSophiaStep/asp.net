using System.Security.Claims;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Security;

namespace StayHub.Bookings.Api.Infrastructure;

/// <summary>
/// Лаб. 09: поточний користувач із claims JWT (Auth Service / IdentityServer / Keycloak) для бізнес-логіки BLL.
/// Усі бронювання бачать ті, хто має orders:approve (admin, manager), і сервіси з токеном Client Credentials (без sub).
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? User => accessor.HttpContext?.User;
    private ClaimsPrincipal Principal => User!;
    private bool IsAuthenticated => User?.Identity?.IsAuthenticated == true;

    public string? UserId => User?.FindFirstValue("sub") ?? User?.FindFirstValue("client_id");

    public string Name => !IsAuthenticated ? "system"
        : Principal.FindFirstValue("username") ?? Principal.FindFirstValue("preferred_username") ?? Principal.FindFirstValue("name")
          ?? Principal.FindFirstValue("client_id") ?? Principal.FindFirstValue("sub") ?? "unknown";

    public string? Email => User?.FindFirstValue("email");

    public bool CanAccessAllBookings =>
        !IsAuthenticated                                                         // фонова обробка (gRPC health, події) — без HttpContext-користувача
        || (User!.FindFirst("sub") is null && User.FindFirst("client_id") is not null)  // service-to-service
        || PermissionAuthorizationHandler.GetPermissions(User).Contains(Permissions.OrdersApprove);
}
