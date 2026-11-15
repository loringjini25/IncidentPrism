using System.Text.RegularExpressions;

namespace IncidentPrism.Application.Registry;

internal static partial class RegistryIdentifier
{
    public const int MaxLength = 64;

    public static string Normalize(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length > MaxLength || !IdentifierPattern().IsMatch(normalized))
        {
            throw new ArgumentException(
                "Use 1 to 64 ASCII letters or digits, with single hyphens between segments.",
                parameterName);
        }

        return normalized;
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex IdentifierPattern();
}
