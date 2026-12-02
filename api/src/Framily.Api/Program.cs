using Framily.Api.Modules;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Jobs;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Framily.Api.Shared.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "o";
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<InvalidInputExceptionHandler>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks()
    .AddDbContextCheck<FramilyDbContext>("database", tags: ["ready"]);

builder.Services.AddFramilyPersistence(builder.Configuration);
builder.Services.AddFramilyAudit();
builder.Services.AddFramilyNotifications();
builder.Services.AddFramilyStorage(builder.Configuration);
builder.Services.AddFramilyJobs(builder.Configuration);

var modules = FramilyModules.All;
foreach (var module in modules)
{
    module.ConfigureServices(builder.Services, builder.Configuration);
}

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    await next();
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    var configured = app.Configuration.GetValue<long>("Api:MaxRequestBodyBytes");
    var limit = configured > 0 ? configured : Program.DefaultMaxRequestBodyBytes;
    if (context.Request.ContentLength > limit)
    {
        await Results.Problem(
            statusCode: StatusCodes.Status413PayloadTooLarge,
            title: "Request body too large",
            detail: $"The request body may be at most {limit} bytes.").ExecuteAsync(context);
        return;
    }

    var feature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (feature is { IsReadOnly: false })
    {
        feature.MaxRequestBodySize = limit;
    }

    await next();
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapGet("/api/modules", () => modules.Select(module => module.Name)).WithName("ListModules");
foreach (var module in modules)
{
    module.MapEndpoints(app.MapGroup($"/api/{module.Name.ToLowerInvariant()}").WithTags(module.Name));
    module.MapRootEndpoints(app);
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<FramilyDbContext>().Database.MigrateAsync();
}

if (app.Configuration.GetValue<bool>("Storage:EnsureBucketOnStartup"))
{
    await app.Services.GetRequiredService<IMediaStorage>().EnsureReadyAsync(CancellationToken.None);
}

app.Run();

public partial class Program
{
    public const long DefaultMaxRequestBodyBytes = 1024 * 1024;
}
