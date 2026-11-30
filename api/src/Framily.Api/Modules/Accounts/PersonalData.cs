namespace Framily.Api.Modules.Accounts;

public interface IPersonalDataSource
{
    string Name { get; }

    Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken);

    Task DeleteAsync(Guid userId, CancellationToken cancellationToken);
}
