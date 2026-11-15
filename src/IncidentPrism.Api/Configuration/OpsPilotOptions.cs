namespace IncidentPrism.Api.Configuration;

public sealed class OpsPilotOptions
{
    public const string SectionName = "OpsPilot";
    public const string ServiceNameValidationMessage = "OpsPilot:ServiceName must contain 1 to 100 characters.";

    public string ServiceName { get; init; } = string.Empty;

    public static bool HasValidServiceName(OpsPilotOptions options) =>
        !string.IsNullOrWhiteSpace(options.ServiceName) && options.ServiceName.Length <= 100;
}
