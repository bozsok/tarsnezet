using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Tarsnezet.Preview.Core;

internal sealed class UpdateManifest
{
    public string? version { get; set; }
    public string? file { get; set; }
    public string? sha256 { get; set; }
}

internal sealed class AvailableUpdate
{
    public string Version { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public Uri DownloadUri { get; set; } = null!;
}

internal static class AppUpdater
{
    private static readonly Regex FileNamePattern = new(@"^[A-Za-z0-9._-]+\.exe$", RegexOptions.Compiled);
    private static readonly Regex Sha256Pattern = new(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    public static bool TryManifestUri(string? serverAddress, out Uri manifestUri)
    {
        manifestUri = null!;
        if (string.IsNullOrWhiteSpace(serverAddress) || !InternetSignaling.TryEndpoint(serverAddress!.Trim(), out var endpoint))
            return false;
        manifestUri = new Uri(endpoint, "latest.json");
        return true;
    }

    public static async Task<AvailableUpdate?> CheckForUpdateAsync(string? serverAddress, string currentVersion, CancellationToken cancellation = default)
    {
        if (!TryManifestUri(serverAddress, out var manifestUri))
            return null;

        using var http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = !manifestUri.IsLoopback,
        })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 16 * 1024,
        };

        var separator = string.IsNullOrEmpty(manifestUri.Query) ? "?" : "&";
        var requestUri = new Uri(manifestUri.AbsoluteUri + separator + "t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var response = await http.GetAsync(requestUri, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024, RecursionLimit = 4 };
        var manifest = json.Deserialize<UpdateManifest>(content);
        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.version) ||
            string.IsNullOrWhiteSpace(manifest.file) ||
            string.IsNullOrWhiteSpace(manifest.sha256))
            return null;

        var version = manifest.version!.Trim();
        var file = manifest.file!.Trim();
        var sha = manifest.sha256!.Trim().ToLowerInvariant();

        if (!FileNamePattern.IsMatch(file) || !Sha256Pattern.IsMatch(sha))
            return null;

        if (!IsNewerVersion(version, currentVersion))
            return null;

        var downloadUri = new Uri(manifestUri, file);
        if (!string.Equals(downloadUri.Host, manifestUri.Host, StringComparison.OrdinalIgnoreCase) ||
            downloadUri.Scheme != manifestUri.Scheme)
            return null;

        return new AvailableUpdate
        {
            Version = version,
            FileName = file,
            Sha256 = sha,
            DownloadUri = downloadUri,
        };
    }

    public static async Task<string> DownloadAndVerifyAsync(AvailableUpdate update, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Tarsnezet-Update");
        Directory.CreateDirectory(tempDir);
        var targetPath = Path.Combine(tempDir, update.FileName);

        using var http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = !update.DownloadUri.IsLoopback,
        })
        {
            Timeout = TimeSpan.FromMinutes(3),
        };

        using var response = await http.GetAsync(update.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer, 0, read, cancellation).ConfigureAwait(false);
                received += read;
                if (totalBytes is > 0)
                    progress?.Report((int)Math.Min(100, received * 100 / totalBytes.Value));
            }
        }

        var actualHash = ComputeSha256(targetPath);
        if (!string.Equals(actualHash, update.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(targetPath); } catch { }
            throw new InvalidDataException("A letöltött frissítőfájl ellenőrzőösszege (SHA-256) nem egyezik.");
        }

        return targetPath;
    }

    public static void LaunchSilentInstaller(string installerPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SILENT /CLOSEAPPLICATIONS /NORESTART",
            UseShellExecute = true,
        });
    }

    internal static bool IsNewerVersion(string remote, string current)
    {
        if (!TryParseSemVer(remote, out var rCore, out var rPre) ||
            !TryParseSemVer(current, out var cCore, out var cPre))
            return false;

        var cmp = rCore.CompareTo(cCore);
        if (cmp != 0)
            return cmp > 0;

        // Ha az alapszám egyezik: a stabil kiadás (üres pre-release) újabb, mint a preview
        if (string.IsNullOrEmpty(rPre) && !string.IsNullOrEmpty(cPre))
            return true;
        if (!string.IsNullOrEmpty(rPre) && string.IsNullOrEmpty(cPre))
            return false;
        return string.CompareOrdinal(rPre, cPre) > 0;
    }

    private static bool TryParseSemVer(string text, out Version core, out string preRelease)
    {
        core = new Version(0, 0, 0);
        preRelease = "";
        var clean = text.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        var corePart = dash >= 0 ? clean.Substring(0, dash) : clean;
        preRelease = dash >= 0 ? clean.Substring(dash + 1) : "";
        return Version.TryParse(corePart, out core);
    }

    private static string ComputeSha256(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        var hash = sha.ComputeHash(stream);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}
