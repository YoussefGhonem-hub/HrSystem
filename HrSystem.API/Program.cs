using HrSystem.Application;
using HrSystem.API.Authorization;
using HrSystem.API.BackgroundJobs;
using HrSystem.API.Common.Localization;
using HrSystem.API.Hosting;
using HrSystem.API.Middleware;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure;
using HrSystem.Infrustructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using Storage.AWS3;
using HrSystem.Shared.CurrentUser;
using HrSystem.Shared.Common;
using System.Globalization;


var builder = WebApplication.CreateBuilder(args);

// Stop before anything else when a required setting is missing; the message names the settings, never a value.
RequiredSettings.EnsurePresent(builder.Configuration, builder.Environment);

// P13: JSON logs with CorrelationId, UserId and TenantId on servers; no Server header from Kestrel.
builder.Logging.ConfigureHrLogging(builder.Environment, builder.Configuration);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

// Add services to the container.

builder.Services.AddControllers(options =>
{
    options.Filters.Add<LocalizeApiResponseFilter>();
});
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);
builder.Services.AddHrJobs(builder.Configuration, builder.Environment); // P12
// Role level of the permission matrix (PHASES_ROADMAP.md section 10). Controllers use Policies.*, not role strings.
builder.Services.AddAuthorization(options => options.AddHrPolicies());
builder.Services.AddHrRateLimits(builder.Configuration);
builder.Services.Configure<HrSystem.API.Settings.MobileAppOptions>(builder.Configuration.GetSection(HrSystem.API.Settings.MobileAppOptions.Section)); // MOB-GAP-29
builder.Services.AddHrHealthChecks(); // P13: GET /health (database, storage)
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IApiMessageLocalizer, ApiMessageLocalizer>();
builder.Services.AddScoped<LocalizeApiResponseFilter>();
builder.Services.AddLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var supportedCultures = LanguageDefaults.SupportedLanguages
        .Select(language => new CultureInfo(language))
        .ToList();

    options.DefaultRequestCulture = new RequestCulture(LanguageDefaults.English);
    // FE-28: Accept-Language picks the message language (UI culture) only. Number and date parsing stays on
    // English, so "1.5" binds the same way for an Arabic client instead of failing or becoming 15.
    options.SupportedCultures = [new CultureInfo(LanguageDefaults.English)];
    options.SupportedUICultures = supportedCultures;
    options.RequestCultureProviders =
    [
        new AcceptLanguageHeaderRequestCultureProvider
        {
            MaximumAcceptLanguageHeaderValuesToTry = 2
        }
    ];
});

// Configure Swagger/OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddAmazonS3(builder.Configuration);
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "HR System API",
        Version = "v1",
        Description = "Comprehensive HR Management System API with features for employee management, attendance tracking, leave management, performance reviews, and more.",
        Contact = new OpenApiContact
        {
            Name = "HR System Support",
            Email = "support@hrsystem.com"
        }
    });

    // Add JWT Authentication
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "JWT Authorization header using the Bearer scheme. Enter 'Bearer' [space] and then your token in the text input below.\r\n\r\nExample: \"Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...\""
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });

    // Enable XML comments if available
    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

// SEC-17: origins from Cors:AllowedOrigins; a server without them allows no browser origin.
builder.Services.AddHrCors(builder.Configuration, builder.Environment);

var app = builder.Build();
var requestLocalizationOptions = app.Services.GetRequiredService<IOptions<RequestLocalizationOptions>>().Value;

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var dbContext = services.GetRequiredService<ApplicationDbContext>();
    var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
    var roleManager = services.GetRequiredService<RoleManager<ApplicationRole>>();
    var env = services.GetRequiredService<IWebHostEnvironment>();

    // Demo data writes into existing tenants (salaries, payroll cycles, requests, managers),
    // so it runs only when explicitly enabled AND the environment is Development.
    // Every other environment gets insert-only reference data. See PHASES_ROADMAP.md (DATA-01..05, INF-06).
    var seedDemoData = env.IsDevelopment() && app.Configuration.GetValue<bool>("Seed:Demo");

    using (CurrentUser.SystemScope())
    {
        // INF-06: servers get their migrations from the deployment; startup only checks none is pending.
        await ProductionHardening.PrepareDatabaseAsync(dbContext, env, app.Configuration);
        await AppDbContextSeed.SeedAsync(dbContext, userManager, roleManager, env, seedDemoData);
    }

    // Initialize CurrentUser accessor with the app's IHttpContextAccessor
    var accessor = services.GetRequiredService<IHttpContextAccessor>();
    HrSystem.Shared.CurrentUser.CurrentUser.Initialize(accessor);
}

if (!app.Environment.IsLocal() && RequiredSettings.MissingStorage(app.Configuration) is { Count: > 0 } missingStorage)
{
    app.Logger.LogWarning("File storage is not configured ({Settings}): uploads, photos and documents fail until it is set.",
        string.Join(", ", missingStorage));
}


// Configure the HTTP request pipeline.
app.UseMiddleware<CorrelationId>(); // P13: first, so every log entry of the request carries it
app.UseMiddleware<SecurityHeadersMiddleware>(); // SEC-31
app.UseRequestLocalization(requestLocalizationOptions);
app.UseMiddleware<HrSystem.API.Middleware.ExceptionMiddleware>();

// SEC-17: Swagger locally and in Staging; Production only with Swagger:Enabled=true.
if (ProductionHardening.SwaggerEnabled(app.Environment, app.Configuration))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "HR System API v1");
        options.DisplayRequestDuration();
        options.EnableDeepLinking();
        options.EnableFilter();
        options.ShowExtensions();
    });
}

// In Development the Angular dev server calls the plain-HTTP endpoint (http://localhost:5206).
// Redirecting to HTTPS there breaks CORS preflight requests (browsers reject redirected
// preflights), so only enforce HTTPS outside Development.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
if (!app.Environment.IsLocal())
{
    app.UseHsts(); // SEC-31
}

app.UseCors(ProductionHardening.CorsPolicy);

app.UseAuthentication();
// After authentication, so the general and upload limits count a signed-in caller by user (P13).
app.UseRateLimiter();
app.UseMiddleware<HrSystem.API.Middleware.MustChangePasswordMiddleware>();
app.UseMiddleware<SelectedOrganizationContextMiddleware>();
app.UseMiddleware<HrSystem.API.Middleware.SubscriptionStatusMiddleware>(); // ORG-05
app.UseAuthorization();

app.UseHrJobs(); // P12: Hangfire dashboard (SuperAdmin) and the recurring jobs

app.MapControllers();
app.MapHrHealthChecks();

app.Run();

// Exposed for WebApplicationFactory<Program> in the integration tests.
public partial class Program { }
