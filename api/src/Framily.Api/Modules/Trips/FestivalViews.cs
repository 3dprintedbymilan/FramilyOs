using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed record FestivalRequest(
    string? Name, string? Location, string? StartDate, string? EndDate, string? Url, string? Notes, Guid? TripId);

public sealed record FestivalActRequest(string? Name, string? Stage, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? Notes);

public sealed record FestivalView(
    Guid Id,
    Guid SpaceId,
    Guid? TripId,
    string Name,
    string? Location,
    DateOnly StartDate,
    DateOnly EndDate,
    string? Url,
    string? Notes,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    int Acts,
    int MyActs,
    bool CanManage);

public sealed record FestivalActView(
    Guid Id,
    Guid FestivalId,
    string Name,
    string? Stage,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string? Notes,
    int WantCount,
    bool WantedByMe,
    IReadOnlyList<Guid> Clashes);

public sealed record FestivalGroupAct(Guid ActId, string Name, string? Stage, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, IReadOnlyList<MemberAuthor> Members);

public sealed record FestivalGroupView(IReadOnlyList<FestivalGroupAct> Acts);

public static class FestivalClashes
{
    public static DateTimeOffset EndOf(FestivalAct act) => act.EndsAt ?? act.StartsAt.AddMinutes(FestivalRules.DefaultActMinutes);

    public static bool Overlap(FestivalAct first, FestivalAct second) =>
        first.StartsAt < EndOf(second) && second.StartsAt < EndOf(first);

    public static List<Guid> For(FestivalAct act, IEnumerable<FestivalAct> wanted) =>
        wanted
            .Where(other => other.Id != act.Id && Overlap(act, other))
            .OrderBy(other => other.StartsAt)
            .ThenBy(other => other.Id)
            .Select(other => other.Id)
            .ToList();
}

public static class FestivalAccess
{
    public static bool CanManage(Festival festival, SpaceMembership membership) =>
        (festival.CreatedById is not null && festival.CreatedById == membership.UserId) || membership.Role >= SpaceRole.Admin;

    public static bool CanManageAct(Festival festival, FestivalAct act, SpaceMembership membership) =>
        (act.CreatedById is not null && act.CreatedById == membership.UserId) || CanManage(festival, membership);
}

public sealed class FestivalViews(FramilyDbContext db, MemberAuthors authors)
{
    public async Task<List<FestivalView>> FestivalsAsync(IReadOnlyList<Festival> festivals, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (festivals.Count == 0)
        {
            return [];
        }

        var ids = festivals.Select(festival => festival.Id).ToList();
        var counts = await db.FestivalActs
            .AsNoTracking()
            .Where(act => ids.Contains(act.FestivalId))
            .GroupBy(act => act.FestivalId)
            .Select(group => new { FestivalId = group.Key, Total = group.Count() })
            .ToDictionaryAsync(row => row.FestivalId, row => row.Total, cancellationToken);
        var me = membership.UserId;
        var mine = await db.FestivalActWants
            .AsNoTracking()
            .Where(want => want.UserId == me)
            .Join(db.FestivalActs.Where(act => ids.Contains(act.FestivalId)), want => want.ActId, act => act.Id, (want, act) => act.FestivalId)
            .GroupBy(festivalId => festivalId)
            .Select(group => new { FestivalId = group.Key, Total = group.Count() })
            .ToDictionaryAsync(row => row.FestivalId, row => row.Total, cancellationToken);
        var author = await authors.ResolveAsync(membership.SpaceId, festivals.Select(festival => festival.CreatedById), cancellationToken);
        return festivals.Select(festival => new FestivalView(
            festival.Id,
            festival.SpaceId,
            festival.TripId,
            festival.Name,
            festival.Location,
            festival.StartDate,
            festival.EndDate,
            festival.Url,
            festival.Notes,
            author(festival.CreatedById),
            festival.CreatedAt,
            counts.GetValueOrDefault(festival.Id),
            mine.GetValueOrDefault(festival.Id),
            FestivalAccess.CanManage(festival, membership))).ToList();
    }

    public async Task<FestivalView> FestivalAsync(Festival festival, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await FestivalsAsync([festival], membership, cancellationToken))[0];

    public async Task<List<FestivalActView>> ActsAsync(
        Guid festivalId, IReadOnlyList<FestivalAct> shown, Guid userId, CancellationToken cancellationToken)
    {
        if (shown.Count == 0)
        {
            return [];
        }

        var every = await db.FestivalActs.AsNoTracking().Where(act => act.FestivalId == festivalId).ToListAsync(cancellationToken);
        var wants = await db.FestivalActWants
            .AsNoTracking()
            .Join(db.FestivalActs.Where(act => act.FestivalId == festivalId), want => want.ActId, act => act.Id, (want, act) => new { want.ActId, want.UserId })
            .ToListAsync(cancellationToken);
        var mine = wants.Where(want => want.UserId == userId).Select(want => want.ActId).ToHashSet();
        var wanted = every.Where(act => mine.Contains(act.Id)).ToList();
        var counts = wants.GroupBy(want => want.ActId).ToDictionary(group => group.Key, group => group.Count());
        return shown.Select(act => new FestivalActView(
            act.Id,
            act.FestivalId,
            act.Name,
            act.Stage,
            act.StartsAt,
            act.EndsAt,
            act.Notes,
            counts.GetValueOrDefault(act.Id),
            mine.Contains(act.Id),
            FestivalClashes.For(act, wanted))).ToList();
    }

    public async Task<FestivalActView> ActAsync(FestivalAct act, Guid userId, CancellationToken cancellationToken) =>
        (await ActsAsync(act.FestivalId, [act], userId, cancellationToken))[0];

    public async Task<FestivalGroupView> GroupAsync(Festival festival, CancellationToken cancellationToken)
    {
        var acts = await db.FestivalActs.AsNoTracking().Where(act => act.FestivalId == festival.Id).ToListAsync(cancellationToken);
        var wants = await db.FestivalActWants
            .AsNoTracking()
            .Join(db.FestivalActs.Where(act => act.FestivalId == festival.Id), want => want.ActId, act => act.Id, (want, act) => new { want.ActId, want.UserId, want.CreatedAt })
            .OrderBy(want => want.CreatedAt)
            .ThenBy(want => want.UserId)
            .ToListAsync(cancellationToken);
        var author = await authors.ResolveAsync(festival.SpaceId, wants.Select(want => (Guid?)want.UserId), cancellationToken);
        var rows = acts
            .OrderBy(act => act.StartsAt)
            .ThenBy(act => act.Stage, StringComparer.Ordinal)
            .ThenBy(act => act.Name, StringComparer.Ordinal)
            .ThenBy(act => act.Id)
            .Select(act => new FestivalGroupAct(
                act.Id,
                act.Name,
                act.Stage,
                act.StartsAt,
                act.EndsAt,
                wants.Where(want => want.ActId == act.Id).Select(want => author(want.UserId)).ToList()))
            .Where(row => row.Members.Count > 0)
            .ToList();
        return new FestivalGroupView(rows);
    }
}
