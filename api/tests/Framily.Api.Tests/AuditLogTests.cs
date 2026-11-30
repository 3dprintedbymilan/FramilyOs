using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Framily.Api.Tests;

public sealed class AuditLogTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private ApiFactory factory = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        factory = new ApiFactory { ConnectionString = postgres.GetConnectionString() };
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FramilyDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        await postgres.DisposeAsync();
    }

    [Fact]
    public async Task Recorded_entries_are_persisted_with_timestamp()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var spaceId = Guid.NewGuid();

        await audit.RecordAsync(new AuditRecord("invite.created", SpaceId: spaceId, TargetType: "Invite", TargetId: "1"), CancellationToken.None);

        var db = scope.ServiceProvider.GetRequiredService<FramilyDbContext>();
        var entry = await db.AuditEntries.AsNoTracking().SingleAsync(item => item.SpaceId == spaceId);
        Assert.Equal("invite.created", entry.Action);
        Assert.True(entry.OccurredAt > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Entries_cannot_be_modified_or_deleted()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var spaceId = Guid.NewGuid();
        await audit.RecordAsync(new AuditRecord("role.changed", SpaceId: spaceId), CancellationToken.None);

        var db = scope.ServiceProvider.GetRequiredService<FramilyDbContext>();
        var entry = await db.AuditEntries.SingleAsync(item => item.SpaceId == spaceId);

        db.AuditEntries.Remove(entry);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Readiness_endpoint_reports_healthy_database()
    {
        var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }
}
