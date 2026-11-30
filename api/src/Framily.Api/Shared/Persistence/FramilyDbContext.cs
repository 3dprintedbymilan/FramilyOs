using Framily.Api.Shared.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Framily.Api.Shared.Persistence;

public sealed class FramilyDbContext(DbContextOptions<FramilyDbContext> options) : DbContext(options)
{
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FramilyDbContext).Assembly);
    }
}

public sealed class FramilyDbContextDesignTimeFactory : IDesignTimeDbContextFactory<FramilyDbContext>
{
    public FramilyDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FramilyDbContext>()
            .UseNpgsql("Host=localhost;Database=framily;Username=postgres;Password=postgres")
            .Options;
        return new FramilyDbContext(options);
    }
}

public static class PersistenceRegistration
{
    public static IServiceCollection AddFramilyPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AppendOnlyAuditInterceptor>();
        services.AddDbContext<FramilyDbContext>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<IConfiguration>().GetConnectionString("Default")
                ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured."))
            .AddInterceptors(provider.GetRequiredService<AppendOnlyAuditInterceptor>()));
        return services;
    }
}
