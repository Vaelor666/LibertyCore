using LibertyCore.Shared.World;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Dependency injection registration helpers for LibertyCore persistence services.
/// </summary>
public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddLibertyCorePersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string? explicitPostgresConnectionString = null)
    {
        services.AddSingleton<ICharacterRepository>(sp =>
        {
            string? conn = ResolveConnectionString(configuration, explicitPostgresConnectionString);
            ILogger<HybridCharacterRepository> logger =
                sp.GetRequiredService<ILogger<HybridCharacterRepository>>();

            return new HybridCharacterRepository(conn, warnLogger: msg => logger.LogWarning("{Message}", msg));
        });

        services.AddSingleton<IGameDataRepository>(sp =>
        {
            string? devOverrideDir = configuration["World:DevDataOverrideDir"];
            string? envName = configuration["DOTNET_ENVIRONMENT"]
                ?? configuration["ASPNETCORE_ENVIRONMENT"]
                ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
            bool isDevelopment = string.Equals(envName, "Development", StringComparison.OrdinalIgnoreCase);

            ILogger<EmbeddedJsonCatalogLoader> logger =
                sp.GetRequiredService<ILogger<EmbeddedJsonCatalogLoader>>();

            return new EmbeddedJsonCatalogLoader(
                devDataOverrideDir: devOverrideDir,
                isDevelopment: isDevelopment,
                infoLogger: msg => logger.LogInformation("{Message}", msg),
                warnLogger: msg => logger.LogWarning("{Message}", msg));
        });

        return services;
    }

    public static string? ResolveConnectionString(IConfiguration configuration, string? explicitPostgresConnectionString = null) =>
        !string.IsNullOrWhiteSpace(explicitPostgresConnectionString)
            ? explicitPostgresConnectionString
            : FirstNonEmpty(
                configuration.GetConnectionString("DefaultConnection"),
                configuration.GetConnectionString("Postgres"),
                configuration.GetConnectionString("PostgreSQL"));

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
