using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using StayHub.AuthService.Contracts;
using StayHub.AuthService.Data;
using StayHub.AuthService.Services;
using StayHub.Security;

namespace StayHub.AuthService.Controllers;

/// <summary>Автентифікація: реєстрація, login, refresh rotation, revoke, logout, email verification, скидання / зміна пароля.</summary>
[ApiController]
[Route("auth")]
[Produces("application/json")]
public sealed class AuthController(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    TokenService tokens,
    IEmailSender email,
    ILogger<AuthController> logger) : ControllerBase
{
    public const string RefreshCookie = "stayhub_refresh";

    /// <summary>Реєстрація: роль User, лист із токеном підтвердження email. Login доступний лише після підтвердження.</summary>
    [HttpPost("register")]
    [ProducesResponseType<UserDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        var user = new ApplicationUser { UserName = request.UserName, Email = request.Email, FirstName = request.FirstName, LastName = request.LastName };
        var result = await users.CreateAsync(user, request.Password);
        if (!result.Succeeded) return IdentityProblem(result);

        await users.AddToRoleAsync(user, Roles.User);
        await SendVerificationAsync(user);
        logger.LogInformation("User {UserId} ({UserName}) registered", user.Id, user.UserName);
        return Created($"/users/{user.Id}", await ToDtoAsync(user));
    }

    /// <summary>Login (username або email): access token у тілі, refresh token — у HttpOnly cookie.</summary>
    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status423Locked)]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = request.Login.Contains('@') ? await users.FindByEmailAsync(request.Login) : await users.FindByNameAsync(request.Login);
        if (user is null) return Problem(statusCode: 401, title: "Invalid credentials");

        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return Problem(statusCode: 423, title: "Account locked", detail: "Too many failed attempts. Try again later.");
        if (result.IsNotAllowed)                                            // SignIn.RequireConfirmedEmail
            return Problem(statusCode: 403, title: "Email not confirmed", detail: "Confirm your email (POST /auth/verify-email) before login.");
        if (!result.Succeeded) return Problem(statusCode: 401, title: "Invalid credentials");

        logger.LogInformation("User {UserId} logged in", user.Id);
        return Ok(await IssueTokensAsync(user));
    }

    /// <summary>Нова пара токенів за refresh token (cookie або тіло). Старий refresh відкликається (rotation).</summary>
    [HttpPost("refresh-token")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RefreshToken(RefreshTokenRequest? request)
    {
        var token = request?.RefreshToken ?? Request.Cookies[RefreshCookie];
        if (string.IsNullOrEmpty(token)) return Problem(statusCode: 401, title: "Refresh token is missing");

        var rotated = await tokens.RotateAsync(token, ClientIp);
        if (rotated is null)
        {
            Response.Cookies.Delete(RefreshCookie, CookieOptions(DateTime.UnixEpoch));
            return Problem(statusCode: 401, title: "Invalid refresh token", detail: "Token is expired, revoked or unknown.");
        }
        var (user, access, refresh) = rotated.Value;
        SetRefreshCookie(refresh);
        return Ok(new AuthResponse(access.Token, "Bearer", access.ExpiresAt, ExpiresIn(access), await ToDtoAsync(user)));
    }

    /// <summary>Відкликати refresh token (свій; адміністратор — будь-який).</summary>
    [Authorize]
    [HttpPost("revoke-token")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RevokeToken(RefreshTokenRequest? request)
    {
        var token = request?.RefreshToken ?? Request.Cookies[RefreshCookie];
        if (string.IsNullOrEmpty(token)) return Problem(statusCode: 400, title: "Refresh token is required");

        var stored = await tokens.FindAsync(token);
        if (stored is null) return Problem(statusCode: 404, title: "Refresh token not found");
        if (stored.UserId != CurrentUserId && !User.IsInRole(Roles.Admin)) return Problem(statusCode: 403, title: "Not your token");
        if (!await tokens.RevokeAsync(stored, ClientIp, "Revoked by user"))
            return Problem(statusCode: 400, title: "Token is already inactive");

        if (Request.Cookies[RefreshCookie] == token) Response.Cookies.Delete(RefreshCookie, CookieOptions(DateTime.UnixEpoch));
        return NoContent();
    }

    /// <summary>Logout: відкликає поточний refresh token (з cookie) і видаляє cookie. allDevices=true — усі сесії.</summary>
    [Authorize]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout([FromQuery] bool allDevices = false)
    {
        if (allDevices)
            await tokens.RevokeAllAsync(CurrentUserId!, ClientIp, "Logout (all devices)");
        else if (Request.Cookies[RefreshCookie] is { } token && await tokens.FindAsync(token) is { } stored && stored.UserId == CurrentUserId)
            await tokens.RevokeAsync(stored, ClientIp, "Logout");

        Response.Cookies.Delete(RefreshCookie, CookieOptions(DateTime.UnixEpoch));
        logger.LogInformation("User {UserId} logged out (allDevices={All})", CurrentUserId, allDevices);
        return NoContent();
    }

    /// <summary>Підтвердити email за токеном із листа (UserManager.ConfirmEmailAsync).</summary>
    [HttpPost("verify-email")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request)
    {
        var user = await users.FindByIdAsync(request.UserId);
        if (user is null) return Problem(statusCode: 400, title: "Invalid verification token");
        if (user.EmailConfirmed) return Ok(new { message = "Email is already confirmed" });

        var result = await users.ConfirmEmailAsync(user, Decode(request.Token));
        if (!result.Succeeded) return Problem(statusCode: 400, title: "Invalid or expired verification token");
        logger.LogInformation("User {UserId} confirmed email", user.Id);
        return Ok(new { message = "Email confirmed. You can log in now." });
    }

    /// <summary>Посилання з листа (GET) — те саме, що POST /auth/verify-email.</summary>
    [HttpGet("verify-email")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public Task<IActionResult> VerifyEmailLink([FromQuery] string userId, [FromQuery] string token) => VerifyEmail(new VerifyEmailRequest(userId, token));

    /// <summary>Повторно надіслати лист підтвердження. Завжди 202 — не розкриває, чи існує email.</summary>
    [HttpPost("resend-verification")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResendVerification(EmailRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: false }) await SendVerificationAsync(user);
        return Accepted(new { message = "If the account exists and is not confirmed, a verification email has been sent." });
    }

    /// <summary>Запит на скидання пароля: лист з одноразовим токеном (GeneratePasswordResetTokenAsync). Завжди 202.</summary>
    [HttpPost("forgot-password")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(EmailRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is not null)
        {
            var token = Encode(await users.GeneratePasswordResetTokenAsync(user));
            var link = $"{Request.Scheme}://{Request.Host}/auth/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={token}";
            await email.SendAsync(user.Email!, "StayHub: password reset",
                $"Use this token to reset your password (valid 3 hours, single use): {token}", link);
        }
        return Accepted(new { message = "If the account exists, a password reset email has been sent." });
    }

    /// <summary>Скинути пароль за токеном. Токен одноразовий (змінюється security stamp); усі refresh tokens відкликаються.</summary>
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null) return Problem(statusCode: 400, title: "Invalid or expired reset token");

        var result = await users.ResetPasswordAsync(user, Decode(request.Token), request.NewPassword);
        if (!result.Succeeded)
            return result.Errors.Any(e => e.Code == "InvalidToken")
                ? Problem(statusCode: 400, title: "Invalid or expired reset token")
                : IdentityProblem(result);

        var revoked = await tokens.RevokeAllAsync(user.Id, ClientIp, "Password reset");
        await users.ResetAccessFailedCountAsync(user);
        logger.LogInformation("User {UserId} reset password; {Count} refresh tokens revoked", user.Id, revoked);
        return Ok(new { message = "Password has been reset. Log in with the new password.", revokedRefreshTokens = revoked });
    }

    /// <summary>Змінити пароль (поточний + новий). Інші сесії (refresh tokens) відкликаються.</summary>
    [Authorize]
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        var user = await users.FindByIdAsync(CurrentUserId!);
        if (user is null) return Problem(statusCode: 401, title: "User not found");

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) return IdentityProblem(result);

        var revoked = await tokens.RevokeAllAsync(user.Id, ClientIp, "Password changed");
        Response.Cookies.Delete(RefreshCookie, CookieOptions(DateTime.UnixEpoch));
        return Ok(new { message = "Password changed. Log in again on other devices.", revokedRefreshTokens = revoked });
    }

    /// <summary>Поточний користувач (claims з токена).</summary>
    [Authorize]
    [HttpGet("me")]
    public IActionResult Me() => Ok(new
    {
        userId = CurrentUserId,
        username = User.FindFirstValue("username"),
        email = User.FindFirstValue("email"),
        roles = User.FindAll("role").Select(c => c.Value),
        permissions = PermissionAuthorizationHandler.GetPermissions(User).Order()
    });

    // ------------------------------------------------------------------
    private string? CurrentUserId => User.FindFirstValue("sub");
    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private async Task<AuthResponse> IssueTokensAsync(ApplicationUser user)
    {
        var access = await tokens.CreateAccessTokenAsync(user);
        var refresh = await tokens.CreateRefreshTokenAsync(user, ClientIp);
        SetRefreshCookie(refresh);
        return new AuthResponse(access.Token, "Bearer", access.ExpiresAt, ExpiresIn(access), await ToDtoAsync(user));
    }

    private int ExpiresIn(AccessToken access) => (int)Math.Round((access.ExpiresAt - DateTime.UtcNow).TotalSeconds);

    private void SetRefreshCookie(IssuedRefreshToken refresh) =>
        Response.Cookies.Append(RefreshCookie, refresh.Token, CookieOptions(refresh.ExpiresAt));

    /// <summary>HttpOnly (недоступний JS → захист від XSS), SameSite=Strict (CSRF), Path=/auth — cookie йде лише на auth-endpoints.</summary>
    private CookieOptions CookieOptions(DateTime expires) => new()
    {
        HttpOnly = true,
        Secure = Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/auth",
        Expires = expires
    };

    private async Task SendVerificationAsync(ApplicationUser user)
    {
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        var link = $"{Request.Scheme}://{Request.Host}/auth/verify-email?userId={user.Id}&token={token}";
        await email.SendAsync(user.Email!, "StayHub: confirm your email",
            $"POST /auth/verify-email {{ \"userId\": \"{user.Id}\", \"token\": \"{token}\" }}", link);
    }

    private async Task<UserDto> ToDtoAsync(ApplicationUser u) => await UsersController.ToDtoAsync(users, u);

    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string Decode(string token)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)); }
        catch (FormatException) { return token; }
    }

    private IActionResult IdentityProblem(IdentityResult result)
    {
        foreach (var error in result.Errors) ModelState.AddModelError(error.Code, error.Description);
        return ValidationProblem(ModelState);
    }
}
