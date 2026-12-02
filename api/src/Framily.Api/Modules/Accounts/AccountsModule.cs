using System.Net.Mail;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading.RateLimiting;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Framily.Api.Shared.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Accounts;

public sealed partial class AccountsModule : FramilyModule
{
    public const string AuthRateLimitPolicy = "auth";
    private static readonly string[] SupportedLocales = ["en", "nl"];
    private static readonly string[] SupportedThemes = ["system", "light", "dark"];

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex AvatarKeyId();

    public override string Name => "Accounts";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AccountsOptions>(configuration.GetSection("Accounts"));
        services.Configure<SmtpOptions>(configuration.GetSection("Email:Smtp"));
        services.AddScoped<InviteService>();
        services.AddSingleton<IAccountEmailSender>(provider =>
            provider.GetRequiredService<IOptions<SmtpOptions>>().Value.IsConfigured
                ? ActivatorUtilities.CreateInstance<SmtpAccountEmailSender>(provider)
                : ActivatorUtilities.CreateInstance<LoggingAccountEmailSender>(provider));

        services.AddIdentity<FramilyUser, IdentityRole<Guid>>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 10;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<FramilyDbContext>()
            .AddDefaultTokenProviders();

        services.AddOptions<IdentityOptions>().Configure<IOptions<AccountsOptions>, IOptions<SmtpOptions>>(
            (identity, accounts, smtp) =>
                identity.SignIn.RequireConfirmedEmail = accounts.Value.RequireConfirmedEmail ?? smtp.Value.IsConfigured);

        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "framily.auth";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromDays(14);
            options.SlidingExpiration = true;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        services.AddAuthorization();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AuthRateLimitPolicy, context =>
            {
                var limit = context.RequestServices.GetRequiredService<IOptions<AccountsOptions>>().Value.AuthRequestsPerMinute;
                var forwarded = context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim();
                var key = !string.IsNullOrWhiteSpace(forwarded) ? forwarded : context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
        });
    }

    public override void MapEndpoints(RouteGroupBuilder routes)
    {
        var anonymous = routes.MapGroup("").RequireRateLimiting(AuthRateLimitPolicy);
        anonymous.MapPost("/register", RegisterAsync);
        anonymous.MapPost("/login", LoginAsync);
        anonymous.MapPost("/email/confirm", ConfirmEmailAsync);
        anonymous.MapPost("/email/resend", ResendConfirmationAsync);
        anonymous.MapPost("/password/forgot", ForgotPasswordAsync);
        anonymous.MapPost("/password/reset", ResetPasswordAsync);

        var signedIn = routes.MapGroup("").RequireAuthorization();
        signedIn.MapPost("/logout", LogoutAsync);
        signedIn.MapGet("/me", GetProfileAsync);
        signedIn.MapPut("/me", UpdateProfileAsync);
        signedIn.MapDelete("/me", DeleteAccountAsync);
        signedIn.MapGet("/me/export", ExportAsync);
        signedIn.MapPost("/me/avatar/upload-url", CreateAvatarUploadAsync);
        signedIn.MapPut("/me/avatar", SetAvatarAsync);
        signedIn.MapPost("/invites", CreateInviteAsync);
        signedIn.MapGet("/invites", ListInvitesAsync);
        signedIn.MapDelete("/invites/{id:guid}", RevokeInviteAsync);
    }

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(detail, statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string DecodeToken(string token) => Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));

    private static bool TryDecodeToken(string? token, out string decoded)
    {
        decoded = "";
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            decoded = DecodeToken(token);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 254 && MailAddress.TryCreate(email, out var address) && address.Address == email;

    private static ProfileResponse ToProfile(FramilyUser user) => new(
        user.Id, user.Email ?? "", user.EmailConfirmed, user.DisplayName, user.Birthday,
        user.Locale, user.Theme, user.AvatarKey is not null, user.EmailNotifications, user.CreatedAt, user.ShareBirthday);

    private static async Task SendConfirmationAsync(
        FramilyUser user, UserManager<FramilyUser> users, IAccountEmailSender email, AccountsOptions settings, CancellationToken cancellationToken)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var link = $"{settings.WebBaseUrl.TrimEnd('/')}/confirm-email?userId={user.Id}&token={EncodeToken(token)}";
        await email.SendConfirmationAsync(user.Email!, user.Locale, link, cancellationToken);
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        UserManager<FramilyUser> users,
        InviteService invites,
        ISpaceInviteRegistration spaceInvites,
        FramilyDbContext db,
        IAccountEmailSender email,
        IOptions<AccountsOptions> accountsOptions,
        IAuditLog audit,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var settings = accountsOptions.Value;
        var displayName = request.DisplayName?.Trim() ?? "";
        if (!IsValidEmail(request.Email))
        {
            return Invalid("email", "Enter a valid email address.");
        }

        if (displayName.Length is < 1 or > 60)
        {
            return Invalid("displayName", "Display name must be 1 to 60 characters.");
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            return Invalid("password", "Password is required.");
        }

        var bootstrap = invites.IsBootstrapCode(request.InviteCode) == InviteCheck.Bootstrap;
        var spaceInvite = !bootstrap
            && !string.IsNullOrWhiteSpace(request.InviteCode)
            && !await invites.IsUsableAsync(request.InviteCode, cancellationToken)
            && await spaceInvites.IsUsableAsync(request.InviteCode, cancellationToken);
        var inviteRequired = !settings.IsOpen && !bootstrap && !spaceInvite;
        if (inviteRequired && !await invites.IsUsableAsync(request.InviteCode, cancellationToken))
        {
            return Invalid("inviteCode", "This invitation is invalid, expired or already used.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (inviteRequired && !await invites.TryConsumeAsync(request.InviteCode!, cancellationToken))
        {
            return Invalid("inviteCode", "This invitation is invalid, expired or already used.");
        }

        var locale = SupportedLocales.Contains(request.Locale) ? request.Locale! : "en";
        var user = new FramilyUser
        {
            Id = Guid.NewGuid(),
            UserName = request.Email,
            Email = request.Email,
            DisplayName = displayName,
            Locale = locale,
            CreatedAt = clock.GetUtcNow(),
        };
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            var errors = created.Errors
                .GroupBy(error => error.Code.Contains("Password", StringComparison.Ordinal) ? "password" : "email")
                .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray());
            return Results.ValidationProblem(errors);
        }

        Guid? joinedSpaceId = null;
        if (spaceInvite && (joinedSpaceId = await spaceInvites.TryJoinNewUserAsync(request.InviteCode!, user.Id, cancellationToken)) is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Invalid("inviteCode", "This invitation is invalid, expired or already used.");
        }

        await transaction.CommitAsync(cancellationToken);
        await SendConfirmationAsync(user, users, email, settings, cancellationToken);
        await audit.RecordAsync(new AuditRecord("account.registered", ActorUserId: user.Id, TargetType: "User", TargetId: user.Id.ToString()), cancellationToken);
        return Results.Created($"/api/accounts/me", new { user.Id, SpaceId = joinedSpaceId });
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request, SignInManager<FramilyUser> signIn, UserManager<FramilyUser> users, IAuditLog audit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return Problem(StatusCodes.Status401Unauthorized, "invalid_credentials", "Email or password is incorrect.");
        }

        var result = await signIn.PasswordSignInAsync(request.Email, request.Password, isPersistent: true, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            var user = await users.FindByEmailAsync(request.Email);
            await audit.RecordAsync(new AuditRecord("account.login", ActorUserId: user?.Id, TargetType: "User", TargetId: user?.Id.ToString()), cancellationToken);
            return Results.NoContent();
        }

        if (result.IsLockedOut)
        {
            return Problem(StatusCodes.Status423Locked, "locked_out", "Too many failed attempts. Try again in 15 minutes.");
        }

        if (result.IsNotAllowed)
        {
            return Problem(StatusCodes.Status403Forbidden, "email_not_confirmed", "Confirm your email address before signing in.");
        }

        return Problem(StatusCodes.Status401Unauthorized, "invalid_credentials", "Email or password is incorrect.");
    }

    private static async Task<IResult> LogoutAsync(SignInManager<FramilyUser> signIn)
    {
        await signIn.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> ConfirmEmailAsync(ConfirmEmailRequest request, UserManager<FramilyUser> users)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is null || !TryDecodeToken(request.Token, out var token))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_token", "This confirmation link is invalid or expired.");
        }

        var result = await users.ConfirmEmailAsync(user, token);
        return result.Succeeded
            ? Results.NoContent()
            : Problem(StatusCodes.Status400BadRequest, "invalid_token", "This confirmation link is invalid or expired.");
    }

    private static async Task<IResult> ResendConfirmationAsync(
        EmailRequest request, UserManager<FramilyUser> users, IAccountEmailSender email, IOptions<AccountsOptions> options, CancellationToken cancellationToken)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email);
        if (user is not null && !user.EmailConfirmed)
        {
            await SendConfirmationAsync(user, users, email, options.Value, cancellationToken);
        }

        return Results.Accepted();
    }

    private static async Task<IResult> ForgotPasswordAsync(
        EmailRequest request, UserManager<FramilyUser> users, IAccountEmailSender email, IOptions<AccountsOptions> options, CancellationToken cancellationToken)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email);
        if (user is not null)
        {
            var token = await users.GeneratePasswordResetTokenAsync(user);
            var link = $"{options.Value.WebBaseUrl.TrimEnd('/')}/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={EncodeToken(token)}";
            await email.SendPasswordResetAsync(user.Email!, user.Locale, link, cancellationToken);
        }

        return Results.Accepted();
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetPasswordRequest request, UserManager<FramilyUser> users, IAuditLog audit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.NewPassword))
        {
            return Invalid("newPassword", "Password is required.");
        }

        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email);
        if (user is null || !TryDecodeToken(request.Token, out var token))
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_token", "This reset link is invalid or expired.");
        }

        var result = await users.ResetPasswordAsync(user, token, request.NewPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(error => error.Code == "InvalidToken"))
            {
                return Problem(StatusCodes.Status400BadRequest, "invalid_token", "This reset link is invalid or expired.");
            }

            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["newPassword"] = result.Errors.Select(error => error.Description).ToArray(),
            });
        }

        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await users.UpdateAsync(user);
        }

        await audit.RecordAsync(new AuditRecord("account.password_reset", ActorUserId: user.Id, TargetType: "User", TargetId: user.Id.ToString()), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetProfileAsync(HttpContext http, UserManager<FramilyUser> users)
    {
        var user = await users.GetUserAsync(http.User);
        return user is null ? Results.Unauthorized() : Results.Ok(ToProfile(user));
    }

    private static async Task<IResult> UpdateProfileAsync(UpdateProfileRequest request, HttpContext http, UserManager<FramilyUser> users, FramilyDbContext db, TimeProvider clock)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var displayName = request.DisplayName?.Trim() ?? user.DisplayName;
        if (displayName.Length is < 1 or > 60)
        {
            return Invalid("displayName", "Display name must be 1 to 60 characters.");
        }

        if (request.Locale is not null && !SupportedLocales.Contains(request.Locale))
        {
            return Invalid("locale", "Language is not supported.");
        }

        if (request.Theme is not null && !SupportedThemes.Contains(request.Theme))
        {
            return Invalid("theme", "Theme is not supported.");
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (request.Birthday is { } birthday && (birthday > today || birthday < today.AddYears(-120)))
        {
            return Invalid("birthday", "Birthday is not a valid date.");
        }

        user.DisplayName = displayName;
        user.Birthday = request.Birthday;
        user.Locale = request.Locale ?? user.Locale;
        user.Theme = request.Theme ?? user.Theme;
        user.EmailNotifications = request.EmailNotifications ?? user.EmailNotifications;
        user.ShareBirthday = request.ShareBirthday ?? user.ShareBirthday;
        await users.UpdateAsync(user);
        if (request.EmailNotifications is { } emailNotifications)
        {
            await Framily.Api.Shared.Notifications.NotificationPreferenceStore.ApplyEmailFlagAsync(db, user.Id, emailNotifications, clock.GetUtcNow(), http.RequestAborted);
        }

        return Results.Ok(ToProfile(user));
    }

    private static async Task<IResult> CreateAvatarUploadAsync(
        AvatarUploadRequest request, HttpContext http, UserManager<FramilyUser> users, IMediaStorage storage, IOptions<StorageOptions> storageOptions)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        const long maxAvatarBytes = 5 * 1024 * 1024;
        string[] imageTypes = ["image/jpeg", "image/png", "image/webp"];
        if (request.ContentType is null || !imageTypes.Contains(request.ContentType))
        {
            return Invalid("contentType", "Avatar must be a JPEG, PNG or WebP image.");
        }

        if (request.SizeBytes is <= 0 or > maxAvatarBytes)
        {
            return Invalid("sizeBytes", "Avatar must be between 1 byte and 5 MB.");
        }

        var key = $"avatars/{user.Id}/{Guid.NewGuid():N}";
        var upload = storage.CreateUploadUrl(key, request.ContentType, request.SizeBytes, TimeSpan.FromMinutes(10));
        return Results.Ok(new { upload.Url, upload.Key, upload.ExpiresAt, upload.Headers });
    }

    private static async Task<IResult> SetAvatarAsync(SetAvatarRequest request, HttpContext http, UserManager<FramilyUser> users, IMediaStorage storage, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var prefix = $"avatars/{user.Id}/";
        if (request.Key is null || !request.Key.StartsWith(prefix, StringComparison.Ordinal) || !AvatarKeyId().IsMatch(request.Key[prefix.Length..]))
        {
            return Invalid("key", "Avatar key is not valid.");
        }

        if (!await storage.ExistsAsync(request.Key, cancellationToken))
        {
            return Invalid("key", "The avatar was not uploaded.");
        }

        var previous = user.AvatarKey;
        user.AvatarKey = request.Key;
        await users.UpdateAsync(user);
        if (previous is not null)
        {
            await storage.DeleteAsync(previous, cancellationToken);
        }

        return Results.Ok(ToProfile(user));
    }

    private static async Task<IResult> CreateInviteAsync(
        CreateInviteRequest request, HttpContext http, UserManager<FramilyUser> users, InviteService invites, IOptions<AccountsOptions> options, IAuditLog audit, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var invite = await invites.CreateAsync(user.Id, request.MaxUses ?? 1, cancellationToken);
        if (invite is null)
        {
            return Problem(StatusCodes.Status409Conflict, "too_many_invites", "You have too many active invitations. Revoke one first.");
        }

        await audit.RecordAsync(new AuditRecord("invite.created", ActorUserId: user.Id, TargetType: "RegistrationInvite", TargetId: invite.Id.ToString()), cancellationToken);
        var link = $"{options.Value.WebBaseUrl.TrimEnd('/')}/register?invite={Uri.EscapeDataString(invite.Code)}";
        return Results.Created($"/api/accounts/invites/{invite.Id}", new { invite.Id, invite.Code, Link = link, invite.ExpiresAt, invite.MaxUses });
    }

    private static async Task<IResult> ListInvitesAsync(HttpContext http, UserManager<FramilyUser> users, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var invites = await db.RegistrationInvites
            .Where(invite => invite.CreatedByUserId == user.Id)
            .OrderByDescending(invite => invite.CreatedAt)
            .Take(50)
            .Select(invite => new InviteSummary(invite.Id, invite.ExpiresAt, invite.MaxUses, invite.UsedCount, invite.RevokedAt != null))
            .ToListAsync(cancellationToken);
        return Results.Ok(invites);
    }

    private static async Task<IResult> RevokeInviteAsync(Guid id, HttpContext http, UserManager<FramilyUser> users, InviteService invites, IAuditLog audit, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        if (!await invites.RevokeAsync(user.Id, id, cancellationToken))
        {
            return Results.NotFound();
        }

        await audit.RecordAsync(new AuditRecord("invite.revoked", ActorUserId: user.Id, TargetType: "RegistrationInvite", TargetId: id.ToString()), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ExportAsync(
        HttpContext http, UserManager<FramilyUser> users, FramilyDbContext db, IEnumerable<IPersonalDataSource> sources, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var invites = await db.RegistrationInvites
            .Where(invite => invite.CreatedByUserId == user.Id)
            .Select(invite => new InviteSummary(invite.Id, invite.ExpiresAt, invite.MaxUses, invite.UsedCount, invite.RevokedAt != null))
            .ToListAsync(cancellationToken);

        var modules = new Dictionary<string, object?>();
        foreach (var source in sources)
        {
            modules[source.Name] = await source.ExportAsync(user.Id, cancellationToken);
        }

        var export = new
        {
            ExportedAt = DateTimeOffset.UtcNow,
            Profile = ToProfile(user),
            Invitations = invites,
            Modules = modules,
        };
        http.Response.Headers.ContentDisposition = "attachment; filename=\"framily-export.json\"";
        return Results.Json(export);
    }

    private static async Task<IResult> DeleteAccountAsync(
        [Microsoft.AspNetCore.Mvc.FromBody] DeleteAccountRequest request,
        HttpContext http,
        UserManager<FramilyUser> users,
        SignInManager<FramilyUser> signIn,
        FramilyDbContext db,
        IEnumerable<IPersonalDataSource> sources,
        IMediaStorage storage,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        if (string.IsNullOrEmpty(request.Password) || !await users.CheckPasswordAsync(user, request.Password))
        {
            return Problem(StatusCodes.Status403Forbidden, "invalid_password", "Password is incorrect.");
        }

        foreach (var source in sources)
        {
            await source.DeleteAsync(user.Id, cancellationToken);
        }

        if (user.AvatarKey is not null)
        {
            await storage.DeleteAsync(user.AvatarKey, cancellationToken);
        }

        await db.RegistrationInvites.Where(invite => invite.CreatedByUserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        var deleted = await users.DeleteAsync(user);
        if (!deleted.Succeeded)
        {
            return Problem(StatusCodes.Status500InternalServerError, "delete_failed", "The account could not be deleted.");
        }

        await audit.RecordAsync(new AuditRecord("account.deleted", ActorUserId: user.Id, TargetType: "User", TargetId: user.Id.ToString()), cancellationToken);
        await signIn.SignOutAsync();
        return Results.NoContent();
    }
}
