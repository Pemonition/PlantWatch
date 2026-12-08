using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using PlantWatch.Application.Abstractions;
using PlantWatch.Domain.Machines;
using PlantWatch.Infrastructure.Messaging;

namespace PlantWatch.Api.Tests.Infrastructure;

/// <summary>
/// The real API host in memory, with the database and the broker taken out: repositories are
/// in-memory doubles, migrations are off and the MQTT subscriber is not started.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string TestIssuer = "plantwatch-api-tests";
    public const string TestAudience = "plantwatch-dashboard-tests";
    public const string TestSigningKey = "test-only-signing-key-at-least-32-bytes-long";

    static ApiFactory()
    {
        // Minimal hosting reads WebApplicationBuilder configuration before the test server's
        // ConfigureWebHost callback runs. These test-only values are process-scoped so the API
        // can validate its JWT options while the test host is bootstrapped.
        Environment.SetEnvironmentVariable("Authentication__Jwt__Issuer", TestIssuer);
        Environment.SetEnvironmentVariable("Authentication__Jwt__Audience", TestAudience);
        Environment.SetEnvironmentVariable("Authentication__Jwt__SigningKey", TestSigningKey);
    }

    /// <summary>Machines every test sees.</summary>
    public static readonly IReadOnlyList<Machine> SeedMachines =
    [
        new() { Code = "PRESS-01", Name = "Hydraulic press 01", IdealCycleSeconds = 12 },
        new() { Code = "LATHE-02", Name = "CNC lathe 02", IdealCycleSeconds = 30 },
    ];

    public HttpClient CreateAuthenticatedClient(string role = "operator")
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", CreateAccessToken(role));
        return client;
    }

    public string CreateAccessToken(string role)
    {
        SigningCredentials credentials = new(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey)),
            SecurityAlgorithms.HmacSha256);
        JwtSecurityToken token = new(
            issuer: TestIssuer,
            audience: TestAudience,
            claims: [new Claim("sub", "integration-test-user"), new Claim("role", role)],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Development also exercises the Swagger registration, so a broken OpenAPI setup
        // (for example two versions colliding on one path) fails a test, not a demo.
        builder.UseEnvironment(Environments.Development);

        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ApplyMigrationsOnStartup"] = "false",
            ["Database:SeedDemoMachines"] = "false",
            ["Authentication:Jwt:Issuer"] = TestIssuer,
            ["Authentication:Jwt:Audience"] = TestAudience,
            ["Authentication:Jwt:SigningKey"] = TestSigningKey,
        }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMachineRepository>();
            services.RemoveAll<IReadingRepository>();
            services.AddSingleton<IMachineRepository>(new InMemoryMachineRepository(SeedMachines));
            services.AddSingleton<IReadingRepository, EmptyReadingRepository>();

            ServiceDescriptor? mqtt = services.FirstOrDefault(d => d.ImplementationType == typeof(MqttIngestionService));
            if (mqtt is not null)
            {
                services.Remove(mqtt);
            }
        });
    }
}

internal sealed class InMemoryMachineRepository(IReadOnlyList<Machine> machines) : IMachineRepository
{
    public Task<IReadOnlyList<Machine>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(machines);

    public Task<Machine?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        Task.FromResult(machines.FirstOrDefault(m => m.Code == code));

    public Task AddAsync(Machine machine, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API tests are read-only.");

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class EmptyReadingRepository : IReadingRepository
{
    public Task AddAsync(SensorReading reading, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The API tests are read-only.");

    public Task<IReadOnlyList<SensorReading>> GetForPeriodAsync(
        Guid machineId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SensorReading>>([]);

    public Task<IReadOnlyList<SensorReading>> GetLatestAsync(
        Guid machineId, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SensorReading>>([]);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
