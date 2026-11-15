using IncidentPrism.Api.Configuration;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class OpsPilotOptionsTests
{
    [Theory]
    [InlineData("OpsPilot API", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void ServiceNameMustContainVisibleText(string serviceName, bool expected)
    {
        var options = new OpsPilotOptions { ServiceName = serviceName };

        Assert.Equal(expected, OpsPilotOptions.HasValidServiceName(options));
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void ServiceNameHasALengthLimit(int length, bool expected)
    {
        var options = new OpsPilotOptions { ServiceName = new string('a', length) };

        Assert.Equal(expected, OpsPilotOptions.HasValidServiceName(options));
    }
}
