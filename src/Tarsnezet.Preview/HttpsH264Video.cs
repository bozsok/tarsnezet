using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Tarsnezet.Preview;

internal static class HttpsH264Video
{
    private const int MaxFramesPerBatch = 4;
    private const int MaxReceivedFramesPerBatch = 16;
    private const int TargetBatchBytes = 160 * 1024;
    private const int BatchWindowMilliseconds = 130;
    private const int MaxBatchBytes = 384 * 1024;
    private const int MaxFrameBytes = 16 * 1024 * 1024;
    private const int DroppedFrame = int.MinValue;

    public static bool IsKeyFrame(byte[] frame, VideoCodec codec) => FrameQueue.IsKeyFrame(frame, codec);

    public static async Task SendAsync(HttpsShareChannel channel, IntPtr monitor, Size size, CancellationToken stop,
        VideoCodec codec = VideoCodec.H264, VideoQuality quality = VideoQuality.Normal)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var buffer = new FrameQueue(codec);
        var capture = Task.Run(() => GStreamerVideo.Send(monitor, size, buffer.Add, lifetime.Token, codec, quality));
        var upload = Task.Run(() => UploadAsync(channel, buffer.Frames, codec, lifetime.Token));
        await CompleteWhenEitherStops(capture, upload, lifetime).ConfigureAwait(false);
    }

    public static async Task ReceiveAsync(HttpsShareChannel channel, int after, Size size, Action<byte[]> present, CancellationToken stop, VideoCodec codec = VideoCodec.H264)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var buffer = new FrameQueue(codec);
        var fetch = Task.Run(() => DownloadAsync(channel, after, buffer, lifetime.Token));
        var decode = Task.Run(() => GStreamerVideo.Receive(buffer.Frames, size, present, lifetime.Token, codec));
        await CompleteWhenEitherStops(fetch, decode, lifetime).ConfigureAwait(false);
    }

    private static async Task CompleteWhenEitherStops(Task first, Task second, CancellationTokenSource lifetime)
    {
        var completed = await Task.WhenAny(first, second).ConfigureAwait(false);
        lifetime.Cancel();
        // Preserve the original failure while also letting the other worker stop before disposing the queue.
        try { await completed.ConfigureAwait(false); }
        finally
        {
            try { await Task.WhenAll(first, second).ConfigureAwait(false); }
            catch (Exception) when (completed.IsFaulted || lifetime.IsCancellationRequested &&
                (first.IsCanceled || second.IsCanceled)) { }
        }
    }

    private static async Task UploadAsync(HttpsShareChannel channel, BlockingCollection<byte[]> frames, VideoCodec codec, CancellationToken stop)
    {
        byte[]? deferred = null;
        while (!stop.IsCancellationRequested && !channel.Closed)
        {
            var frame = deferred;
            deferred = null;
            if (frame is null && !frames.TryTake(out frame, 60, stop))
                continue;
            if (frame!.Length > MaxBatchBytes - sizeof(int))
            {
                var startsAtKey = FrameQueue.IsKeyFrame(frame, codec);
                foreach (var part in SplitFrame(frame))
                {
                    stop.ThrowIfCancellationRequested();
                    if (channel.Closed)
                        return;
                    await channel.PushVideoAsync(part, startsAtKey).ConfigureAwait(false);
                    startsAtKey = false;
                }
                continue;
            }
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            var gathering = Stopwatch.StartNew();
            var keyStart = FrameQueue.IsKeyFrame(frame, codec);
            for (var count = 0; frame is not null && count < MaxFramesPerBatch; count++)
            {
                if (output.Length > 0 && (output.Length + sizeof(int) + frame.Length > TargetBatchBytes ||
                    FrameQueue.IsKeyFrame(frame, codec)))
                {
                    deferred = frame;
                    break;
                }
                writer.Write(frame.Length);
                writer.Write(frame);
                frame = null;
                var remaining = Math.Max(0, BatchWindowMilliseconds - (int)gathering.ElapsedMilliseconds);
                if (count + 1 < MaxFramesPerBatch && remaining > 0)
                    frames.TryTake(out frame, remaining, stop);
            }
            stop.ThrowIfCancellationRequested();
            if (!channel.Closed)
                await channel.PushVideoAsync(output.ToArray(), keyStart).ConfigureAwait(false);
        }
    }

    private static IEnumerable<byte[]> SplitFrame(byte[] frame)
    {
        if (frame.Length > MaxFrameBytes)
        {
            yield return BitConverter.GetBytes(DroppedFrame);
            yield break;
        }
        var offset = 0;
        while (offset < frame.Length)
        {
            var count = Math.Min(MaxBatchBytes - sizeof(int), frame.Length - offset);
            var part = new byte[sizeof(int) + count];
            // Negative length starts a large frame. Zero continues it in the next numbered batch.
            Buffer.BlockCopy(BitConverter.GetBytes(offset == 0 ? -frame.Length : 0), 0, part, 0, sizeof(int));
            Buffer.BlockCopy(frame, offset, part, sizeof(int), count);
            yield return part;
            offset += count;
        }
    }

    private static async Task DownloadAsync(HttpsShareChannel channel, int accepted, FrameQueue frames, CancellationToken stop)
    {
        var reader = new BatchReader(frames);
        var emptyStreak = 0;
        while (!stop.IsCancellationRequested && !channel.Closed)
        {
            var batches = await channel.ReadVideoAsync(accepted).ConfigureAwait(false);
            if (stop.IsCancellationRequested || channel.Closed)
                break;
            if (batches.Count == 0)
            {
                emptyStreak = Math.Min(emptyStreak + 1, 4);
                var delayMs = emptyStreak switch
                {
                    1 => 90,
                    2 => 140,
                    3 => 200,
                    _ => 280,
                };
                await Task.Delay(delayMs, stop).ConfigureAwait(false);
                continue;
            }
            emptyStreak = 0;
            foreach (var next in batches)
            {
                reader.Read(next.Batch, next.Seq != accepted + 1);
                accepted = next.Seq;
            }
            await Task.Delay(45, stop).ConfigureAwait(false);
        }
    }

    private sealed class BatchReader
    {
        private readonly FrameQueue frames;
        private byte[]? partial;
        private int written;

        public BatchReader(FrameQueue frames) => this.frames = frames;

        public void Read(byte[] image, bool gap)
        {
            if (gap)
                Reset();
            if (image.Length > MaxBatchBytes || image.Length < sizeof(int))
                throw new IOException("Érvénytelen H.264-videócsomag.");

            var header = BitConverter.ToInt32(image, 0);
            if (header <= 0)
            {
                ReadPart(image, header);
                return;
            }
            if (partial is not null)
                Reset();
            using var input = new MemoryStream(image, writable: false);
            using var reader = new BinaryReader(input);
            for (var count = 0; input.Position < input.Length; count++)
            {
                if (count >= MaxReceivedFramesPerBatch || input.Length - input.Position < sizeof(int))
                    throw new IOException("Érvénytelen H.264-videócsomag.");
                var length = reader.ReadInt32();
                if (length <= 0 || length > input.Length - input.Position)
                    throw new IOException("Hiányos H.264-képkocka.");
                frames.Add(reader.ReadBytes(length));
            }
        }

        private void ReadPart(byte[] image, int header)
        {
            var length = image.Length - sizeof(int);
            if (header == DroppedFrame && length == 0)
            {
                Reset();
                return;
            }
            if (length == 0 || header < -MaxFrameBytes || (header < 0 && -header <= MaxBatchBytes - sizeof(int)))
                throw new IOException("Érvénytelen H.264-képkockarész.");
            if (header < 0)
            {
                if (partial is not null)
                    Reset();
                partial = new byte[-header];
                written = 0;
            }
            // A continuation without its first packet can arrive after a relay queue gap.
            if (partial is null)
                return;
            if (length > partial.Length - written)
                throw new IOException("Érvénytelen H.264-képkockarész.");
            Buffer.BlockCopy(image, sizeof(int), partial, written, length);
            written += length;
            if (written == partial.Length)
            {
                frames.Add(partial);
                partial = null;
            }
        }

        private void Reset()
        {
            partial = null;
            written = 0;
            frames.RequireKeyFrame();
        }
    }

    private sealed class FrameQueue : IDisposable
    {
        private readonly VideoCodec codec;
        public BlockingCollection<byte[]> Frames { get; } = new(16);
        private bool awaitingKeyFrame = true;

        public FrameQueue(VideoCodec codec) => this.codec = codec;

        public void Add(byte[] frame)
        {
            var keyFrame = IsKeyFrame(frame, codec);
            if (keyFrame && Frames.Count >= 6)
                RequireKeyFrame();
            if (awaitingKeyFrame && !keyFrame)
                return;
            if (!Frames.TryAdd(frame))
            {
                RequireKeyFrame();
                if (keyFrame && Frames.TryAdd(frame))
                    awaitingKeyFrame = false;
            }
            else
                awaitingKeyFrame = false;
        }

        public void RequireKeyFrame()
        {
            awaitingKeyFrame = true;
            while (Frames.TryTake(out _)) { }
        }

        public static bool IsKeyFrame(byte[] frame, VideoCodec codec)
        {
            // h264parse / h265parse outputs Annex B and inserts parameter sets on each IDR/CRA.
            for (var i = 0; i + 3 < frame.Length; i++)
            {
                if (frame[i] != 0 || frame[i + 1] != 0 || frame[i + 2] != 1)
                    continue;
                if (codec == VideoCodec.H265)
                {
                    var nalType = (frame[i + 3] >> 1) & 63;
                    if (nalType is >= 19 and <= 21)
                        return true;
                }
                else if ((frame[i + 3] & 31) == 5)
                {
                    return true;
                }
            }
            return false;
        }

        public void Dispose() => Frames.Dispose();
    }
}
