using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Notifications;
using Framily.Api.Shared.Notifications;

namespace Framily.Api.Tests;

public sealed class FakeWebPushSender : IWebPushSender
{
    public List<(PushTarget Target, byte[] Payload)> Sent { get; } = [];

    public Func<PushTarget, PushOutcome> Outcome { get; set; } = _ => PushOutcome.Delivered;

    public Task<PushOutcome> SendAsync(PushTarget target, byte[] payload, CancellationToken cancellationToken)
    {
        lock (Sent)
        {
            Sent.Add((target, payload));
        }

        return Task.FromResult(Outcome(target));
    }
}

public sealed record TestVapid(string PublicKey, string PrivateKey)
{
    public static TestVapid Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(true);
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        parameters.Q.X!.CopyTo(publicKey, 1);
        parameters.Q.Y!.CopyTo(publicKey, 33);
        return new TestVapid(Base64Url.EncodeToString(publicKey), Base64Url.EncodeToString(parameters.D!));
    }

    public Dictionary<string, string?> Settings => new()
    {
        ["Push:Vapid:PublicKey"] = PublicKey,
        ["Push:Vapid:PrivateKey"] = PrivateKey,
        ["Push:Vapid:Subject"] = "mailto:admin@example.test",
    };
}

public sealed class TestBrowserKeys : IDisposable
{
    private readonly ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public TestBrowserKeys()
    {
        var point = key.ExportParameters(false).Q;
        PublicKey = new byte[65];
        PublicKey[0] = 0x04;
        point.X!.CopyTo(PublicKey, 1);
        point.Y!.CopyTo(PublicKey, 33);
        AuthSecret = RandomNumberGenerator.GetBytes(16);
    }

    public byte[] PublicKey { get; }

    public byte[] AuthSecret { get; }

    public string P256dh => Base64Url.EncodeToString(PublicKey);

    public string Auth => Base64Url.EncodeToString(AuthSecret);

    public string Decrypt(byte[] body)
    {
        var salt = body[..16];
        var idLength = body[20];
        var senderPublic = body[21..(21 + idLength)];
        var cipher = body[(21 + idLength)..];
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..65] },
        });
        var shared = key.DeriveRawSecretAgreement(sender.PublicKey);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(PublicKey).Concat(senderPublic).ToArray();
        var inputKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, AuthSecret, keyInfo);
        var contentKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, inputKey, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, inputKey, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        var plain = new byte[cipher.Length - 16];
        using var aes = new AesGcm(contentKey, 16);
        aes.Decrypt(nonce, cipher[..^16], cipher[^16..], plain);
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)));
        Assert.Equal(0x02, plain[^1]);
        return Encoding.UTF8.GetString(plain[..^1]);
    }

    public void Dispose() => key.Dispose();
}

public sealed class WebPushTests
{
    [Fact]
    public void An_encrypted_payload_can_be_decrypted_by_the_browser_keys()
    {
        using var browser = new TestBrowserKeys();
        var message = "{\"title\":\"Hallo\",\"body\":\"Wereld\"}";

        var body = WebPushCrypto.Encrypt(Encoding.UTF8.GetBytes(message), browser.PublicKey, browser.AuthSecret);

        Assert.Equal(message, browser.Decrypt(body));
    }

    [Fact]
    public void Two_encryptions_of_the_same_payload_differ()
    {
        using var browser = new TestBrowserKeys();
        var payload = Encoding.UTF8.GetBytes("same");

        Assert.NotEqual(WebPushCrypto.Encrypt(payload, browser.PublicKey, browser.AuthSecret), WebPushCrypto.Encrypt(payload, browser.PublicKey, browser.AuthSecret));
    }

    [Fact]
    public void Payloads_over_two_kilobytes_are_refused()
    {
        using var browser = new TestBrowserKeys();

        Assert.Throws<ArgumentException>(() => WebPushCrypto.Encrypt(new byte[WebPushCrypto.MaxPayloadBytes + 1], browser.PublicKey, browser.AuthSecret));
    }

    [Fact]
    public void Subscription_keys_are_validated()
    {
        using var browser = new TestBrowserKeys();

        Assert.True(WebPushCrypto.IsValidKeys(browser.P256dh, browser.Auth));
        Assert.False(WebPushCrypto.IsValidKeys(browser.P256dh, "short"));
        Assert.False(WebPushCrypto.IsValidKeys("not-a-key", browser.Auth));
        Assert.False(WebPushCrypto.IsValidKeys(null, null));
        Assert.False(WebPushCrypto.IsValidKeys(Base64Url.EncodeToString(new byte[65]), browser.Auth));
    }

    [Fact]
    public void Vapid_credentials_need_a_matching_key_pair_and_a_subject()
    {
        var pair = TestVapid.Generate();
        var other = TestVapid.Generate();

        using var good = VapidCredentials.TryCreate(new VapidOptions { PublicKey = pair.PublicKey, PrivateKey = pair.PrivateKey, Subject = "mailto:a@b.test" });
        Assert.NotNull(good);
        Assert.Null(VapidCredentials.TryCreate(new VapidOptions { PublicKey = pair.PublicKey, PrivateKey = other.PrivateKey, Subject = "mailto:a@b.test" }));
        Assert.Null(VapidCredentials.TryCreate(new VapidOptions { PublicKey = pair.PublicKey, PrivateKey = pair.PrivateKey, Subject = "admin@b.test" }));
        Assert.Null(VapidCredentials.TryCreate(new VapidOptions { PublicKey = pair.PublicKey, PrivateKey = pair.PrivateKey }));
        Assert.Null(VapidCredentials.TryCreate(new VapidOptions()));
        Assert.Null(VapidCredentials.TryCreate(new VapidOptions { PublicKey = "garbage", PrivateKey = "garbage", Subject = "mailto:a@b.test" }));
    }

    [Fact]
    public void The_vapid_authorization_is_a_signed_token_for_the_push_service_origin()
    {
        var pair = TestVapid.Generate();
        using var credentials = VapidCredentials.TryCreate(new VapidOptions { PublicKey = pair.PublicKey, PrivateKey = pair.PrivateKey, Subject = "mailto:a@b.test" })!;
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        var header = credentials.CreateAuthorization(new Uri("https://push.example.test/send/abc"), now);

        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith($", k={pair.PublicKey}", header);
        var token = header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)];
        var parts = token.Split('.');
        var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1])).RootElement;
        Assert.Equal("https://push.example.test", claims.GetProperty("aud").GetString());
        Assert.Equal("mailto:a@b.test", claims.GetProperty("sub").GetString());
        Assert.Equal(now.AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());

        var publicKey = Base64Url.DecodeFromChars(pair.PublicKey);
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
        });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void Push_payloads_never_exceed_two_kilobytes()
    {
        var payload = PushPayloadBuilder.Build("Title", new string('x', 5000), "/notifications", "tag", "event.invited");

        Assert.True(payload.Length <= WebPushCrypto.MaxPayloadBytes);
        var json = JsonDocument.Parse(payload).RootElement;
        Assert.Equal("Title", json.GetProperty("title").GetString());
        Assert.Equal("/notifications", json.GetProperty("url").GetString());
        Assert.Equal("tag", json.GetProperty("tag").GetString());
        Assert.Equal("event.invited", json.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("event.invited", "events")]
    [InlineData("event.updated", "events")]
    [InlineData("event.cancelled", "events")]
    [InlineData("event.reminder", "events")]
    [InlineData("feed.comment", "social")]
    [InlineData("space.member_joined", "social")]
    [InlineData("expense.added", "money")]
    [InlineData("settlement.recorded", "money")]
    [InlineData("poll.created", "polls")]
    [InlineData("list.item_assigned", "lists")]
    [InlineData("memory.removal_requested", "memories")]
    [InlineData("birthday.upcoming", "dates")]
    [InlineData("date.upcoming", "dates")]
    [InlineData("trip.invited", "trips")]
    [InlineData("trip.updated", "trips")]
    [InlineData("trip.reminder", "trips")]
    [InlineData("calendar.reauth_needed", "system")]
    [InlineData("something.new", "social")]
    public void Every_notification_type_maps_to_a_category(string type, string category) =>
        Assert.Equal(category, NotificationCategories.For(type));

    [Fact]
    public void Quiet_hours_cross_midnight_and_use_the_given_time_zone()
    {
        var quiet = new QuietHoursSettings(true, "22:00", "07:00", "Europe/Brussels");

        Assert.True(quiet.Contains(new DateTimeOffset(2026, 6, 1, 21, 0, 0, TimeSpan.Zero)));
        Assert.True(quiet.Contains(new DateTimeOffset(2026, 6, 1, 3, 0, 0, TimeSpan.Zero)));
        Assert.False(quiet.Contains(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero)));
        Assert.False(quiet.Contains(new DateTimeOffset(2026, 6, 1, 5, 0, 0, TimeSpan.Zero)));
        Assert.False(new QuietHoursSettings(false, "22:00", "07:00", "UTC").Contains(new DateTimeOffset(2026, 6, 1, 23, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Quiet_hours_end_at_the_next_local_end_time()
    {
        var quiet = new QuietHoursSettings(true, "22:00", "07:00", "Europe/Brussels");

        Assert.Equal(new DateTimeOffset(2026, 6, 2, 5, 0, 0, TimeSpan.Zero), quiet.NextEnd(new DateTimeOffset(2026, 6, 1, 21, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 5, 0, 0, TimeSpan.Zero), quiet.NextEnd(new DateTimeOffset(2026, 6, 1, 1, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Quiet_hours_within_one_day_do_not_cross_midnight()
    {
        var quiet = new QuietHoursSettings(true, "13:00", "15:00", "UTC");

        Assert.True(quiet.Contains(new DateTimeOffset(2026, 6, 1, 14, 0, 0, TimeSpan.Zero)));
        Assert.False(quiet.Contains(new DateTimeOffset(2026, 6, 1, 15, 0, 0, TimeSpan.Zero)));
        Assert.False(quiet.Contains(new DateTimeOffset(2026, 6, 1, 23, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void The_policy_mutes_a_space_for_everything_except_system_notifications()
    {
        var space = Guid.NewGuid();
        var settings = NotificationSettings.Defaults(true, true) with { MutedSpaceIds = [space] };
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.False(NotificationPolicy.Decide("event.invited", space, settings, now, true).Stored);
        Assert.True(NotificationPolicy.Decide("event.invited", Guid.NewGuid(), settings, now, true).InApp);
        Assert.True(NotificationPolicy.Decide("calendar.reauth_needed", space, settings, now, true).InApp);
    }

    [Fact]
    public void The_policy_only_requests_push_for_devices_and_drops_it_in_quiet_hours()
    {
        var settings = NotificationSettings.Defaults(true, true) with { QuietHours = new QuietHoursSettings(true, "22:00", "07:00", "UTC") };
        var day = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var night = new DateTimeOffset(2026, 6, 1, 23, 0, 0, TimeSpan.Zero);

        Assert.True(NotificationPolicy.Decide("event.invited", null, settings, day, true).Push);
        Assert.False(NotificationPolicy.Decide("event.invited", null, settings, day, false).Push);
        var quiet = NotificationPolicy.Decide("event.invited", null, settings, night, true);
        Assert.False(quiet.Push);
        Assert.True(quiet.InApp);
        Assert.True(quiet.Email);
        Assert.Equal(new DateTimeOffset(2026, 6, 2, 7, 0, 0, TimeSpan.Zero), quiet.EmailNotBefore);
    }

    [Fact]
    public void Email_is_only_requested_for_types_that_have_an_email()
    {
        var settings = NotificationSettings.Defaults(true, false) with
        {
            Categories = NotificationSettings.Defaults(true, false).Categories.ToDictionary(pair => pair.Key, pair => pair.Value with { Email = true }),
        };
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.True(NotificationPolicy.Decide("event.invited", null, settings, now, false).Email);
        Assert.False(NotificationPolicy.Decide("feed.comment", null, settings, now, false).Email);
        Assert.False(NotificationPolicy.Decide("expense.added", null, settings, now, false).Email);
    }
}
