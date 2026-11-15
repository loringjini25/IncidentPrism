using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Persistence.Analysis;
using IncidentPrism.Infrastructure.Persistence.Knowledge;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Persistence.Incidents;
using IncidentPrism.Infrastructure.Persistence.SqlLogs;

namespace IncidentPrism.Infrastructure.Persistence;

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
