using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Tarsnezet.Preview;

internal sealed class HttpsShareChannel : IDisposable
{
    private readonly InternetSignaling server;
    private readonly string request;
    private readonly object keyLock = new();
    private byte[]? key;
    private volatile bool closed;
    private int sequence;
    private int mouseSequence;
    private int mouseEventSequence;
    private bool pointerEvents;
    private string? liveSelection;
    private int liveGeneration;
    private int lastLiveFrame;
    private int publishedFrames;
    private bool recovering;

    public HttpsShareChannel(InternetSignaling server, string request)
    {
        this.server = server;
        this.request = request;
    }

    public bool Closed => closed;
    public bool RetryEnabled { get; set; }
    public bool VideoMode { get; set; }
    public bool UserStopped { get; set; }
    public int SentVideoSequence { get; private set; }
    public event Action<int?>? RecoveryChanged;

    public async Task OpenAsync()
    {
        using var exchange = new ECDiffieHellmanCng(256)
        {
            KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash,
            HashAlgorithm = CngAlgorithm.Sha256,
        };
        using var ownKey = exchange.PublicKey;
        var publicKey = Convert.ToBase64String(ownKey.ToByteArray());
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!Closed && DateTime.UtcNow < deadline)
        {
            var response = await ExchangeAsync("hello", new Dictionary<string, object>
            {
                ["public_key"] = publicKey, ["pointer_events"] = VideoMode,
            });
            if (Closed)
                return;
            if (response.public_key is { } peerKey)
            {
                using var remoteKey = CngKey.Import(Convert.FromBase64String(peerKey), CngKeyBlobFormat.EccPublicBlob);
                key = exchange.DeriveKeyMaterial(remoteKey);
                pointerEvents = response.pointer_events;
                return;
            }
            await Task.Delay(450);
        }
        if (!Closed)
            throw new TimeoutException("A társ nem indította el a közvetített képátvitelt.");
    }

    public Task ServeAsync(Func<string, Task<string>> capture) => ServeLaneAsync(capture, mouseLane: false);

    public Task ServeMouseAsync(Func<string, string> handle, Func<bool>? mouseGranted = null) =>
        ServeLaneAsync(command => Task.FromResult(handle(command)), mouseLane: true, mouseGranted: mouseGranted);

    private async Task ServeLaneAsync(Func<string, Task<string>> capture, bool mouseLane, Func<bool>? mouseGranted = null)
    {
        var lastPointerCommand = DateTime.MinValue;
        var eventAfter = 0;
        var pointerBlocked = false;
        var eventFields = mouseLane && pointerEvents ? new Dictionary<string, object>() : null;
        while (!Closed)
        {
            var started = Stopwatch.StartNew();
            if (eventFields is not null)
                eventFields["event_after"] = eventAfter;
            var response = await ExchangeUntilAsync("next", DateTime.UtcNow.AddSeconds(20), eventFields, mouseLane);
            if (Closed)
                return;
            if (eventFields is not null && response.events is { } events)
            {
                foreach (var item in events)
                {
                    if (item.seq <= eventAfter || item.command is null)
                        continue;
                    eventAfter = item.seq;
                    if (started.Elapsed >= TimeSpan.FromSeconds(2) && !item.command.EndsWith(" RELEASE", StringComparison.Ordinal))
                        continue;
                    var result = await capture(item.command);
                    if (result == "MOUSE BLOCKED")
                        pointerBlocked = true;
                    else if (result == "MOUSE OK")
                        pointerBlocked = false;
                }
            }
            if (response.command is { } command)
            {
                if (mouseLane)
                    lastPointerCommand = DateTime.UtcNow;
                if (response.seq <= (mouseLane ? mouseSequence : sequence))
                    throw new IOException("Érvénytelen képsorszám.");
                if (mouseLane)
                    mouseSequence = response.seq;
                else
                    sequence = response.seq;
                var lateMouse = command.StartsWith("MOUSE ", StringComparison.Ordinal)
                    && started.Elapsed >= TimeSpan.FromSeconds(2)
                    && !command.EndsWith(" ASK", StringComparison.Ordinal)
                    && !command.EndsWith(" STATUS", StringComparison.Ordinal)
                    && !command.EndsWith(" STOP", StringComparison.Ordinal)
                    && !command.EndsWith(" RELEASE", StringComparison.Ordinal);
                var frame = response.mouse_expired || lateMouse ? "MOUSE STALE" : await capture(command);
                if (mouseLane && command.EndsWith(" STATUS", StringComparison.Ordinal) && pointerBlocked)
                {
                    if (frame.StartsWith("MOUSE GRANTED ", StringComparison.Ordinal))
                        frame = "MOUSE BLOCKED";
                    pointerBlocked = false;
                }
                if (Closed)
                    return;
                await ExchangeUntilAsync("frame", DateTime.UtcNow.AddSeconds(20), new Dictionary<string, object>
                {
                    ["seq"] = response.seq,
                    ["frame"] = Protect(frame, response.seq, command, mouseLane),
                }, mouseLane);
            }
            else if (!mouseLane && response.live_command is { } liveCommand)
            {
                var frame = await capture("LIVE" + liveCommand.Substring(5));
                if (Closed)
                    return;
                var number = ++publishedFrames;
                await ExchangeUntilAsync("live_publish", DateTime.UtcNow.AddSeconds(8), new Dictionary<string, object>
                {
                    ["generation"] = response.generation, ["seq"] = number,
                    ["frame"] = Protect(frame, number, LiveContext(response.generation, liveCommand), mouseLane: false),
                });
            }
            if (!mouseLane)
                ReportRecovery(null);
            var pointerActive = DateTime.UtcNow - lastPointerCommand < TimeSpan.FromSeconds(2);
            if (mouseLane && VideoMode)
                await Task.Delay(response.command is not null ? 1 : mouseGranted?.Invoke() == true ? 50 : 220);
            else
                await Task.Delay(mouseLane ? (pointerActive ? 180 : 600) : response.live_command is null ? 350 : 230);
        }
    }

    public Task<string> SendAsync(string command) => SendLaneAsync(command, mouseLane: false);

    public Task<string> SendMouseAsync(string command) => SendLaneAsync(command, mouseLane: true);

    public Task<string> SendInteractiveMouseAsync(string command) =>
        pointerEvents && !(command.EndsWith(" ASK", StringComparison.Ordinal) ||
                           command.EndsWith(" STATUS", StringComparison.Ordinal) ||
                           command.EndsWith(" STOP", StringComparison.Ordinal))
            ? QueueMouseEventAsync(command) : SendMouseAsync(command);

    private async Task<string> QueueMouseEventAsync(string command)
    {
        if (Closed)
            return "ENDED";
        await ExchangeUntilAsync("event", DateTime.UtcNow.AddSeconds(2), new Dictionary<string, object>
        {
            ["seq"] = ++mouseEventSequence, ["command"] = command,
        }, mouseLane: true);
        return "MOUSE QUEUED";
    }

    public async Task<string> ReadLiveAsync(string command)
    {
        if (Closed)
            return "ENDED";
        if (liveSelection != command)
        {
            await ExchangeAsync("live_select", new Dictionary<string, object>
            {
                ["generation"] = ++liveGeneration, ["command"] = command,
            });
            liveSelection = command;
            lastLiveFrame = 0;
        }
        var response = await ExchangeAsync("live_fetch", new Dictionary<string, object>
        {
            ["generation"] = liveGeneration, ["seq"] = lastLiveFrame,
        });
        if (Closed)
            return "ENDED";
        if (response.generation != liveGeneration)
        {
            liveSelection = null;
            return "LIVE_WAIT";
        }
        if (response.frame is not { } frame || response.seq <= lastLiveFrame)
            return "LIVE_WAIT";
        var result = Unprotect(frame, response.seq, LiveContext(liveGeneration, command), mouseLane: false);
        lastLiveFrame = response.seq;
        return result;
    }

    private static string LiveContext(int generation, string command) =>
        $"live {generation.ToString(CultureInfo.InvariantCulture)} {command}";

    private async Task<string> SendLaneAsync(string command, bool mouseLane)
    {
        if (Closed || command.StartsWith("END ", StringComparison.Ordinal))
            return "ENDED";
        if (!mouseLane)
            liveSelection = null;

        var seq = mouseLane ? ++mouseSequence : ++sequence;
        var commandFields = new Dictionary<string, object> { ["seq"] = seq, ["command"] = command };
        var deadline = DateTime.UtcNow.AddSeconds(22);
        await ExchangeUntilAsync("command", deadline, commandFields, mouseLane);
        var waitingSince = DateTime.UtcNow;
        if (!RetryEnabled)
            deadline = waitingSince.AddSeconds(10);
        var fetchFields = new Dictionary<string, object> { ["seq"] = seq };
        while (!Closed && DateTime.UtcNow < deadline)
        {
            var response = await ExchangeUntilAsync("fetch", deadline, fetchFields, mouseLane);
            if (Closed)
                return "ENDED";
            if (response.frame is { } encoded)
            {
                var result = Unprotect(encoded, seq, command, mouseLane);
                if (!mouseLane)
                    ReportRecovery(null);
                return result;
            }
            if (!mouseLane && RetryEnabled && DateTime.UtcNow - waitingSince > TimeSpan.FromSeconds(8))
                ReportRecovery(1);
            await Task.Delay(mouseLane ? VideoMode ? 45 : 100 : 350);
        }
        if (Closed)
            return "ENDED";
        throw new TimeoutException("Nem érkezett meg a közvetített képkocka.");
    }

    private string Protect(string frame, int seq, string command, bool mouseLane)
    {
        var isImage = frame.StartsWith("IMAGE ", StringComparison.Ordinal);
        var content = isImage ? Convert.FromBase64String(frame.Substring(6)) : Encoding.UTF8.GetBytes(frame);
        var payload = new byte[content.Length + 1];
        payload[0] = isImage ? (byte)1 : (byte)0;
        Buffer.BlockCopy(content, 0, payload, 1, content.Length);
        return Convert.ToBase64String(Transform(true, payload, seq, command, mouseLane));
    }

    private string Unprotect(string frame, int seq, string command, bool mouseLane)
    {
        try
        {
            var payload = Transform(false, Convert.FromBase64String(frame), seq, command, mouseLane);
            if (payload.Length < 2 || payload[0] > 1)
                throw new IOException("Érvénytelen képadat.");
            return payload[0] == 1 ? "IMAGE " + Convert.ToBase64String(payload, 1, payload.Length - 1)
                : Encoding.UTF8.GetString(payload, 1, payload.Length - 1);
        }
        catch (InvalidCipherTextException)
        {
            throw new CryptographicException("A közvetített kép ellenőrzése sikertelen.");
        }
    }

    private async Task<SignalResponse> ExchangeUntilAsync(string phase, DateTime deadline,
        Dictionary<string, object>? data = null, bool mouseLane = false, bool reportRecovery = true)
    {
        while (true)
        {
            try
            {
                return await ExchangeAsync(phase, data, mouseLane);
            }
            catch (SignalingFailure error) when (RetryEnabled && !Closed && DateTime.UtcNow < deadline &&
                error.DiagnosticCode is 1 or 2 or 403 or 408 or 429 or 500 or 502 or 503 or 504)
            {
                if (!mouseLane && reportRecovery)
                    ReportRecovery(error.DiagnosticCode);
                await Task.Delay(error.DiagnosticCode is 403 or 429 ? 900 : 500);
                if (Closed || DateTime.UtcNow >= deadline)
                    throw;
            }
        }
    }

    private void ReportRecovery(int? cause)
    {
        if (recovering == cause.HasValue || Closed)
            return;
        recovering = cause.HasValue;
        RecoveryChanged?.Invoke(cause);
    }

    private byte[] Transform(bool encrypt, byte[] data, int seq, string command, bool mouseLane)
    {
        const int nonceLength = 12;
        var nonce = new byte[nonceLength];
        if (encrypt)
        {
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(nonce);
        }
        else
        {
            if (data.Length < nonceLength + 16)
                throw new IOException("Hiányos képadat.");
            Buffer.BlockCopy(data, 0, nonce, 0, nonceLength);
        }
        var context = Encoding.ASCII.GetBytes(request + (mouseLane ? " mouse " : " ") +
            seq.ToString(CultureInfo.InvariantCulture) + " " + command);
        KeyParameter secret;
        lock (keyLock)
            secret = new KeyParameter(key ?? throw new IOException("Hiányzó munkamenetkulcs."));
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(encrypt, new AeadParameters(secret, 128, nonce, context));
        var inputOffset = encrypt ? 0 : nonceLength;
        var outputOffset = encrypt ? nonceLength : 0;
        var count = data.Length - inputOffset;
        var output = new byte[outputOffset + cipher.GetOutputSize(count)];
        if (encrypt)
            Buffer.BlockCopy(nonce, 0, output, 0, nonceLength);
        var written = outputOffset + cipher.ProcessBytes(data, inputOffset, count, output, outputOffset);
        cipher.DoFinal(output, written);
        return output;
    }

    public async Task PushVideoAsync(byte[] batch, bool keyStart = false)
    {
        var seq = SentVideoSequence + 1;
        await ExchangeUntilAsync("video_push", DateTime.UtcNow.AddSeconds(15), new Dictionary<string, object>
        {
            ["seq"] = seq, ["frame"] = Convert.ToBase64String(Transform(true, batch, seq, "h264", false)),
            ["key_start"] = keyStart,
        }, reportRecovery: false).ConfigureAwait(false);
        SentVideoSequence = seq;
    }

    public async Task<List<(int Seq, byte[] Batch)>> ReadVideoAsync(int after)
    {
        var response = await ExchangeUntilAsync("video_fetch", DateTime.UtcNow.AddSeconds(15),
            new Dictionary<string, object> { ["seq"] = after, ["batch"] = true }, reportRecovery: false).ConfigureAwait(false);
        var batches = new List<(int, byte[])>();
        if (Closed)
            return batches;
        foreach (var item in response.video_frames ?? (response.frame is null ? Array.Empty<SignalResponse>() : new[] { response }))
        {
            if (item.seq <= after || item.frame is null)
                throw new IOException("Érvénytelen videósorszám.");
            batches.Add((item.seq, Transform(false, Convert.FromBase64String(item.frame), item.seq, "h264", false)));
            after = item.seq;
        }
        return batches;
    }

    private async Task<SignalResponse> ExchangeAsync(string phase, Dictionary<string, object>? data = null, bool mouseLane = false)
    {
        data ??= new Dictionary<string, object>();
        data["request"] = request;
        data["phase"] = phase;
        if (mouseLane)
            data["lane"] = "mouse";
        var response = await server.SendAsync("relay", data);
        if (!response.ok)
        {
            if (response.error == "peer_stopped")
                throw new RelayStoppedByPeerException();
            if (phase == "hello" && response.error == "media")
                throw new SignalingFailure("relay/hello", "a jelzőszerver elutasította a munkamenet kulcsát", 11);
            throw new SignalingFailure("relay/" + phase, response.error switch
            {
                "request" => "a jelzőszerveren a közvetített munkamenet már nem él vagy nem ehhez a társításhoz tartozik",
                "media" => "érvénytelen médiaüzenet",
                "action" => "a jelzőszerver nem támogatja a közvetítést",
                _ => "a jelzőszerver elutasította a közvetítési műveletet",
            }, 7);
        }
        return response;
    }

    public void Dispose()
    {
        if (Closed)
            return;
        closed = true;
        lock (keyLock)
        {
            if (key is not null)
            {
                Array.Clear(key, 0, key.Length);
                key = null;
            }
        }
        _ = EndAsync();
    }

    private async Task EndAsync()
    {
        try { await ExchangeAsync("end", new Dictionary<string, object> { ["user_stopped"] = UserStopped }); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }
}

internal sealed class RelayStoppedByPeerException : IOException
{
}
