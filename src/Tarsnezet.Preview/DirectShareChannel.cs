using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private const string VideoChannelLabel = "tarsnezet-video-v1";
    private const int ChunkLength = 48 * 1024;
    private const int VideoHeaderBytes = 12;
    private const int VideoChunkLength = (16 * 1024) - VideoHeaderBytes;
    private const ulong MaxKeyFrameBufferedBytes = 1024 * 1024;
    private const ulong MaxDeltaFrameBufferedBytes = 256 * 1024;
    private const int MaxVideoFrameBytes = 16 * 1024 * 1024;
    private const int MaxResponseLength = 256 * 1024;
    private const int MaxCommandLength = 160;
    private readonly RTCPeerConnection connection;
    private readonly TaskCompletionSource<RTCDataChannel> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<RTCDataChannel> videoReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<int, Response> replies = new();
    private readonly Func<string, Task<string>>? handle;
    private readonly Action<int, byte[]>? onDataVideoFrame;
    private readonly bool useDataVideo;
    private readonly object videoSendLock = new();
    private int videoSendStreamId = -1;
    private bool videoSendNeedsKeyFrame = true;
    private int videoAssembleStreamId = -1;
    private byte[]? videoAssembleBuffer;
    private int videoAssembleWritten;
    private int sequence;
    private int ended;
    private volatile bool peerStopped;
    private volatile RTCDataChannel? controlChannel;
    private volatile RTCDataChannel? videoChannel;

    public DirectShareChannel(Func<string, Task<string>>? handle = null)
        : this(handle, false, null, false)
    {
    }

    public DirectShareChannel(Func<string, Task<string>>? handle, bool video, Action<byte[]>? receive, bool local,
        bool dataVideo = false, Action<int, byte[]>? receiveDataVideo = null)
    {
        this.handle = handle;
        useDataVideo = dataVideo;
        onDataVideoFrame = receiveDataVideo;
        connection = new RTCPeerConnection(new RTCConfiguration
        {
            X_BindAddress = local ? IPAddress.Loopback : null,
            X_ICEIncludeAllInterfaceAddresses = !local,
            iceServers = local ? null : new List<RTCIceServer>
            {
                new() { urls = "stun:stun.l.google.com:19302" },
                new() { urls = "stun:stun1.l.google.com:19302" },
                new() { urls = "stun:stun.cloudflare.com:3478" },
            },
        });
        if (video && !dataVideo)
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
            else if (useDataVideo && channel.label == VideoChannelLabel)
                AttachVideo(channel);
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
    public bool PeerStopped => peerStopped;
    public event Action? ChannelClosed;

    public void SendBye()
    {
        if (Closed || ready.Task.Status != TaskStatus.RanToCompletion)
            return;
        try
        {
            var channel = ready.Task.Result;
            if (channel.readyState == RTCDataChannelState.open)
                channel.send("B 0 BYE");
        }
        catch
        {
        }
    }

    public void SendVideo(byte[] frame)
    {
        if (!Closed)
            connection.SendVideo(90000 / GStreamerVideo.FrameRate, frame);
    }

    public void SendDataVideoFrame(int streamId, byte[] frame, bool keyFrame)
    {
        if (Closed || !useDataVideo || videoReady.Task.Status != TaskStatus.RanToCompletion)
            return;
        var channel = videoReady.Task.Result;
        if (channel.readyState != RTCDataChannelState.open)
            return;
        var limit = keyFrame ? MaxKeyFrameBufferedBytes : MaxDeltaFrameBufferedBytes;
        lock (videoSendLock)
        {
            if (videoSendStreamId != streamId)
            {
                videoSendStreamId = streamId;
                videoSendNeedsKeyFrame = true;
            }
            if (videoSendNeedsKeyFrame && !keyFrame)
                return;
            videoSendNeedsKeyFrame = true;
            if (frame.Length == 0 || frame.Length > MaxVideoFrameBytes)
                return;
            var chunks = (frame.Length + VideoChunkLength - 1) / VideoChunkLength;
            var totalWireBytes = (ulong)frame.Length + (ulong)chunks * VideoHeaderBytes;
            if (totalWireBytes > limit || channel.bufferedAmount > limit - totalWireBytes)
                return;
            var offset = 0;
            while (!Closed && offset < frame.Length && channel.readyState == RTCDataChannelState.open)
            {
                var count = Math.Min(VideoChunkLength, frame.Length - offset);
                var packetLength = (ulong)(VideoHeaderBytes + count);
                if (channel.bufferedAmount + packetLength > limit)
                    break;
                var packet = new byte[VideoHeaderBytes + count];
                Buffer.BlockCopy(BitConverter.GetBytes(streamId), 0, packet, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(frame.Length), 0, packet, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, packet, 8, 4);
                Buffer.BlockCopy(frame, offset, packet, VideoHeaderBytes, count);
                channel.send(packet);
                offset += count;
            }
            videoSendNeedsKeyFrame = offset != frame.Length;
        }
    }

    public string DiagnosticState
    {
        get
        {
            var ctrl = controlChannel;
            var vid = videoChannel;
            var ctrlText = ctrl is null ? "nincs" : $"{ctrl.readyState}";
            var vidText = !useDataVideo
                ? "kikapcsolva"
                : vid is null ? "nincs" : $"{vid.readyState} (puffer={vid.bufferedAmount} B)";
            return $"ICE={connection.iceConnectionState}; WebRTC={connection.connectionState}; Vezérlő={ctrlText}; Videó={vidText}";
        }
    }

    public async Task<string> CreateOfferAsync()
    {
        Attach(await connection.createDataChannel(ChannelLabel).ConfigureAwait(false));
        if (useDataVideo)
            AttachVideo(await connection.createDataChannel(VideoChannelLabel).ConfigureAwait(false));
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

    public Task WaitReadyAsync() => WaitReadyAsync(TimeSpan.FromSeconds(20));

    public async Task WaitReadyAsync(TimeSpan timeout)
    {
        var required = useDataVideo ? Task.WhenAll(ready.Task, videoReady.Task) : (Task)ready.Task;
        if (await Task.WhenAny(required, Task.Delay(timeout)).ConfigureAwait(false) != required)
            throw new DirectShareFailure("A közvetlen adatcsatorna nem nyílt meg időben.");
        try
        {
            await required.ConfigureAwait(false);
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
        controlChannel = channel;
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
        if (parts[0] == "B")
        {
            peerStopped = true;
            Fail();
            return;
        }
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

    private void AttachVideo(RTCDataChannel channel)
    {
        videoChannel = channel;
        channel.onmessage += (_, _, bytes) =>
        {
            if (Closed || onDataVideoFrame is null || bytes.Length <= VideoHeaderBytes)
                return;
            var streamId = BitConverter.ToInt32(bytes, 0);
            var totalLength = BitConverter.ToInt32(bytes, 4);
            var offset = BitConverter.ToInt32(bytes, 8);
            var payloadLength = bytes.Length - VideoHeaderBytes;
            if (totalLength <= 0 || totalLength > MaxVideoFrameBytes || offset < 0 || offset + payloadLength > totalLength)
                return;
            if (offset == 0)
            {
                videoAssembleStreamId = streamId;
                videoAssembleBuffer = new byte[totalLength];
                videoAssembleWritten = 0;
            }
            if (videoAssembleBuffer is null || videoAssembleStreamId != streamId ||
                videoAssembleBuffer.Length != totalLength || offset != videoAssembleWritten)
            {
                videoAssembleBuffer = null;
                videoAssembleWritten = 0;
                return;
            }
            Buffer.BlockCopy(bytes, VideoHeaderBytes, videoAssembleBuffer, offset, payloadLength);
            videoAssembleWritten += payloadLength;
            if (videoAssembleWritten == totalLength)
            {
                var completed = videoAssembleBuffer;
                videoAssembleBuffer = null;
                videoAssembleWritten = 0;
                onDataVideoFrame(streamId, completed);
            }
        };
        channel.onopen += () => videoReady.TrySetResult(channel);
        channel.onclose += Fail;
        if (channel.readyState == RTCDataChannelState.open)
            videoReady.TrySetResult(channel);
    }

    private void Fail()
    {
        if (Interlocked.Exchange(ref ended, 1) == 0)
        {
            ready.TrySetCanceled();
            videoReady.TrySetCanceled();
            foreach (var reply in replies.Values)
                reply.Completion.TrySetException(new IOException("A képátvitel megszakadt."));
            ChannelClosed?.Invoke();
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
