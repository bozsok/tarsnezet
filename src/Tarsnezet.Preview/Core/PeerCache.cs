using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Tarsnezet.Preview.Core;

internal sealed class PeerCacheData
{
    public string? PeerKey { get; set; }
    public MonitorSummary[]? Displays { get; set; }
    public int? LastLatencyMs { get; set; }
    public string? LastCodec { get; set; }
}

internal static class PeerCache
{
    private static string CachePath(string dataDirectory, string endpoint, string peerKey)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(endpoint + "\n" + peerKey));
        var file = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() + ".json";
        return Path.Combine(dataDirectory, "peer-cache", file);
    }

    public static PeerCacheData? Load(string dataDirectory, string? endpoint, string? peerKey)
    {
        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(peerKey))
            return null;
        try
        {
            var path = CachePath(dataDirectory, endpoint!, peerKey!);
            if (!File.Exists(path))
                return null;
            var json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 8 };
            return json.Deserialize<PeerCacheData>(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public static void Save(string dataDirectory, string? endpoint, string? peerKey, PeerCacheData data)
    {
        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(peerKey))
            return;
        try
        {
            var path = CachePath(dataDirectory, endpoint!, peerKey!);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            data.PeerKey = peerKey;
            var json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 8 };
            File.WriteAllText(path, json.Serialize(data), Encoding.UTF8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
