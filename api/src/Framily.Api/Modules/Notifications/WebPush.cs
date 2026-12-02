using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Calendar.Sync;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Notifications;

public sealed class VapidOptions
{
    public string? PublicKey { get; set; }
    public string? PrivateKey { get; set; }
    public string? Subject { get; set; }
}

public sealed class PushOptions
{
    private bool? available;

    public VapidOptions Vapid { get; set; } = new();

    public bool IsAvailable
    {
        get
        {
            if (available is null)
            {
                using var credentials = VapidCredentials.TryCreate(Vapid);
                available = credentials is not null;
            }

            return available.Value;
        }
    }
}

public static class Base64UrlText
{
    public static byte[]? TryDecode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return Base64Url.DecodeFromChars(value.Trim().TrimEnd('='));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string Encode(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);
}

public sealed class VapidCredentials : IDisposable
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    private readonly ECDsa key;

    private VapidCredentials(ECDsa key, string publicKey, string subject)
    {
        this.key = key;
        PublicKey = publicKey;
        Subject = subject;
    }

    public string PublicKey { get; }

    public string Subject { get; }

    public static VapidCredentials? TryCreate(VapidOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.PublicKey) || string.IsNullOrWhiteSpace(options.PrivateKey) || string.IsNullOrWhiteSpace(options.Subject))
        {
            return null;
        }

        var subject = options.Subject.Trim();
        if (!subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !subject.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var publicKey = Base64UrlText.TryDecode(options.PublicKey);
        var privateKey = Base64UrlText.TryDecode(options.PrivateKey);
        if (publicKey is not { Length: 65 } || publicKey[0] != 0x04 || privateKey is null || privateKey.Length is 0 or > 32)
        {
            return null;
        }

        var scalar = new byte[32];
        privateKey.CopyTo(scalar, 32 - privateKey.Length);
        try
        {
            var key = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = scalar,
                Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
            });
            return new VapidCredentials(key, Base64UrlText.Encode(publicKey), subject);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public string CreateAuthorization(Uri endpoint, DateTimeOffset now)
    {
        var header = Base64UrlText.Encode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));
        var claims = Base64UrlText.Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            aud = endpoint.GetLeftPart(UriPartial.Authority),
            exp = now.Add(TokenLifetime).ToUnixTimeSeconds(),
            sub = Subject,
        }));
        var signingInput = $"{header}.{claims}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={signingInput}.{Base64UrlText.Encode(signature)}, k={PublicKey}";
    }

    public void Dispose() => key.Dispose();
}

public static class WebPushCrypto
{
    public const int MaxPayloadBytes = 2048;
    private const int RecordSize = 4096;

    public static bool IsValidKeys(string? p256dh, string? auth)
    {
        var publicKey = Base64UrlText.TryDecode(p256dh);
        var secret = Base64UrlText.TryDecode(auth);
        if (publicKey is not { Length: 65 } || publicKey[0] != 0x04 || secret is not { Length: 16 })
        {
            return false;
        }

        try
        {
            using var peer = ECDiffieHellman.Create(PeerParameters(publicKey));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static byte[] Encrypt(byte[] plaintext, byte[] userPublicKey, byte[] authSecret)
    {
        if (plaintext.Length > MaxPayloadBytes)
        {
            throw new ArgumentException("The push payload is too large.", nameof(plaintext));
        }

        using var local = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var localPoint = local.ExportParameters(false).Q;
        var localPublic = new byte[65];
        localPublic[0] = 0x04;
        localPoint.X!.CopyTo(localPublic, 1);
        localPoint.Y!.CopyTo(localPublic, 33);

        using var peer = ECDiffieHellman.Create(PeerParameters(userPublicKey));
        var shared = local.DeriveRawSecretAgreement(peer.PublicKey);

        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), userPublicKey, localPublic);
        var inputKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, authSecret, keyInfo);
        var salt = RandomNumberGenerator.GetBytes(16);
        var contentKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, inputKey, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, inputKey, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        var record = new byte[plaintext.Length + 1];
        plaintext.CopyTo(record, 0);
        record[^1] = 0x02;
        var cipher = new byte[record.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(contentKey, 16))
        {
            aes.Encrypt(nonce, record, cipher, tag);
        }

        var header = new byte[16 + 4 + 1 + 65];
        salt.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16, 4), RecordSize);
        header[20] = 65;
        localPublic.CopyTo(header, 21);
        return Concat(header, cipher, tag);
    }

    private static ECParameters PeerParameters(byte[] publicKey) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
    };

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}

public enum PushOutcome
{
    Delivered,
    Gone,
    Rejected,
    Retry,
}

public sealed record PushTarget(string Endpoint, string P256dh, string Auth);

public interface IWebPushSender
{
    Task<PushOutcome> SendAsync(PushTarget target, byte[] payload, CancellationToken cancellationToken);
}

public sealed class VapidWebPushSender(HttpClient http, IOptions<PushOptions> options, TimeProvider clock, ILogger<VapidWebPushSender> logger) : IWebPushSender
{
    private readonly Lazy<VapidCredentials?> credentials = new(() => VapidCredentials.TryCreate(options.Value.Vapid));

    public async Task<PushOutcome> SendAsync(PushTarget target, byte[] payload, CancellationToken cancellationToken)
    {
        if (credentials.Value is not { } vapid)
        {
            return PushOutcome.Rejected;
        }

        if (!Uri.TryCreate(target.Endpoint, UriKind.Absolute, out var endpoint) || !PublicNetworkGuard.IsAllowedUrl(endpoint))
        {
            return PushOutcome.Gone;
        }

        var publicKey = Base64UrlText.TryDecode(target.P256dh);
        var authSecret = Base64UrlText.TryDecode(target.Auth);
        if (publicKey is null || authSecret is null)
        {
            return PushOutcome.Gone;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(WebPushCrypto.Encrypt(payload, publicKey, authSecret)),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            request.Headers.TryAddWithoutValidation("Authorization", vapid.CreateAuthorization(endpoint, clock.GetUtcNow()));
            request.Headers.TryAddWithoutValidation("TTL", "3600");
            request.Headers.TryAddWithoutValidation("Urgency", "normal");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                return PushOutcome.Delivered;
            }

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return PushOutcome.Gone;
            }

            logger.LogWarning("The push service answered {Status} for host {Host}", status, endpoint.Host);
            return status == 429 || status >= 500 ? PushOutcome.Retry : PushOutcome.Rejected;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or CryptographicException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            logger.LogWarning("Sending a push to host {Host} failed: {Error}", endpoint.Host, exception.GetType().Name);
            return exception is CryptographicException ? PushOutcome.Gone : PushOutcome.Retry;
        }
    }
}
