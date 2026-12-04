using InvoiceFlow.Api;
using InvoiceFlow.Application.Access;
using InvoiceFlow.Application.Exports;
using InvoiceFlow.Application.Extraction;
using InvoiceFlow.Application.Invoicing;
using InvoiceFlow.Domain.Access;
using InvoiceFlow.Infrastructure.Documents;
using InvoiceFlow.Infrastructure.Extraction;
using InvoiceFlow.Infrastructure.Exports;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Threading.RateLimiting;

var migrateOnly = args is ["--migrate"];
var builder = WebApplication.CreateBuilder(migrateOnly ? [] : args);
var development = builder.Environment.IsDevelopment();

builder.Services.AddDbContext<InvoiceFlowDbContext>((services, options) =>
    options.UseNpgsql(PostgresConnection.From(services.GetRequiredService<IConfiguration>())));
builder.Services.AddScoped<DatabaseProvisioner>();
builder.Services.AddScoped<IWorkflowStore, PostgresWorkflowStore>();
builder.Services.AddScoped<InvoiceWorkflow>();
builder.Services.AddScoped<IUserDirectory, UserDirectory>();
builder.Services.AddScoped<IExportStore, PostgresExportStore>();
builder.Services.AddScoped<InvoiceExports>();
builder.Services.AddSingleton<IExportWriter, SpreadsheetExportWriter>();
builder.Services.AddScoped<IExtractionQueue, PostgresExtractionQueue>();
builder.Services.AddScoped<ExtractDocument>();
builder.Services.AddSingleton<ExtractionSchema>();
builder.Services.AddSingleton<IExtractionValidator>(services => services.GetRequiredService<ExtractionSchema>());
builder.Services.AddSingleton<FakeExtractionProvider>();
builder.Services.AddHostedService<ExtractionWorker>();
builder.Services.AddSingleton(services => OpenAiOptions(services.GetRequiredService<IConfiguration>()));
builder.Services.AddHttpClient<OpenAiExtractionProvider>(client =>
    {
        client.BaseAddress = new Uri("https://api.openai.com/v1/");
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RedactLoggedHeaders(_ => true);
builder.Services.AddTransient<IExtractionProvider>(services =>
    IsOpenAi(services.GetRequiredService<IConfiguration>())
        ? services.GetRequiredService<OpenAiExtractionProvider>()
        : services.GetRequiredService<FakeExtractionProvider>());
builder.Services.AddScoped<DocumentMaintenance>();
builder.Services.AddHostedService<DocumentCleanup>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services =>
{
    var environment = services.GetRequiredService<IWebHostEnvironment>();
    var configured = services.GetRequiredService<IConfiguration>()["Documents:Root"] ?? "App_Data/documents";
    var path = Path.GetFullPath(configured, environment.ContentRootPath);
    var webRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
    var relative = Path.GetRelativePath(webRoot, path);
    if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        throw new InvalidOperationException("Document storage must be outside the web root.");
    return new LocalDocumentStorage(path, services.GetRequiredService<ILogger<LocalDocumentStorage>>());
});
builder.Services.AddSingleton<IDocumentStorage>(services => services.GetRequiredService<LocalDocumentStorage>());
builder.Services.AddIdentity<InvoiceFlowUser, IdentityRole<Guid>>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 12;
    options.Stores.SchemaVersion = IdentitySchemaVersions.Version1;
})
.AddEntityFrameworkStores<InvoiceFlowDbContext>()
.AddDefaultTokenProviders();
builder.Services.AddAuthorization(options => options.AddPolicy(InvoiceEndpoints.ReadWorkflow,
    policy => policy.RequireRole(RoleNames.Operator, RoleNames.Approver, RoleNames.Administrator)));

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "InvoiceFlow.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context => Problems.WriteAsync(
        context.HttpContext, 401, "authentication_required", "Sign in is required.");
    options.Events.OnRedirectToAccessDenied = context => Problems.WriteAsync(
        context.HttpContext, 403, "forbidden", "Access is forbidden.");
    options.Events.OnValidatePrincipal = async context =>
    {
        var manager = context.HttpContext.RequestServices.GetRequiredService<SignInManager<InvoiceFlowUser>>();
        var user = await manager.ValidateSecurityStampAsync(context.Principal);
        if (user?.IsActive != true)
        {
            context.RejectPrincipal();
        }
    };
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = AuthEndpoints.CsrfHeader;
    options.Cookie.Name = "InvoiceFlow.Csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});

var protection = builder.Services.AddDataProtection().SetApplicationName("InvoiceFlow");
if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } keyDirectory)
{
    protection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
}

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<RequestExceptionHandler>();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddOpenApi();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 12,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    options.AddPolicy("upload", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = context.Lease.TryGetMetadata(
            MetadataName.RetryAfter, out var delay) ? Math.Ceiling(delay.TotalSeconds).ToString() : "60";
        await Problems.WriteAsync(context.HttpContext, 429, "rate_limited", "Try again later.");
    };
});

var app = builder.Build();
if (migrateOnly)
{
    var demoEnabled = app.Configuration.GetValue<bool>("Demo:Enabled");
    if (demoEnabled && (!app.Environment.IsDevelopment()
        || string.IsNullOrWhiteSpace(app.Configuration["Demo:Password"])))
    {
        throw new InvalidOperationException("Demo provisioning requires Development and a Demo:Password value.");
    }

    await using var scope = app.Services.CreateAsyncScope();
    var provisioner = scope.ServiceProvider.GetRequiredService<DatabaseProvisioner>();
    await provisioner.ApplyAsync(demoEnabled ? app.Configuration["Demo:Password"] : null, app.Lifetime.ApplicationStopping);
    return;
}

if (IsOpenAi(app.Configuration))
    _ = OpenAiOptions(app.Configuration);

app.UseExceptionHandler();
var staticTypes = new FileExtensionContentTypeProvider();
staticTypes.Mappings[".bcmap"] = "application/octet-stream";
staticTypes.Mappings[".pfb"] = "application/octet-stream";
staticTypes.Mappings[".icc"] = "application/vnd.iccprofile";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticTypes });
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<ApiRequestMiddleware>();

app.MapAuthEndpoints();
app.MapInvoiceEndpoints();
app.MapSupplierAuditEndpoints();
app.MapManagementEndpoints();
app.MapGet("/health", async (InvoiceFlowDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "healthy" })
        : Problems.Create(503, "not_ready", "Database is unavailable.")).AllowAnonymous();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapFallback("/api/{**path}", () => Problems.Create(404, "not_found", "Resource not found."));
app.MapFallbackToFile("index.html");
await app.RunAsync();

static bool IsOpenAi(IConfiguration configuration) =>
    (configuration["Extraction:Provider"] ?? "Fake").ToUpperInvariant() switch
    {
        "FAKE" => false,
        "OPENAI" => true,
        _ => throw new InvalidOperationException("Extraction:Provider must be Fake or OpenAI.")
    };

static OpenAiExtractionOptions OpenAiOptions(IConfiguration configuration)
{
    var key = configuration["Extraction:OpenAI:ApiKey"];
    if (string.IsNullOrWhiteSpace(key))
        key = configuration["OPENAI_API_KEY"];
    if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsWhiteSpace) || key.Any(char.IsControl))
        throw new InvalidOperationException("OpenAI extraction requires a valid API key in local configuration.");
    var model = configuration["Extraction:OpenAI:Model"] ?? OpenAiExtractionOptions.DefaultModel;
    if (model.Length is 0 or > 200 || model.Any(char.IsWhiteSpace) || model.Any(char.IsControl))
        throw new InvalidOperationException("Configure a valid Extraction:OpenAI:Model.");
    return new(key, model);
}

public partial class Program { }
