using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IncidentPrism.Api.Configuration;

internal static class WindowsLocalProfile
{
    public static void AddWindowsLocalProfile(this WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment() || !builder.Configuration.GetValue<bool>("OpsPilot:UseWindowsLocalProfile"))
            return;
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("The IncidentPrism Windows Local launch profile requires Windows.");

        var profilePath = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath,
            "../../artifacts/windows-local/profile.local"));
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(profilePath));
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Oidc:ClientSecret"] = ReadSecret(document.RootElement, "OidcClientSecret"),
                ["Telemetry:Seq:ReadKey"] = ReadSecret(document.RootElement, "SeqRead"),
                ["Telemetry:Collector:Token"] = ReadSecret(document.RootElement, "Relay")
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            CryptographicException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                "Could not load the protected IncidentPrism local profile. Run deploy/local/setup-local.ps1 as the same Windows user.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string ReadSecret(JsonElement profile, string name)
    {
        // PowerShell ConvertFrom-SecureString stores Windows DPAPI ciphertext as hex over UTF-16 text.
        var encrypted = Convert.FromHexString(profile.GetProperty(name).GetString() ?? "");
        var cleartext = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            var value = Encoding.Unicode.GetString(cleartext);
            return !string.IsNullOrWhiteSpace(value) ? value : throw new FormatException();
        }
        finally { CryptographicOperations.ZeroMemory(cleartext); }
    }
}
