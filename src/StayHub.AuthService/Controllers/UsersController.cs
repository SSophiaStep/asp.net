using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StayHub.AuthService.Contracts;
using StayHub.AuthService.Data;
using StayHub.AuthService.Services;

namespace StayHub.AuthService.Controllers;

/// <summary>Керування користувачами: admin-endpoints — [Authorize(Roles = "Admin")]; owner-endpoints — userId з токена == {id} або Admin.</summary>
[ApiController]
[Authorize]
[Route("users")]
[Produces("application/json")]
public sealed class UsersController(
    UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles, ApplicationDbContext db) : ControllerBase
{
    /// <summary>Список користувачів (Admin).</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpGet]
    [ProducesResponseType<IEnumerable<UserDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = users.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(u => u.UserName!.Contains(search) || u.Email!.Contains(search));
        var total = await query.CountAsync();
        var list = await query.OrderBy(u => u.UserName).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var items = new List<UserDto>();
        foreach (var u in list) items.Add(await ToDtoAsync(users, u));
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(new { items, page, pageSize, total });
    }

    /// <summary>Дані користувача (Owner або Admin).</summary>
    [HttpGet("{id}")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string id)
    {
        if (!IsOwnerOrAdmin(id)) return Forbidden();
        var user = await users.FindByIdAsync(id);
        return user is null ? NotFoundProblem(id) : Ok(await ToDtoAsync(users, user));
    }

    /// <summary>Оновити профіль (Owner або Admin). Зміна email скидає підтвердження й надсилає новий лист не робиться — email змінює лише Admin.</summary>
    [HttpPut("{id}")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Update(string id, UpdateUserRequest request)
    {
        if (!IsOwnerOrAdmin(id)) return Forbidden();
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFoundProblem(id);

        user.FirstName = request.FirstName ?? user.FirstName;
        user.LastName = request.LastName ?? user.LastName;
        if (request.Email is not null && request.Email != user.Email)
        {
            if (!User.IsInRole(Roles.Admin)) return Problem(statusCode: 403, title: "Only Admin can change email");
            user.Email = request.Email;
            user.UserName ??= request.Email;
        }
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) ModelState.AddModelError(e.Code, e.Description);
            return ValidationProblem(ModelState);
        }
        return Ok(await ToDtoAsync(users, user));
    }

    /// <summary>Видалити користувача (Admin). Refresh tokens видаляються каскадно.</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(string id)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFoundProblem(id);
        if (user.Id == CurrentUserId) return Problem(statusCode: 400, title: "Admin cannot delete own account");
        await users.DeleteAsync(user);
        return NoContent();
    }

    /// <summary>Історія refresh tokens (Owner або Admin) — без самих значень токенів.</summary>
    [HttpGet("{id}/refresh-tokens")]
    [ProducesResponseType<IEnumerable<RefreshTokenDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshTokens(string id)
    {
        if (!IsOwnerOrAdmin(id)) return Forbidden();
        if (await users.FindByIdAsync(id) is null) return NotFoundProblem(id);
        var list = await db.RefreshTokens.AsNoTracking().Where(t => t.UserId == id).OrderByDescending(t => t.CreatedAt).ToListAsync();
        return Ok(list.Select(t => new RefreshTokenDto(t.Id, t.CreatedAt, t.CreatedByIp, t.ExpiresAt, t.RevokedAt, t.RevokedByIp,
            t.ReasonRevoked, t.IsActive, t.ReplacedByTokenHash is not null)));
    }

    /// <summary>Ролі користувача (Authenticated).</summary>
    [HttpGet("{id}/roles")]
    [ProducesResponseType<IEnumerable<string>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRoles(string id)
    {
        var user = await users.FindByIdAsync(id);
        return user is null ? NotFoundProblem(id) : Ok(await users.GetRolesAsync(user));
    }

    /// <summary>Призначити роль (Admin). Нова роль потрапить у наступний access token.</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpPost("{id}/roles")]
    [ProducesResponseType<IEnumerable<string>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AddRole(string id, AssignRoleRequest request)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFoundProblem(id);
        if (!await roles.RoleExistsAsync(request.Role)) return Problem(statusCode: 400, title: $"Role '{request.Role}' does not exist");
        if (!await users.IsInRoleAsync(user, request.Role)) await users.AddToRoleAsync(user, request.Role);
        return Ok(await users.GetRolesAsync(user));
    }

    /// <summary>Видалити роль (Admin).</summary>
    [Authorize(Roles = Roles.Admin)]
    [HttpDelete("{id}/roles/{role}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveRole(string id, string role)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFoundProblem(id);
        if (!await users.IsInRoleAsync(user, role)) return Problem(statusCode: 404, title: $"User has no role '{role}'");
        if (role == Roles.Admin && user.Id == CurrentUserId) return Problem(statusCode: 400, title: "Admin cannot remove own Admin role");
        await users.RemoveFromRoleAsync(user, role);
        return NoContent();
    }

    // ------------------------------------------------------------------
    private string? CurrentUserId => User.FindFirstValue("sub");
    private bool IsOwnerOrAdmin(string id) => id == CurrentUserId || User.IsInRole(Roles.Admin);
    private ObjectResult Forbidden() => Problem(statusCode: 403, title: "Forbidden", detail: "Only the owner or Admin can access this resource.");
    private ObjectResult NotFoundProblem(string id) => Problem(statusCode: 404, title: "User not found", detail: $"User '{id}' does not exist.");

    internal static async Task<UserDto> ToDtoAsync(UserManager<ApplicationUser> users, ApplicationUser u) =>
        new(u.Id, u.UserName!, u.Email, u.EmailConfirmed, u.FirstName, u.LastName, u.CreatedAt,
            u.LockoutEnd is { } end && end > DateTimeOffset.UtcNow, (await users.GetRolesAsync(u)).ToList());
}
