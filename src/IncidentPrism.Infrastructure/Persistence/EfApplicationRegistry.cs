using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class EfApplicationRegistry(OpsPilotDbContext database) : IApplicationRegistry
{
    public Task<long?> FindActiveScopeIdAsync(
        string normalizedSlug, string normalizedEnvironmentCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(database.Database.GetConnectionString()))
        {
            throw new InvalidOperationException("Configure ConnectionStrings:OpsPilot before querying the registry.");
        }

        return database.ApplicationEnvironments
            .Where(scope => scope.Application.Slug == normalizedSlug
                && scope.Application.ArchivedUtc == null
                && scope.Environment.Code == normalizedEnvironmentCode)
            .Select(scope => (long?)scope.ApplicationEnvironmentId)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
