using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Shared.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed class CapturingEmailSender : IAccountEmailSender
{
    public List<(string To, string Kind, string Link)> Sent { get; } = [];

    public Task SendConfirmationAsync(string to, string locale, string link, CancellationToken cancellationToken)
    {
        lock (Sent) { Sent.Add((to, "confirmation", link)); }
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string to, string locale, string link, CancellationToken cancellationToken)
    {
        lock (Sent) { Sent.Add((to, "reset", link)); }
        return Task.CompletedTask;
    }

    public string LastLink(string to, string kind)
    {
        lock (Sent) { return Sent.Last(item => item.To == to && item.Kind == kind).Link; }
    }
}

public sealed class AdjustableClock : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public AdjustableClock Clock { get; } = new();

    public string? ConnectionString { get; init; }

    public Dictionary<string, string?> Settings { get; init; } = [];

    public CapturingEmailSender Emails { get; } = new();

    public FakeMediaStorage Storage { get; } = new();

    public FakeWebPushSender Pushes { get; } = new();

    public FakeCalendarProviders Calendars { get; } = new(
        new FakeCalendarProvider("google"),
        new FakeCalendarProvider("microsoft", busyScope: true),
        new FakeCalendarProvider("icloud", busyScope: true) { Secret = true },
        new FakeCalendarProvider("ics", busyScope: true) { Secret = true, Writable = false });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var values = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = ConnectionString ?? "Host=localhost;Database=unused;Username=x;Password=x",
                ["Storage:ServiceUrl"] = "http://localhost:9000",
                ["Storage:AccessKey"] = "test",
                ["Storage:SecretKey"] = "test-secret",
                ["Accounts:BootstrapInviteCode"] = "bootstrap-test-code",
                ["Accounts:RequireConfirmedEmail"] = "false",
                ["Accounts:AuthRequestsPerMinute"] = "1000",
                ["Events:RemindersEnabled"] = "false",
                ["Calendar:RemindersEnabled"] = "false",
                ["CalendarSync:Enabled"] = "false",
                ["CalendarSync:SyncNowPerMinute"] = "1000",
                ["CalendarSync:LinkRequestsPerMinute"] = "1000",
                ["Notifications:EmailEnabled"] = "false",
                ["Push:Enabled"] = "false",
                ["Push:TestsPerMinute"] = "1000",
            };
            foreach (var (key, value) in Settings)
            {
                values[key] = value;
            }

            config.AddInMemoryCollection(values);
        });
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IAccountEmailSender>(Emails);
            services.AddSingleton<IMediaStorage>(Storage);
            services.AddSingleton<Framily.Api.Modules.Notifications.IWebPushSender>(Pushes);
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<ICalendarProviders>(Calendars);
        });
    }
}
