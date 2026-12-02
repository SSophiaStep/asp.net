using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Api.Infrastructure;

public static class ControllerExtensions
{
    /// <summary>Явний виклик валідатора FluentValidation; null — дані коректні.</summary>
    public static async Task<ActionResult?> ValidateAsync<T>(this ControllerBase controller, IValidator<T> validator,
        T input, CancellationToken ct)
    {
        ValidationResult result = await validator.ValidateAsync(input, ct);
        if (result.IsValid) return null;

        foreach (var error in result.Errors)
            controller.ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        return controller.ValidationProblem(controller.ModelState);       // 400 ValidationProblemDetails
    }

    /// <summary>Метадані пагінації в заголовках (дублюють тіло — зручно для кешування й клієнтів).</summary>
    public static void AddPaginationHeaders<T>(this HttpResponse response, PagedResult<T> page)
    {
        response.Headers["X-Total-Count"] = page.TotalCount.ToString();
        response.Headers["X-Page"] = page.Page.ToString();
        response.Headers["X-Page-Size"] = page.PageSize.ToString();
        response.Headers["X-Total-Pages"] = page.TotalPages.ToString();
    }
}
