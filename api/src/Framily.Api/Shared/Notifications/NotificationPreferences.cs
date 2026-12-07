using System.Globalization;
using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Shared.Notifications;

public static class NotificationCategories
{
    public const string Events = "events";
    public const string Social = "social";
    public const string Money = "money";
    public const string Polls = "polls";
    public const string Lists = "lists";
    public const string Memories = "memories";
    public const string Dates = "dates";
    public const string Couple = "couple";
    public const string Trips = "trips";
    public const string System = "system";

    public static readonly IReadOnlyList<string> All = [Events, Social, Money, Polls, Lists, Memories, Dates, Couple, Trips, System];

    public static readonly IReadOnlyList<string> EmailCategories = [Events, Social, Memories, Dates];

    public static string For(string type) => type switch
    {
        "event.invited" or "event.updated" or "event.cancelled" or "event.reminder" => Events,
        "expense.added" or "settlement.recorded" => Money,
        "poll.created" => Polls,
        "list.item_assigned" => Lists,
        "memory.removal_requested" => Memories,
        "birthday.upcoming" or "date.upcoming" => Dates,
        "couple.info_updated" or "couple.milestone_upcoming" or "couple.ended" or "couple.timeline_added" => Couple,
        "trip.invited" or "trip.updated" or "trip.reminder" => Trips,
        "calendar.reauth_needed" => System,
        _ => Social,
    };
}

public sealed record ChannelSettings(bool InApp, bool Email, bool Push);

public sealed record QuietHoursSettings(bool Enabled, string Start, string End, string TimeZone)
{
    public static readonly QuietHoursSettings Off = new(false, "22:00", "07:00", "UTC");

    public static bool TryParseTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static bool TryFindZone(string? id, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
        {
            return false;
        }

        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    public bool Contains(DateTimeOffset instant)
    {
        if (!Enabled || !TryParseTime(Start, out var start) || !TryParseTime(End, out var end) || !TryFindZone(TimeZone, out var zone))
        {
            return false;
        }

        var local = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
        return start < end ? local >= start && local < end : local >= start || local < end;
    }

    public DateTimeOffset? NextEnd(DateTimeOffset instant)
    {
        if (!TryParseTime(End, out var end) || !TryFindZone(TimeZone, out var zone))
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(instant, zone).DateTime;
        var candidate = local.Date.Add(end.ToTimeSpan());
        if (candidate <= local)
        {
            candidate = candidate.AddDays(1);
        }

        if (zone.IsInvalidTime(candidate))
        {
            candidate = candidate.AddHours(1);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(candidate, zone), TimeSpan.Zero);
    }
}

public sealed record NotificationSettings(
    Dictionary<string, ChannelSettings> Categories,
    List<Guid> MutedSpaceIds,
    QuietHoursSettings QuietHours)
{
    public static NotificationSettings Defaults(bool email, bool push) => new(
        NotificationCategories.All.ToDictionary(
            category => category,
            category => new ChannelSettings(true, email && NotificationCategories.EmailCategories.Contains(category), push)),
        [],
        QuietHoursSettings.Off);

    public ChannelSettings For(string category) => Categories.TryGetValue(category, out var channels) ? channels : new ChannelSettings(true, false, false);
}

public sealed class NotificationPreference
{
    public Guid UserId { get; init; }
    public required string SettingsJson { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    public void Configure(EntityTypeBuilder<NotificationPreference> builder)
    {
        builder.ToTable("notification_preferences");
        builder.HasKey(preference => preference.UserId);
        builder.Property(preference => preference.SettingsJson).HasColumnType("jsonb").IsRequired();
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(preference => preference.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed record NotificationDecision(bool InApp, bool Email, bool Push, DateTimeOffset? EmailNotBefore)
{
    public static readonly NotificationDecision None = new(false, false, false, null);

    public bool Stored => InApp || Email || Push;
}

public static class NotificationPolicy
{
    public static NotificationDecision Decide(string type, Guid? spaceId, NotificationSettings settings, DateTimeOffset now, bool hasPushDevice)
    {
        var category = NotificationCategories.For(type);
        var system = category == NotificationCategories.System;
        if (!system && spaceId is { } space && settings.MutedSpaceIds.Contains(space))
        {
            return NotificationDecision.None;
        }

        var channels = settings.For(category);
        var inApp = system || channels.InApp;
        var email = channels.Email && NotificationTypes.EmailEligible.Contains(type);
        var push = channels.Push && hasPushDevice;
        DateTimeOffset? emailNotBefore = null;
        if (settings.QuietHours.Contains(now))
        {
            push = false;
            if (email)
            {
                emailNotBefore = settings.QuietHours.NextEnd(now);
            }
        }

        return new NotificationDecision(inApp, email, push, emailNotBefore);
    }
}

public static class NotificationPlanner
{
    public static async Task<List<Notification>> BuildAsync(
        FramilyDbContext db, IEnumerable<Guid> userIds, string type, object payload, Guid? spaceId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = Notification.CreateMany(userIds, type, payload, spaceId, now);
        if (rows.Count == 0)
        {
            return rows;
        }

        var ids = rows.Select(row => row.UserId).ToList();
        var stored = await db.NotificationPreferences.AsNoTracking()
            .Where(preference => ids.Contains(preference.UserId))
            .ToDictionaryAsync(preference => preference.UserId, preference => preference.SettingsJson, cancellationToken);
        var emailFlags = await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.EmailNotifications, cancellationToken);
        var devices = (await db.PushSubscriptions.AsNoTracking()
            .Where(subscription => ids.Contains(subscription.UserId))
            .Select(subscription => subscription.UserId)
            .Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();

        var result = new List<Notification>(rows.Count);
        foreach (var row in rows)
        {
            var hasDevice = devices.Contains(row.UserId);
            var settings = stored.TryGetValue(row.UserId, out var json)
                ? NotificationPreferenceStore.Parse(json, emailFlags.GetValueOrDefault(row.UserId, true), hasDevice)
                : NotificationSettings.Defaults(emailFlags.GetValueOrDefault(row.UserId, true), hasDevice);
            var decision = NotificationPolicy.Decide(type, spaceId, settings, now, hasDevice);
            if (!decision.Stored)
            {
                continue;
            }

            row.InAppHidden = !decision.InApp;
            row.EmailSuppressed = !decision.Email;
            row.EmailNotBefore = decision.EmailNotBefore;
            row.PushRequested = decision.Push;
            result.Add(row);
        }

        return result;
    }
}

public static class NotificationPreferenceStore
{
    public static NotificationSettings Parse(string json, bool emailDefault, bool pushDefault)
    {
        var defaults = NotificationSettings.Defaults(emailDefault, pushDefault);
        NotificationSettings? stored;
        try
        {
            stored = JsonSerializer.Deserialize<NotificationSettings>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return defaults;
        }

        if (stored is null)
        {
            return defaults;
        }

        var categories = defaults.Categories.ToDictionary(
            pair => pair.Key,
            pair => stored.Categories is not null && stored.Categories.TryGetValue(pair.Key, out var channels) ? channels : pair.Value);
        categories[NotificationCategories.System] = categories[NotificationCategories.System] with { InApp = true };
        return new NotificationSettings(categories, stored.MutedSpaceIds ?? [], stored.QuietHours ?? QuietHoursSettings.Off);
    }

    public static string Serialize(NotificationSettings settings) => JsonSerializer.Serialize(settings, JsonSerializerOptions.Web);

    public static async Task<NotificationSettings> LoadAsync(FramilyDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var emailFlag = await db.Users.AsNoTracking().Where(user => user.Id == userId).Select(user => user.EmailNotifications).FirstOrDefaultAsync(cancellationToken);
        var hasDevice = await db.PushSubscriptions.AsNoTracking().AnyAsync(subscription => subscription.UserId == userId, cancellationToken);
        var json = await db.NotificationPreferences.AsNoTracking()
            .Where(preference => preference.UserId == userId)
            .Select(preference => preference.SettingsJson)
            .FirstOrDefaultAsync(cancellationToken);
        return json is null ? NotificationSettings.Defaults(emailFlag, hasDevice) : Parse(json, emailFlag, hasDevice);
    }

    public static async Task SaveAsync(FramilyDbContext db, Guid userId, NotificationSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var json = Serialize(settings);
        var existing = await db.NotificationPreferences.FirstOrDefaultAsync(preference => preference.UserId == userId, cancellationToken);
        if (existing is null)
        {
            db.NotificationPreferences.Add(new NotificationPreference { UserId = userId, SettingsJson = json, UpdatedAt = now });
        }
        else
        {
            existing.SettingsJson = json;
            existing.UpdatedAt = now;
        }

        var anyEmail = NotificationCategories.EmailCategories.Any(category => settings.For(category).Email);
        await db.SaveChangesAsync(cancellationToken);
        await db.Users.Where(user => user.Id == userId).ExecuteUpdateAsync(set => set.SetProperty(user => user.EmailNotifications, anyEmail), cancellationToken);
    }

    public static async Task ApplyEmailFlagAsync(FramilyDbContext db, Guid userId, bool enabled, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.NotificationPreferences.FirstOrDefaultAsync(preference => preference.UserId == userId, cancellationToken);
        if (existing is null)
        {
            return;
        }

        var settings = Parse(existing.SettingsJson, enabled, false);
        var categories = settings.Categories.ToDictionary(
            pair => pair.Key,
            pair => NotificationCategories.EmailCategories.Contains(pair.Key) ? pair.Value with { Email = enabled } : pair.Value);
        existing.SettingsJson = Serialize(settings with { Categories = categories });
        existing.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
    }

    public static async Task EnablePushForFirstDeviceAsync(FramilyDbContext db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.NotificationPreferences.FirstOrDefaultAsync(preference => preference.UserId == userId, cancellationToken);
        if (existing is null)
        {
            return;
        }

        var settings = Parse(existing.SettingsJson, true, true);
        var categories = settings.Categories.ToDictionary(pair => pair.Key, pair => pair.Value with { Push = true });
        existing.SettingsJson = Serialize(settings with { Categories = categories });
        existing.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
    }
}
