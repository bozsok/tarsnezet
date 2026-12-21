using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Tarsnezet.Preview;

internal sealed class InternetSignaling : IDisposable
{
    private const int MaxJsonLength = 530000;
    private readonly HttpClient http;
    private readonly Uri endpoint;
    private readonly string key;
    private readonly string presenceSession = Guid.NewGuid().ToString("N");
    public bool LocalEndpoint => endpoint.IsLoopback;

    public InternetSignaling(Uri endpoint, string key)
        : this(endpoint, key, !endpoint.IsLoopback, TimeSpan.FromSeconds(8))
    {
    }

    internal InternetSignaling(Uri endpoint, string key, bool useProxy, TimeSpan timeout)
    {
        if (!TryEndpoint(endpoint.AbsoluteUri, out _))
            throw new ArgumentException("A külső jelzőszerverhez HTTPS-cím szükséges.", nameof(endpoint));
        this.endpoint = endpoint;
        this.key = key;
        http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = useProxy,
            MaxConnectionsPerServer = 6,
        }) { Timeout = timeout, MaxResponseContentBufferSize = MaxJsonLength };
    }

    public string Endpoint => endpoint.AbsoluteUri;

    public static bool TryEndpoint(string address, out Uri endpoint)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out endpoint) &&
               endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0 &&
               (endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp));
    }

    public static string LoadIdentity(Uri endpoint, string directory)
    {
        Directory.CreateDirectory(directory);
        using var hash = SHA256.Create();
        var name = Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)));
        var file = Path.Combine(directory, name + ".key");
        if (File.Exists(file))
            return Hex(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));

        var key = new byte[32];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(key);
        var protectedKey = ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
        try
        {
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(protectedKey, 0, protectedKey.Length);
            return Hex(key);
        }
        catch (IOException) when (File.Exists(file))
        {
            return Hex(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));
        }
    }

    public Task<SignalResponse> SendAsync(string action, Dictionary<string, object>? arguments = null) =>
        SendCoreAsync(action, arguments, CancellationToken.None);

    public async Task NotifyDepartureAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        try { await SendCoreAsync("leave", null, timeout.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task<SignalResponse> SendCoreAsync(string action, Dictionary<string, object>? arguments,
        CancellationToken cancellationToken)
    {
        var data = arguments is null ? new Dictionary<string, object>() : new Dictionary<string, object>(arguments);
        data["action"] = action;
        data["key"] = key;
        data["presence_session"] = presenceSession;
        var json = new JavaScriptSerializer { MaxJsonLength = MaxJsonLength, RecursionLimit = 12 };
        using var body = new StringContent(json.Serialize(data), Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.PostAsync(endpoint, body, cancellationToken).ConfigureAwait(false);
            var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var code = TryReadError(json, content);
                throw new SignalingFailure(action, $"HTTP {(int)response.StatusCode}{code}", (int)response.StatusCode);
            }

            try
            {
                return json.Deserialize<SignalResponse>(content)
                    ?? throw new SignalingFailure(action, "üres válasz", 3);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new SignalingFailure(action, "a válasz formátuma érvénytelen", 3);
            }
        }
        catch (TaskCanceledException)
        {
            throw new SignalingFailure(action, "HTTPS-időtúllépés vagy megszakítás", 1);
        }
        catch (HttpRequestException error)
        {
            var networkStatus = FindNetworkStatus(error);
            throw new SignalingFailure(action, networkStatus is null ? "HTTPS-kapcsolati hiba" : $"HTTPS-kapcsolati hiba ({networkStatus})", 2);
        }
    }

    private static string TryReadError(JavaScriptSerializer json, string content)
    {
        try
        {
            var code = json.Deserialize<SignalResponse>(content)?.error;
            return code is "server" or "setup" or "https" or "method" or "body" ? $" ({code})" : "";
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return "";
        }
    }

    private static string? FindNetworkStatus(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is WebException web)
                return web.Status.ToString();
        }
        return null;
    }

    private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

    public void Dispose() => http.Dispose();
}

internal sealed class SignalingFailure : IOException
{
    public SignalingFailure(string action, string reason, int diagnosticCode = 6)
        : base($"Jelzőszerver · {action} · {reason}") => DiagnosticCode = diagnosticCode;

    public int DiagnosticCode { get; }
}

internal sealed class SignalResponse
{
    public bool ok { get; set; }
    public string? error { get; set; }
    public string? peer { get; set; }
    public string? peer_id { get; set; }
    public MonitorSummary[]? peer_displays { get; set; }
    public bool online { get; set; }
    public SignalPeer[]? peers { get; set; }
    public string? code { get; set; }
    public string? request { get; set; }
    public string? offer { get; set; }
    public string? answer { get; set; }
    public bool relay { get; set; }
    public bool sharp { get; set; }
    public bool retry { get; set; }
    public bool mouse { get; set; }
    public bool fast_mouse { get; set; }
    public bool live_view { get; set; }
    public bool h264 { get; set; }
    public bool h264_https { get; set; }
    public bool h264_monitors { get; set; }
    public bool p2p { get; set; }
    public string? live_command { get; set; }
    public int generation { get; set; }
    public bool mouse_expired { get; set; }
    public bool pointer_events { get; set; }
    public SignalResponse[]? events { get; set; }
    public SignalResponse[]? video_frames { get; set; }
    public string? public_key { get; set; }
    public int seq { get; set; }
    public string? command { get; set; }
    public string? frame { get; set; }
    public string[]? diagnostic_log { get; set; }
    public string[]? peer_diagnostic_log { get; set; }
    public SignalRequest[]? requests { get; set; }
}

internal sealed class SignalPeer
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public bool online { get; set; }
    public MonitorSummary[]? displays { get; set; }
}

internal sealed class MonitorSummary
{
    public int number { get; set; }
    public int width { get; set; }
    public int height { get; set; }
    public bool primary { get; set; }
}

internal sealed class SignalRequest
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string? peer_id { get; set; }
    public string kind { get; set; } = "";
    public string status { get; set; } = "";
    public bool incoming { get; set; }
    public bool media { get; set; }
    public bool relay { get; set; }
    public bool relay_viewer_ready { get; set; }
    public bool sharp { get; set; }
    public bool retry { get; set; }
    public bool mouse { get; set; }
    public bool fast_mouse { get; set; }
    public bool live_view { get; set; }
    public bool h264 { get; set; }
    public bool h264_offered { get; set; }
    public bool h264_https { get; set; }
    public bool h264_https_offered { get; set; }
    public bool h264_monitors { get; set; }
    public bool h264_monitors_offered { get; set; }
    public bool p2p { get; set; }
    public bool p2p_offered { get; set; }
}
