using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace StayHub.Reviews.WebApi.Infrastructure;

/// <summary>
/// Показує в Swagger поле заголовка If-Match для операцій, що змінюють документ з перевіркою версії
/// (PUT, DELETE, publish/hide, close/reopen). Значення — версія з ETag у лапках, напр. "0".
/// </summary>
public sealed class IfMatchHeaderFilter : IOperationFilter
{
    private static readonly string[] VersionedActions = ["publish", "hide", "close", "reopen"];

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var method = context.ApiDescription.HttpMethod;
        var path = context.ApiDescription.RelativePath ?? "";
        var versioned = method is "PUT" or "DELETE" && !path.Contains("/comments/")
                        || VersionedActions.Any(a => path.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase));
        if (!versioned) return;

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = "If-Match",
            In = ParameterLocation.Header,
            Required = false,
            Description = "Версія документа з ETag (у лапках), напр. \"0\". Застаріла версія → 409 Conflict.",
            Schema = new OpenApiSchema { Type = "string" }
        });
    }
}
