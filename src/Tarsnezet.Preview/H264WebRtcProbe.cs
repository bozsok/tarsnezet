using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace Tarsnezet.Preview;

internal static class H264WebRtcProbe
{
    public static async Task<string> RunAsync()
    {
        var frames = WindowsH264Probe.Encode();
        if (frames.Count != 30)
            throw new IOException($"A Windows kódolója {frames.Count} képkockát adott a várt 30 helyett.");

        using var sender = new RTCPeerConnection(new RTCConfiguration { X_BindAddress = IPAddress.Loopback });
        using var receiver = new RTCPeerConnection(new RTCConfiguration { X_BindAddress = IPAddress.Loopback });
        var format = ReadFormat(frames[0]) ?? throw new IOException("Hiányzik a H.264 videófejléc.");
        sender.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.SendOnly));
        receiver.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.RecvOnly));
        var received = new List<byte[]>();
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.OnVideoFrameReceived += (_, _, bytes, codec) =>
        {
            if (codec.Codec != VideoCodecsEnum.H264)
                return;
            lock (received)
            {
                received.Add(bytes);
                if (received.Count == frames.Count)
                    finished.TrySetResult(true);
            }
        };

        await ConnectAsync(sender, receiver).ConfigureAwait(false);
        foreach (var frame in frames)
        {
            sender.SendVideo(6000, frame);
            await Task.Delay(67).ConfigureAwait(false);
        }
        await WithTimeout(finished.Task, "Hiányos H.264-videófolyam érkezett.").ConfigureAwait(false);

        lock (received)
        {
            if (!frames.SelectMany(NalUnits).SequenceEqual(received.SelectMany(NalUnits)))
                throw new IOException("A beérkezett H.264-egységek eltérnek a Windows kódolójának kimenetétől.");
        }
        var bytes = frames.Sum(frame => frame.Length);
        return $"Windows Media Foundation H.264 kódolás és dekódolás, 1920 × 1080, 15 fps.\r\n" +
            $"Helyi WebRTC-videósávon ellenőrizve: {frames.Count}/{frames.Count} képkocka, " +
            $"{bytes:N0} bájt kódolt videó szintetikus próbaképpel.";
    }

    public static VideoFormat? ReadFormat(byte[] frame)
    {
        var sps = NalUnits(frame).Select(Convert.FromBase64String)
            .FirstOrDefault(nal => nal.Length >= 4 && (nal[0] & 31) == 7);
        if (sps is null)
            return null;
        var profile = BitConverter.ToString(sps, 1, 3).Replace("-", "").ToLowerInvariant();
        return new VideoFormat(VideoCodecsEnum.H264, 102, 90000, $"packetization-mode=1;profile-level-id={profile}");
    }

    public static async Task ConnectAsync(RTCPeerConnection sender, RTCPeerConnection receiver)
    {
        var ready = Task.WhenAll(WaitConnected(sender), WaitConnected(receiver));
        var offer = sender.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
        await sender.setLocalDescription(offer).ConfigureAwait(false);
        SetRemote(receiver, offer);
        var answer = receiver.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true });
        await receiver.setLocalDescription(answer).ConfigureAwait(false);
        SetRemote(sender, answer);
        await WithTimeout(ready, "A helyi WebRTC-kapcsolat nem jött létre.").ConfigureAwait(false);
    }

    private static Task WaitConnected(RTCPeerConnection connection)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.onconnectionstatechange += state =>
        {
            if (state == RTCPeerConnectionState.connected)
                completion.TrySetResult(true);
            else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                completion.TrySetException(new IOException($"WebRTC állapot: {state}"));
        };
        return completion.Task;
    }

    private static void SetRemote(RTCPeerConnection connection, RTCSessionDescriptionInit description)
    {
        var result = connection.setRemoteDescription(description);
        if (result != SetDescriptionResultEnum.OK)
            throw new IOException($"A videó egyeztetése sikertelen: {result}");
    }

    private static async Task WithTimeout(Task task, string message)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != task)
            throw new TimeoutException(message);
        await task.ConfigureAwait(false);
    }

    private static IEnumerable<string> NalUnits(byte[] frame)
    {
        var start = -1;
        for (var i = 0; i + 2 < frame.Length; i++)
        {
            if (frame[i] != 0 || frame[i + 1] != 0)
                continue;
            var marker = frame[i + 2] == 1 ? 3 : frame[i + 2] == 0 && i + 3 < frame.Length && frame[i + 3] == 1 ? 4 : 0;
            if (marker == 0)
                continue;
            if (start >= 0 && i > start)
                yield return Convert.ToBase64String(frame, start, i - start);
            start = i + marker;
            i = start - 1;
        }
        if (start >= 0 && start < frame.Length)
            yield return Convert.ToBase64String(frame, start, frame.Length - start);
    }
}
