namespace Framily.Api.Modules.Accounts;

public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName, string? InviteCode, string? Locale);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record ConfirmEmailRequest(Guid UserId, string? Token);

public sealed record EmailRequest(string? Email);

public sealed record ResetPasswordRequest(string? Email, string? Token, string? NewPassword);

public sealed record UpdateProfileRequest(string? DisplayName, DateOnly? Birthday, string? Locale, string? Theme, bool? EmailNotifications = null, bool? ShareBirthday = null);

public sealed record DeleteAccountRequest(string? Password);

public sealed record CreateInviteRequest(int? MaxUses);

public sealed record AvatarUploadRequest(string? ContentType, long SizeBytes);

public sealed record SetAvatarRequest(string? Key);

public sealed record ProfileResponse(
    Guid Id,
    string Email,
    bool EmailConfirmed,
    string DisplayName,
    DateOnly? Birthday,
    string Locale,
    string Theme,
    bool HasAvatar,
    bool EmailNotifications,
    DateTimeOffset CreatedAt,
    bool ShareBirthday);

public sealed record InviteSummary(Guid Id, DateTimeOffset ExpiresAt, int MaxUses, int UsedCount, bool Revoked);
