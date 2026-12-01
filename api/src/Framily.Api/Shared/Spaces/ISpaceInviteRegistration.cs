namespace Framily.Api.Shared.Spaces;

public interface ISpaceInviteRegistration
{
    Task<bool> IsUsableAsync(string? code, CancellationToken cancellationToken);

    Task<Guid?> TryJoinNewUserAsync(string code, Guid userId, CancellationToken cancellationToken);
}
