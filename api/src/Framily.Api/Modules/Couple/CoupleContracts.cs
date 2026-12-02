using System.Text.Json.Serialization;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;

namespace Framily.Api.Modules.Couple;

public sealed record UpdateCoupleRequest(string? StartDate, string? Nickname);

public sealed record TimelineEntryRequest(string? Title, string? Body, string? Date, string? Kind, List<Guid>? MediaItemIds);

public sealed record PrivateNoteRequest(string? Title, string? Body, string? Visibility);

public sealed record DateNightRequest(string? Title, string? Notes, string? Location, long? EstimatedCostCents);

public sealed record PlanDateNightRequest(DateTimeOffset? StartsAt, string? TimeZone, int? DurationMinutes);

public sealed record DateNightDoneRequest(int? Rating);

public sealed record RelationshipInfo(
    Guid SpaceId,
    DateOnly? StartDate,
    string? Nickname,
    IReadOnlyList<MilestoneView> Milestones,
    NextAnniversaryView? NextAnniversary,
    int? DaysTogether,
    MemberAuthor? Partner);

public sealed record MediaThumbnail(Guid Id, string? ThumbnailUrl);

public sealed record TimelineEntryView(
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Body,
    DateOnly Date,
    string Kind,
    IReadOnlyList<Guid> MediaItemIds,
    IReadOnlyList<MediaThumbnail> Media,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool CanManage);

public sealed record TimelineMilestoneItem(string Type, string Key, string Label, DateOnly Date, int? DaysFromStart);

public sealed record TimelineEntryItem(
    string Type,
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Body,
    DateOnly Date,
    string Kind,
    IReadOnlyList<Guid> MediaItemIds,
    IReadOnlyList<MediaThumbnail> Media,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool CanManage);

public sealed record PrivateNoteView(
    Guid Id,
    string? Title,
    string Body,
    string Visibility,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool IsMine,
    MemberAuthor? Author);

public sealed record DateNightIdeaView(
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Notes,
    string? Location,
    long? EstimatedCostCents,
    string Currency,
    string Status,
    DateTimeOffset? PlannedFor,
    Guid? EventId,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    int? Rating,
    DateTimeOffset? DoneAt);

public sealed record CoupleOverview(
    RelationshipInfo Info,
    IReadOnlyList<CalendarItem> Upcoming,
    IReadOnlyList<TimelineEntryView> RecentTimeline,
    int DateNightIdeasCount,
    DateNightIdeaView? PlannedDateNight,
    DateTimeOffset? LastDateNightAt,
    int SharedNotesCount);

public sealed record CoupleNotificationPayload(
    Guid SpaceId,
    string SpaceName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EntryId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? By = null);

public sealed record CoupleMilestonePayload(Guid SpaceId, string SpaceName, string Label, int DaysBefore, string Date);
