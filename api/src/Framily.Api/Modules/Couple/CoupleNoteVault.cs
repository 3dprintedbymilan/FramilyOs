using Microsoft.AspNetCore.DataProtection;

namespace Framily.Api.Modules.Couple;

public sealed class CoupleNoteVault(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector(CoupleRules.NoteProtectionPurpose);

    public string Seal(string text) => protector.Protect(text);

    public string? Open(string? sealedText)
    {
        if (sealedText is null)
        {
            return null;
        }

        try
        {
            return protector.Unprotect(sealedText);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
