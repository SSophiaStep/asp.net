using System.Security.Claims;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace StayHub.ApiGateway.Infrastructure;

/// <summary>
/// Лаб. 09: Gateway ВАЛІДУЄ JWT перед проксіюванням (AuthorizationPolicy маршруту) і форвардить заголовок Authorization
/// без змін — сервіси валідують токен незалежно (permissions). Додатково — X-User-Id / X-User-Name з claims
/// (вхідні значення цих заголовків від клієнта видаляються: їх не можна підробити).
/// </summary>
public sealed class UserContextTransformProvider : ITransformProvider
{
    public const string UserIdHeader = "X-User-Id";
    public const string UserNameHeader = "X-User-Name";

    public void ValidateRoute(TransformRouteValidationContext context) { }
    public void ValidateCluster(TransformClusterValidationContext context) { }

    public void Apply(TransformBuilderContext context)
    {
        context.AddRequestTransform(transform =>
        {
            var headers = transform.ProxyRequest.Headers;
            headers.Remove(UserIdHeader);
            headers.Remove(UserNameHeader);

            var user = transform.HttpContext.User;
            if (user.Identity?.IsAuthenticated == true)
            {
                if ((user.FindFirstValue("sub") ?? user.FindFirstValue("client_id")) is { } id)
                    headers.TryAddWithoutValidation(UserIdHeader, id);
                if ((user.FindFirstValue("username") ?? user.FindFirstValue("preferred_username") ?? user.FindFirstValue("name")) is { } name)
                    headers.TryAddWithoutValidation(UserNameHeader, Uri.EscapeDataString(name));
            }
            return ValueTask.CompletedTask;
        });
    }
}
