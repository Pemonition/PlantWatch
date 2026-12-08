using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using PlantWatch.Api;
using PlantWatch.Api.Endpoints;
using PlantWatch.Api.Realtime;
using PlantWatch.Application.Abstractions;
using PlantWatch.Domain.Machines;
using PlantWatch.Infrastructure;
using PlantWatch.Infrastructure.Options;
using PlantWatch.Infrastructure.Persistence;
using System.Text;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// --- Services -------------------------------------------------------------
// Infrastructure brings persistence, repositories, use cases and MQTT ingestion.
builder.Services.AddPlantWatchInfrastructure(builder.Configuration);

// The realtime transport is an API concern, so the adapter is registered here rather than
// in Infrastructure, which must not know SignalR exists.
builder.Services.AddSignalR();
builder.Services.AddScoped<ITelemetryBroadcaster, SignalRTelemetryBroadcaster>();

// Tokens are issued by the deployment's identity provider. PlantWatch validates them but
// deliberately does not mint credentials or store user passwords.
string jwtIssuer = builder.Configuration["Authentication:Jwt:Issuer"]
    ?? throw new InvalidOperationException("Authentication:Jwt:Issuer must be configured.");
string jwtAudience = builder.Configuration["Authentication:Jwt:Audience"]
    ?? throw new InvalidOperationException("Authentication:Jwt:Audience must be configured.");
string jwtSigningKey = builder.Configuration["Authentication:Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Authentication:Jwt:SigningKey must be supplied through a secret store or environment variable.");
byte[] signingKeyBytes = Encoding.UTF8.GetBytes(jwtSigningKey);
if (signingKeyBytes.Length < 32)
{
    throw new InvalidOperationException("Authentication:Jwt:SigningKey must contain at least 32 UTF-8 bytes.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(signingKeyBytes),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = "role",
            NameClaimType = "sub",
        };

        // SignalR browser clients send bearer tokens in the query string for WebSockets/SSE.
        // Read that token only for this hub route; REST APIs still require the Authorization header.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                string? accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken)
                    && context.Request.Path.StartsWithSegments("/hubs/telemetry"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            },
        };
    });

builder.Services.AddAuthorization(options =>
    options.AddPolicy("TelemetryReader", policy => policy
        .RequireAuthenticatedUser()
        .RequireRole("operator", "supervisor", "admin")));

// URL segment, header or query-string versioning; unversioned requests are v1 (ADR 0007).
builder.Services.AddPlantWatchApiVersioning();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // One document per API version; the versioning API explorer tags each operation with
    // its group name ("v1", "v2") and Swashbuckle includes it in the matching document.
    options.SwaggerDoc("v1", new() { Title = "PlantWatch API", Version = "v1", Description = "Deprecated: use v2." });
    options.SwaggerDoc("v2", new() { Title = "PlantWatch API", Version = "v2" });
    options.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Use an access token issued by the configured identity provider.",
    });
    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        [new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Reference = new Microsoft.OpenApi.Models.OpenApiReference
            {
                Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                Id = "Bearer",
            },
        }] = [],
    });
});

// A permissive CORS policy for the planned Angular dashboard in phase 2. It is scoped to a
// named policy so that tightening it for production is a one-line configuration change.
builder.Services.AddCors(options =>
    options.AddPolicy("dashboard", policy => policy
        .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:4200"])
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials()));

builder.Services.AddHealthChecks();

WebApplication app = builder.Build();

// --- Database -------------------------------------------------------------
// Migrate-on-start is guarded by configuration: convenient for `docker compose up`,
// wrong for a multi-instance production rollout. See ADR 0002 and DatabaseOptions.
DatabaseOptions databaseOptions = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;

if (databaseOptions.ApplyMigrationsOnStartup)
{
    using IServiceScope scope = app.Services.CreateScope();
    PlantWatchDbContext db = scope.ServiceProvider.GetRequiredService<PlantWatchDbContext>();

    await db.Database.MigrateAsync();

    if (databaseOptions.SeedDemoMachines && !await db.Machines.AnyAsync())
    {
        db.Machines.AddRange(
            new Machine { Code = "PRESS-01", Name = "Hydraulic press 01", IdealCycleSeconds = 12 },
            new Machine { Code = "LATHE-02", Name = "CNC lathe 02", IdealCycleSeconds = 30 },
            new Machine { Code = "PACK-03", Name = "Packaging line 03", IdealCycleSeconds = 4 });

        await db.SaveChangesAsync();
    }
}

// --- Pipeline -------------------------------------------------------------
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v2/swagger.json", "PlantWatch API v2");
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "PlantWatch API v1 (deprecated)");
    });
}

app.UseCors("dashboard");
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();
app.MapMachineEndpoints();
app.MapHub<TelemetryHub>("/hubs/telemetry").RequireAuthorization("TelemetryReader");

app.Run();

/// <summary>
/// Exposed so that an integration test project can drive the host with
/// <c>WebApplicationFactory&lt;Program&gt;</c> without reflection tricks.
/// </summary>
public partial class Program;
