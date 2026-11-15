using IncidentPrism.Application.Registry;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class RegistryTests
{
    [Theory]
    [InlineData(" Payments-API ", "payments-api")]
    [InlineData("QA2", "qa2")]
    public void IdentifiersAreNormalized(string input, string expected)
    {
        Assert.Equal(expected, new MonitoredApplication(input, "Payments API").Slug);
        Assert.Equal(expected, new DeploymentEnvironment(input, "Quality assurance").Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("api--worker")]
    [InlineData("-api")]
    [InlineData("api-")]
    [InlineData("api worker")]
    [InlineData("café")]
    public void InvalidIdentifiersAreRejected(string input)
    {
        Assert.Throws<ArgumentException>(() => new MonitoredApplication(input, "Payments API"));
        Assert.Throws<ArgumentException>(() => new DeploymentEnvironment(input, "Quality assurance"));
    }

    [Fact]
    public void ArchivalRecordsTheFirstTimestampInUtc()
    {
        var application = new MonitoredApplication("payments", " Payments API ");
        var archivedAt = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.FromHours(1));

        application.Archive(archivedAt);
        application.Archive(archivedAt.AddHours(1));

        Assert.Equal("Payments API", application.DisplayName);
        Assert.Equal(archivedAt.UtcDateTime, application.ArchivedUtc);
        Assert.Equal(DateTimeKind.Utc, application.ArchivedUtc!.Value.Kind);
    }
}
