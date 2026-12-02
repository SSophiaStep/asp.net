namespace StayHub.Keycloak.Infra;

/// <summary>Resource Server (мікросервіс) і повний набір його scopes (permissions) — таблиця 6.</summary>
public sealed record ResourceServerSpec(string ClientId, string Resource, string Description, string[] Scopes);

/// <summary>Матриця ролей (таблиця 7) — джерело істини для realm-ролей і permission policies.</summary>
public static class Matrix
{
    public static readonly ResourceServerSpec Orders = new("orders-api", "orders", "Bookings service (StayHub bookings-api)",
        ["orders:read", "orders:create", "orders:update", "orders:delete", "orders:approve"]);
    public static readonly ResourceServerSpec Products = new("products-api", "products", "Hotel catalog (StayHub catalog-api)",
        ["products:read", "products:create", "products:update", "products:delete", "products:publish"]);
    public static readonly ResourceServerSpec Payments = new("payments-api", "payments", "Payments (StayHub payments-api)",
        ["payments:read", "payments:process", "payments:refund"]);
    public static readonly ResourceServerSpec Reviews = new("reviews-api", "reviews", "Reviews (StayHub reviews-api)",
        ["reviews:read", "reviews:write", "reviews:moderate"]);

    public static readonly ResourceServerSpec[] ResourceServers = [Orders, Products, Payments, Reviews];

    public static readonly string[] Roles = ["admin", "manager", "user", "guest"];

    /// <summary>
    /// роль → (resource server → scopes). payments-api свідомо НЕ видає permissions ролям manager / user / guest:
    /// платежі — найчутливіший ресурс, доступ лише admin.
    /// </summary>
    public static readonly Dictionary<string, Dictionary<ResourceServerSpec, string[]>> Grants = new()
    {
        ["admin"] = ResourceServers.ToDictionary(rs => rs, rs => rs.Scopes),
        ["manager"] = new()
        {
            [Orders] = ["orders:read", "orders:update", "orders:approve"],
            [Products] = ["products:read", "products:update", "products:publish"],
            [Reviews] = ["reviews:read", "reviews:write", "reviews:moderate"]
        },
        ["user"] = new()
        {
            [Orders] = ["orders:read", "orders:create"],
            [Products] = ["products:read"],
            [Reviews] = ["reviews:read", "reviews:write"]
        },
        ["guest"] = new()
        {
            [Products] = ["products:read"],
            [Reviews] = ["reviews:read"]
        }
    };

    /// <summary>Тестовий користувач для кожної ролі.</summary>
    public static readonly (string UserName, string FirstName, string LastName, string Role)[] Users =
    [
        ("alice.admin", "Alice", "Admin", "admin"),
        ("john.manager", "John", "Manager", "manager"),
        ("bob.user", "Bob", "User", "user"),
        ("gina.guest", "Gina", "Guest", "guest")
    ];
}
