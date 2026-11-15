using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpsPilot.Application.Access;
using OpsPilot.Application.Analysis;
using OpsPilot.Application.Knowledge;
using OpsPilot.Infrastructure.Persistence.Analysis;
using OpsPilot.Infrastructure.Persistence.Knowledge;
using OpsPilot.Application.Incidents;
using OpsPilot.Application.Registry;
using OpsPilot.Application.Telemetry;
using OpsPilot.Infrastructure.Persistence.Incidents;
using OpsPilot.Infrastructure.Persistence.SqlLogs;

namespace OpsPilot.Infrastructure.Persistence;

public static class PersistenceRegistration
{
    public static IServiceCollection AddOpsPilotPersistence(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<OpsPilotDbContext>(options =>
        {
            var connectionString = configuration.GetConnectionString("OpsPilot");
            options.UseSqlServer(string.IsNullOrWhiteSpace(connectionString) ? null : connectionString, sql =>
            {
                sql.UseCompatibilityLevel(160);
                sql.CommandTimeout(30);
            });
        });
        services.AddScoped<IApplicationRegistry, EfApplicationRegistry>();
        services.AddScoped<IServiceRegistry, EfServiceRegistry>();
        services.AddScoped<IIncidentStore, EfIncidents>();
        services.AddScoped<EfAnalysisStore>();
        services.AddScoped<IAnalysisStore>(provider => provider.GetRequiredService<EfAnalysisStore>());
        services.AddScoped<IInvestigationStore>(provider => provider.GetRequiredService<EfAnalysisStore>());
        services.AddScoped<IKnowledgeStore, EfKnowledgeStore>();
        services.AddScoped<IDetectionStore, EfDetectionStore>();
        services.AddScoped<ISqlLogStore, EfSqlLogStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EfRegistryManagement>();
        services.AddScoped<IRegistryManagementStore>(provider => provider.GetRequiredService<EfRegistryManagement>());
        services.AddScoped<IRegistryIdentityStore>(provider => provider.GetRequiredService<EfRegistryManagement>());
        return services;
    }
}
