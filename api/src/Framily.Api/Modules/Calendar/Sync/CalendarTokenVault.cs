using System.Security.Cryptography;
using Framily.Api.Shared.Persistence;
using Microsoft.AspNetCore.DataProtection;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class CalendarTokenVault(IDataProtectionProvider protection, FramilyDbContext db, TimeProvider clock)
{
    private readonly IDataProtector protector = protection.CreateProtector("Framily.CalendarSync.Tokens.v1");

    public string Protect(string value) => protector.Protect(value);

    public string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public async Task<string> AccessTokenAsync(CalendarConnection connection, ICalendarProvider provider, CancellationToken cancellationToken)
    {
        if (provider.UsesStoredSecret)
        {
            return Unprotect(connection.RefreshTokenProtected)
                ?? throw new ProviderException(ProviderFailureKind.Unauthorized, "The stored sign-in cannot be read.");
        }

        var now = clock.GetUtcNow();
        if (connection.AccessTokenExpiresAt > now.AddMinutes(2) && Unprotect(connection.AccessTokenProtected) is { } cached)
        {
            return cached;
        }

        var refresh = Unprotect(connection.RefreshTokenProtected)
            ?? throw new ProviderException(ProviderFailureKind.Unauthorized, "The stored sign-in cannot be read.");
        var tokens = await provider.RefreshAsync(refresh, cancellationToken);
        connection.AccessTokenProtected = Protect(tokens.AccessToken);
        connection.AccessTokenExpiresAt = tokens.ExpiresAt;
        if (tokens.RefreshToken is { } rotated && rotated != refresh)
        {
            connection.RefreshTokenProtected = Protect(rotated);
        }

        await db.SaveChangesAsync(cancellationToken);
        return tokens.AccessToken;
    }
}
