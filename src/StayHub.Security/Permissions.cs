namespace StayHub.Security;

/// <summary>
/// Permissions (Keycloak authorization scopes) за таблицями 3.3.1–3.3.3 Лаб. 09.
/// У платформі StayHub: orders-api ⇔ bookings-api (бронювання), products-api ⇔ catalog-api (готелі),
/// payments-api — сервіс-заглушка платежів.
/// </summary>
public static class Permissions
{
    public const string OrdersRead = "orders:read";
    public const string OrdersCreate = "orders:create";
    public const string OrdersUpdate = "orders:update";
    public const string OrdersDelete = "orders:delete";
    public const string OrdersApprove = "orders:approve";

    public const string ProductsRead = "products:read";
    public const string ProductsCreate = "products:create";
    public const string ProductsUpdate = "products:update";
    public const string ProductsDelete = "products:delete";
    public const string ProductsPublish = "products:publish";

    public const string PaymentsRead = "payments:read";
    public const string PaymentsProcess = "payments:process";
    public const string PaymentsRefund = "payments:refund";

    public const string ReviewsRead = "reviews:read";
    public const string ReviewsWrite = "reviews:write";
    public const string ReviewsModerate = "reviews:moderate";

    public static readonly string[] Orders = [OrdersRead, OrdersCreate, OrdersUpdate, OrdersDelete, OrdersApprove];
    public static readonly string[] Products = [ProductsRead, ProductsCreate, ProductsUpdate, ProductsDelete, ProductsPublish];
    public static readonly string[] Payments = [PaymentsRead, PaymentsProcess, PaymentsRefund];
    public static readonly string[] Reviews = [ReviewsRead, ReviewsWrite, ReviewsModerate];
    public static readonly string[] All = [.. Orders, .. Products, .. Payments, .. Reviews];

    /// <summary>
    /// Матриця ролей (таблиця 7): які permissions має кожна роль. Джерело істини для Keycloak — Pulumi-проєкт
    /// (infra/keycloak); тут — та сама матриця для ролей Auth Service (Ч. 1), де permissions виводяться з ролей.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> ByRole = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["admin"] = All,
        ["manager"] = [OrdersRead, OrdersUpdate, OrdersApprove, ProductsRead, ProductsUpdate, ProductsPublish, ReviewsRead, ReviewsWrite, ReviewsModerate],
        ["user"] = [OrdersRead, OrdersCreate, ProductsRead, ReviewsRead, ReviewsWrite],
        ["guest"] = [ProductsRead, ReviewsRead]
    };
}

/// <summary>
/// OAuth-scopes Duende IdentityServer (Ч. 2) — грубіші за permissions: read / write на API.
/// Scope покриває набір permissions; той самий [RequirePermission] приймає і scope-токени.
/// </summary>
public static class Scopes
{
    public const string OrdersRead = "orders.read";
    public const string OrdersWrite = "orders.write";
    public const string ProductsRead = "products.read";
    public const string ProductsWrite = "products.write";
    public const string ReviewsRead = "reviews.read";
    public const string ReviewsWrite = "reviews.write";
    public const string PaymentsRead = "payments.read";
    public const string PaymentsWrite = "payments.write";

    public static readonly IReadOnlyDictionary<string, string[]> Grants = new Dictionary<string, string[]>
    {
        [OrdersRead] = [Permissions.OrdersRead],
        [OrdersWrite] = [Permissions.OrdersCreate, Permissions.OrdersUpdate, Permissions.OrdersDelete, Permissions.OrdersApprove],
        [ProductsRead] = [Permissions.ProductsRead],
        [ProductsWrite] = [Permissions.ProductsCreate, Permissions.ProductsUpdate, Permissions.ProductsDelete, Permissions.ProductsPublish],
        [ReviewsRead] = [Permissions.ReviewsRead],
        [ReviewsWrite] = [Permissions.ReviewsWrite, Permissions.ReviewsModerate],
        [PaymentsRead] = [Permissions.PaymentsRead],
        [PaymentsWrite] = [Permissions.PaymentsProcess, Permissions.PaymentsRefund]
    };
}

/// <summary>Ресурсний сервер (API), яким є мікросервіс, — його audience у кожному з трьох Identity Provider'ів.</summary>
public sealed record ResourceServer(string Name, string IdentityServerAudience, string KeycloakClientId)
{
    public static readonly ResourceServer Orders = new("bookings-api", "orders_api", "orders-api");
    public static readonly ResourceServer Products = new("catalog-api", "products_api", "products-api");
    public static readonly ResourceServer Payments = new("payments-api", "payments_api", "payments-api");
    public static readonly ResourceServer Reviews = new("reviews-api", "reviews_api", "reviews-api");
    public static readonly ResourceServer Aggregator = new("aggregator", "aggregator_api", "aggregator");
    public static readonly ResourceServer Auth = new("auth-service", "auth_api", "auth-service");
}
