using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.SqlClient;

namespace IncidentPrism.Api.Configuration;

internal static class HostingSetup
{
    public static void AddDeploymentSettings(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        foreach (var key in new[] { "ConnectionStrings:OpsPilot", "ConnectionStrings:SlNewLogs", "Authentication:Oidc:ClientSecret",
            "Telemetry:Seq:ReadKey", "Telemetry:Collector:Token", "Analysis:OpenAiApiKey", "Hosting:KeyCertificatePassword" })
        {
            if (config[key + "File"] is not { Length: > 0 } path) continue;
            if (key == "Authentication:Oidc:ClientSecret" && !config.GetValue<bool>("Authentication:Oidc:Enabled")) continue;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 0 or > 16384) throw new IOException();
                config[key] = File.ReadAllText(path).TrimEnd('\r', '\n');
                if (string.IsNullOrWhiteSpace(config[key])) throw new IOException();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new InvalidOperationException($"The mounted secret for {key} cannot be loaded.");
            }
        }

        var deployment = config.GetValue<bool>("Hosting:Deployment");
        var proxy = config["Hosting:TrustedProxy"];
        if (deployment && (string.IsNullOrWhiteSpace(proxy) ||
            string.IsNullOrWhiteSpace(config["Hosting:KeyRingPath"]) ||
            string.IsNullOrWhiteSpace(config["Hosting:KeyCertificatePath"]) ||
            string.IsNullOrWhiteSpace(config.GetConnectionString("OpsPilot")) ||
            string.IsNullOrWhiteSpace(config["Telemetry:Seq:Url"]) ||
            string.IsNullOrWhiteSpace(config["Telemetry:Collector:Url"]) ||
            config["AllowedHosts"] is null or "*" or ""))
            throw new InvalidOperationException("Deployment requires an explicit host, trusted proxy, key ring certificate, SQL and telemetry configuration.");

        if (deployment)
        {
            try
            {
                var sql = new SqlConnectionStringBuilder(config.GetConnectionString("OpsPilot"));
                if (string.IsNullOrWhiteSpace(sql.DataSource) || string.IsNullOrWhiteSpace(sql.InitialCatalog) ||
                    !string.IsNullOrEmpty(sql.AttachDBFilename) || sql.Encrypt == SqlConnectionEncryptOption.Optional)
                    throw new ArgumentException();
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("Deployment SQL requires an explicit server, database and encrypted transport.");
            }
        }

        if (config["Hosting:KeyRingPath"] is { Length: > 0 } ring)
        {
            var protection = builder.Services.AddDataProtection().SetApplicationName("OpsPilot")
                .PersistKeysToFileSystem(new DirectoryInfo(ring));
            if (config["Hosting:KeyCertificatePath"] is { Length: > 0 } certificate)
            {
                try
                {
                    var current = X509CertificateLoader.LoadPkcs12FromFile(certificate,
                        config["Hosting:KeyCertificatePassword"], X509KeyStorageFlags.EphemeralKeySet);
                    if (!current.HasPrivateKey) throw new InvalidOperationException();
                    protection.ProtectKeysWithCertificate(current).UnprotectKeysWithAnyCertificate(current);
                }
                catch (Exception error) when (error is IOException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
                {
                    throw new InvalidOperationException("The data-protection certificate could not be loaded.");
                }
            }
        }
        else
        {
            // ASP.NET Core's default discriminator was the original checkout's API content root.
            var contentRoot = Path.TrimEndingDirectorySeparator(builder.Environment.ContentRootPath);
            if (Path.GetFileName(contentRoot).Equals("IncidentPrism.Api", StringComparison.OrdinalIgnoreCase))
            {
                var originalRoot = Path.Combine(Path.GetDirectoryName(contentRoot)!, "OpsPilot.Api");
                builder.Services.AddDataProtection().SetApplicationName(originalRoot + Path.DirectorySeparatorChar);
            }
        }

        builder.Services.AddHttpsRedirection(options => options.HttpsPort = config.GetValue("Hosting:HttpsPort", 443));
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            if (builder.Environment.IsDevelopment() && proxy is null) return;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            // An empty list would trust any proxy. Retain a non-routable placeholder when forwarding is disabled.
            options.KnownProxies.Add(IPAddress.None);
            if (proxy is null) return;
            if (!IPAddress.TryParse(proxy, out var address) || address.Equals(IPAddress.Any) ||
                address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.None))
                throw new InvalidOperationException("Hosting:TrustedProxy must be the address of the immediate reverse proxy.");
            options.KnownProxies.Add(address);
        });
    }

    public static void UseDeploymentHeaders(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.XFrameOptions = "DENY";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (app.Environment.IsDevelopment() && context.Request.Path.StartsWithSegments("/openapi"))
                headers.CacheControl = "no-store";
            if (!app.Environment.IsDevelopment())
                headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                    "img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; connect-src 'self'; form-action 'self'";
            await next(context);
        });
    }
}
