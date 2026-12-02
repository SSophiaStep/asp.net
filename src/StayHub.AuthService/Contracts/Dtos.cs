using System.ComponentModel.DataAnnotations;

namespace StayHub.AuthService.Contracts;

public sealed record RegisterRequest(
    [Required, StringLength(50, MinimumLength = 3), RegularExpression("^[a-zA-Z0-9._-]+$")] string UserName,
    [Required, EmailAddress] string Email,
    [Required] string Password,
    string? FirstName = null,
    string? LastName = null);

/// <summary>Login — за username або email.</summary>
public sealed record LoginRequest([Required] string Login, [Required] string Password);

/// <summary>Refresh token зазвичай береться з HttpOnly cookie; поле в тілі — для клієнтів без cookie (Postman, мобільні).</summary>
public sealed record RefreshTokenRequest(string? RefreshToken);

public sealed record VerifyEmailRequest([Required] string UserId, [Required] string Token);
public sealed record EmailRequest([Required, EmailAddress] string Email);
public sealed record ResetPasswordRequest([Required, EmailAddress] string Email, [Required] string Token, [Required] string NewPassword);
public sealed record ChangePasswordRequest([Required] string CurrentPassword, [Required] string NewPassword);
public sealed record UpdateUserRequest([StringLength(100)] string? FirstName, [StringLength(100)] string? LastName, [EmailAddress] string? Email);
public sealed record AssignRoleRequest([Required] string Role);

public sealed record AuthResponse(string AccessToken, string TokenType, DateTime ExpiresAt, int ExpiresIn, UserDto User);
public sealed record UserDto(string Id, string UserName, string? Email, bool EmailConfirmed, string? FirstName, string? LastName,
    DateTime CreatedAt, bool LockedOut, IReadOnlyList<string> Roles);
public sealed record RefreshTokenDto(Guid Id, DateTime CreatedAt, string? CreatedByIp, DateTime ExpiresAt, DateTime? RevokedAt,
    string? RevokedByIp, string? ReasonRevoked, bool IsActive, bool Rotated);
