namespace Framily.Api.Modules.Spaces;

public sealed record CreateSpaceRequest(string? Name, string? Type, string? Description);

public sealed record UpdateSpaceRequest(string? Name, string? Description);

public sealed record SetModuleRequest(bool? Enabled);

public sealed record ChangeRoleRequest(string? Role);

public sealed record TransferOwnershipRequest(Guid? UserId);

public sealed record CreateSpaceInviteRequest(int? MaxUses, int? ExpiresInDays);

public sealed record MemberPreview(Guid UserId, string DisplayName, bool HasAvatar);

public sealed record SpaceSummary(Guid Id, string Name, string Type, int MemberCount, string MyRole, IReadOnlyList<MemberPreview> MemberPreview, DateTimeOffset? ArchivedAt = null, string Status = "Active");

public sealed record SpaceModuleState(string Key, bool Enabled);

public sealed record SpaceDetail(
    Guid Id,
    string Name,
    string? Description,
    string Type,
    DateTimeOffset CreatedAt,
    string MyRole,
    int MemberCount,
    IReadOnlyList<SpaceModuleState> Modules,
    DateTimeOffset? ArchivedAt = null,
    string Status = "Active");

public sealed record SpaceMemberResponse(Guid UserId, string DisplayName, bool HasAvatar, string Role, DateTimeOffset JoinedAt);

public sealed record SpaceInviteSummary(Guid Id, DateTimeOffset ExpiresAt, int MaxUses, int UsedCount, bool Revoked, string CreatedByDisplayName);

public sealed record SpaceInvitePreview(string SpaceName, string Type, int MemberCount, string InviterDisplayName, bool AlreadyMember);
