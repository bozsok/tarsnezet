using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace Tarsnezet.Preview;

internal sealed class DirectShareChannel : IDisposable
{
    private const string ChannelLabel = "tarsnezet-picture-v1";
    private const int ChunkLength = 48 * 1024;
    private const int MaxResponseLength = 256 * 1024;
    private const int MaxCommandLength = 160;
    private readonly RTCPeerConnection connection;
    private readonly TaskCompletionSource<RTCDataChannel> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<int, Response> replies = new();
    private readonly Func<string, Task<string>>? handle;
    private int sequence;
    private int ended;

    public DirectShareChannel(Func<string, Task<string>>? handle = null)
        : this(handle, false, null, false)
    {
    }

    public DirectShareChannel(Func<string, Task<string>>? handle, bool video, Action<byte[]>? receive, bool local)
    {
        this.handle = handle;
        connection = new RTCPeerConnection(new RTCConfiguration
        {
            X_BindAddress = local ? IPAddress.Loopback : null,
            X_ICEIncludeAllInterfaceAddresses = !local,
        });
        if (video)
        {
            var format = new VideoFormat(VideoCodecsEnum.H264, 102, 90000,
                "packetization-mode=1;profile-level-id=42e028;level-asymmetry-allowed=1");
            connection.addTrack(new MediaStreamTrack(format,
                receive is null ? MediaStreamStatusEnum.SendOnly : MediaStreamStatusEnum.RecvOnly));
            if (receive is not null)
                connection.OnVideoFrameReceived += (_, _, payload, codec) =>
                {
                    if (!Closed && codec.Codec == VideoCodecsEnum.H264)
                        receive(payload);
                };
        }
        connection.ondatachannel += channel =>
        {
            if (this.handle is not null && channel.label == ChannelLabel)
                Attach(channel);
            else
                channel.close();
        };
        connection.onconnectionstatechange += state =>
        {
            if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                Fail();
        };
    }

    public bool Closed => Volatile.Read(ref ended) != 0;

    public void SendVideo(byte[] frame)
    {
        if (!Closed)
            connection.SendVideo(90000 / GStreamerVideo.FrameRate, frame);
    }
    public string DiagnosticState =>
        $"ICE={connection.iceConnectionState}; WebRTC={connection.connectionState}; Adatcsatorna={(ready.Task.Status == TaskStatus.RanToCompletion ? "nyitva" : "nem nyílt meg")}";

    public async Task<string> CreateOfferAsync()
    {
        Attach(await connection.createDataChannel(ChannelLabel).ConfigureAwait(false));
        var offer = await Task.Run(() => connection.createOffer(new RTCOfferOptions
        {
            X_WaitForIceGatheringToComplete = true,
        })).ConfigureAwait(false);
        await connection.setLocalDescription(offer).ConfigureAwait(false);
        return offer.sdp;
    }

    public async Task<string> CreateAnswerAsync(string offer)
    {
        SetRemote(RTCSdpType.offer, offer);
        var answer = await Task.Run(() => connection.createAnswer(new RTCAnswerOptions
        {
            X_WaitForIceGatheringToComplete = true,
        })).ConfigureAwait(false);
        await connection.setLocalDescription(answer).ConfigureAwait(false);
        return answer.sdp;
    }

    public void SetAnswer(string answer) => SetRemote(RTCSdpType.answer, answer);

    private void SetRemote(RTCSdpType type, string sdp)
    {
        var result = connection.setRemoteDescription(new RTCSessionDescriptionInit { type = type, sdp = sdp });
        if (result != SetDescriptionResultEnum.OK)
            throw new DirectShareFailure($"Érvénytelen WebRTC-adat ({type}, {result}).");
    }

    public async Task WaitReadyAsync()
    {
        if (await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(false) != ready.Task)
            throw new DirectShareFailure("A közvetlen adatcsatorna nem nyílt meg időben.");
        try
        {
            await ready.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new DirectShareFailure("A WebRTC lezárta az adatcsatorna megnyitását.");
        }
    }

    public async Task<string> SendAsync(string command)
    {
        if (Closed || ready.Task.Status != TaskStatus.RanToCompletion)
            throw new IOException("A képátvitel lezárult.");
        var number = Interlocked.Increment(ref sequence);
        var completion = new Response();
        replies[number] = completion;
        try
        {
            ready.Task.Result.send($"Q {number} {command}");
            var response = completion.Completion.Task;
            if (await Task.WhenAny(response, Task.Delay(TimeSpan.FromSeconds(6))).ConfigureAwait(false) != response)
                throw new TimeoutException("Nem érkezett válasz a másik géptől.");
            return await response.ConfigureAwait(false);
        }
        finally
        {
            replies.TryRemove(number, out _);
        }
    }

    private void Attach(RTCDataChannel channel)
    {
        channel.onmessage += (_, _, bytes) =>
        {
            if (bytes.Length <= ChunkLength + 32)
                _ = ReceiveAsync(channel, Encoding.UTF8.GetString(bytes));
        };
        channel.onopen += () => ready.TrySetResult(channel);
        channel.onclose += Fail;
        if (channel.readyState == RTCDataChannelState.open)
            ready.TrySetResult(channel);
    }

    private async Task ReceiveAsync(RTCDataChannel channel, string message)
    {
        var parts = message.Split(new[] { ' ' }, 3);
        if (parts.Length != 3 || !int.TryParse(parts[1], out var number))
            return;
        if (parts[0] is "R" or "P" && replies.TryGetValue(number, out var reply))
        {
            reply.Add(parts[2], parts[0] == "R");
            return;
        }
        if (parts[0] != "Q" || handle is null || Closed || parts[2].Length > MaxCommandLength)
            return;

        try
        {
            var result = await handle(parts[2]).ConfigureAwait(false);
            if (result.Length > MaxResponseLength)
                result = "ERROR";
            var offset = 0;
            while (!Closed && result.Length - offset > ChunkLength)
            {
                channel.send($"P {number} {result.Substring(offset, ChunkLength)}");
                offset += ChunkLength;
            }
            if (!Closed)
                channel.send($"R {number} {result.Substring(offset)}");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ApplicationException)
        {
            Fail();
        }
    }

    private void Fail()
    {
        if (Interlocked.Exchange(ref ended, 1) == 0)
        {
            ready.TrySetCanceled();
            foreach (var reply in replies.Values)
                reply.Completion.TrySetException(new IOException("A képátvitel megszakadt."));
        }
    }

    public void Dispose()
    {
        Fail();
        connection.close();
        connection.Dispose();
    }

    private sealed class Response
    {
        private readonly StringBuilder body = new();
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(string chunk, bool finished)
        {
            lock (body)
            {
                if (Completion.Task.IsCompleted)
                    return;
                if (body.Length + chunk.Length > MaxResponseLength)
                {
                    Completion.TrySetException(new IOException("A fogadott kép mérete meghaladta a korlátot."));
                    return;
                }
                body.Append(chunk);
                if (finished)
                    Completion.TrySetResult(body.ToString());
            }
        }
    }
}

internal sealed class DirectShareFailure : IOException
{
    public DirectShareFailure(string reason) : base(reason) { }
}
