namespace Framily.Api.Shared.Spaces;

public interface ISpaceMemberRemovalHook
{
    Task OnMemberRemovedAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken);
}
