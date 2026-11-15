namespace IncidentPrism.Application.Registry;

public sealed class ApplicationEnvironment
{
    public long ApplicationEnvironmentId { get; private set; }
    public long ApplicationId { get; private set; }
    public long EnvironmentId { get; private set; }
    public MonitoredApplication Application { get; private set; } = null!;
    public DeploymentEnvironment Environment { get; private set; } = null!;

    public ApplicationEnvironment(long applicationId, long environmentId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(applicationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(environmentId);

        ApplicationId = applicationId;
        EnvironmentId = environmentId;
    }
}
