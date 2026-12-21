using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Tarsnezet.Preview;

// The probe uses Media Foundation directly so it is independent of third-party video codecs.
internal static class WindowsH264Probe
{
    private const int Width = 1920;
    private const int Height = 1080;
    private const int Frames = 30;
    private const long Duration = 10_000_000 / 15;
    private const uint VideoStream = 0xfffffffc;
    private static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid BitRate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid Video = FourCc("vids");
    private static readonly Guid H264 = FourCc("H264");
    private static readonly Guid Nv12 = FourCc("NV12");

    public static List<byte[]> Encode()
    {
        var path = Path.Combine(Path.GetTempPath(), "tarsnezet-h264-" + Guid.NewGuid().ToString("N") + ".mp4");
        Check(MFStartup(0x00020070, 0), "MFStartup");
        try
        {
            WriteVideo(path);
            var encoded = ReadVideo(path, decode: false);
            if (ReadVideo(path, decode: true).Count != Frames)
                throw new IOException("A Windows H.264-dekódolója hiányos videót adott.");
            return encoded;
        }
        finally
        {
            MFShutdown();
            File.Delete(path);
        }
    }

    private static void WriteVideo(string path)
    {
        Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out var sink), "CreateSinkWriter");
        using var writer = new ComPointer(sink);
        using var output = CreateVideoType(H264);
        Set(output, BitRate, 1_200_000);
        Check(writer.Method<AddStream>(3)(sink, output.Value, out var stream), "AddStream");
        using var input = CreateVideoType(Nv12);
        Check(writer.Method<SetInputType>(4)(sink, stream, input.Value, IntPtr.Zero), "SetInputMediaType");
        Check(writer.Method<NoArguments>(5)(sink), "BeginWriting");
        var pixels = new byte[Width * Height * 3 / 2];
        for (var frame = 0; frame < Frames; frame++)
        {
            DrawPattern(pixels, frame);
            using var sample = CreateSample(pixels, frame);
            Check(writer.Method<WriteSample>(6)(sink, stream, sample.Value), "WriteSample");
        }
        Check(writer.Method<NoArguments>(11)(sink), "Finalize");
    }

    private static List<byte[]> ReadVideo(string path, bool decode)
    {
        Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out var source), "CreateSourceReader");
        using var reader = new ComPointer(source);
        if (decode)
        {
            using var output = CreateVideoType(Nv12);
            Check(reader.Method<SetInputType>(7)(source, VideoStream, IntPtr.Zero, output.Value), "Set decoded video type");
        }
        var result = new List<byte[]>();
        while (true)
        {
            Check(reader.Method<ReadSample>(9)(source, VideoStream, 0, out _, out var flags, out _, out var next), "ReadSample");
            using var sample = new ComPointer(next);
            if ((flags & 2) != 0)
                return result;
            if (next == IntPtr.Zero)
                continue;
            Check(sample.Method<AsBuffer>(41)(next, out var memory), "ConvertToContiguousBuffer");
            using var buffer = new ComPointer(memory);
            Check(buffer.Method<LockBuffer>(3)(memory, out var bytes, out _, out var count), "Lock encoded sample");
            try
            {
                if (decode)
                {
                    if (count < Width * Height * 3 / 2)
                        throw new IOException("A dekódolt NV12-képkocka hiányos.");
                    result.Add(Array.Empty<byte>());
                }
                else
                {
                    var copy = new byte[count];
                    Marshal.Copy(bytes, copy, 0, copy.Length);
                    result.Add(copy);
                }
            }
            finally { Check(buffer.Method<NoArguments>(4)(memory), "Unlock encoded sample"); }
        }
    }

    private static ComPointer CreateVideoType(Guid format)
    {
        Check(MFCreateMediaType(out var value), "CreateMediaType");
        var type = new ComPointer(value);
        try
        {
            var video = Video;
            var major = Major;
            var subtype = Subtype;
            Check(type.Method<SetGuid>(24)(value, ref major, ref video), "Set major type");
            Check(type.Method<SetGuid>(24)(value, ref subtype, ref format), "Set video subtype");
            Set(type, FrameSize, ((ulong)Width << 32) | Height);
            Set(type, FrameRate, ((ulong)15 << 32) | 1);
            Set(type, Interlace, 2U);
            return type;
        }
        catch { type.Dispose(); throw; }
    }

    private static ComPointer CreateSample(byte[] bytes, int index)
    {
        Check(MFCreateMemoryBuffer((uint)bytes.Length, out var memory), "CreateMemoryBuffer");
        using var buffer = new ComPointer(memory);
        Check(buffer.Method<LockBuffer>(3)(memory, out var destination, out _, out _), "Lock raw sample");
        try { Marshal.Copy(bytes, 0, destination, bytes.Length); }
        finally { Check(buffer.Method<NoArguments>(4)(memory), "Unlock raw sample"); }
        Check(buffer.Method<SetBufferLength>(6)(memory, (uint)bytes.Length), "SetCurrentLength");

        Check(MFCreateSample(out var value), "CreateSample");
        var sample = new ComPointer(value);
        try
        {
            Check(sample.Method<SetTime>(36)(value, index * Duration), "SetSampleTime");
            Check(sample.Method<SetTime>(38)(value, Duration), "SetSampleDuration");
            Check(sample.Method<AddBuffer>(42)(value, memory), "AddBuffer");
            return sample;
        }
        catch { sample.Dispose(); throw; }
    }

    private static void DrawPattern(byte[] frame, int index)
    {
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var moving = y > 780 && y < 950 && x > index * 37 && x < index * 37 + 460;
            var textPattern = x > 60 && x < 1650 && y < 700 && y % 17 < 8 && (x + y / 17 * 31) % 97 < 55 && x % 8 < 5;
            frame[y * Width + x] = moving || textPattern ? (byte)28 : (byte)225;
        }
        for (var i = Width * Height; i < frame.Length; i++)
            frame[i] = 128;
    }

    private static Guid FourCc(string name) =>
        new($"{BitConverter.ToUInt32(System.Text.Encoding.ASCII.GetBytes(name), 0):x8}-0000-0010-8000-00aa00389b71");

    private static void Set(ComPointer type, Guid name, uint value) =>
        Check(type.Method<SetUInt32>(21)(type.Value, ref name, value), "Set media attribute");

    private static void Set(ComPointer type, Guid name, ulong value) =>
        Check(type.Method<SetUInt64>(22)(type.Value, ref name, value), "Set media attribute");

    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new COMException(operation + " failed", result);
    }

    // The delegate slots follow the Windows SDK COM interface declarations.
    private sealed class ComPointer : IDisposable
    {
        public ComPointer(IntPtr value) => Value = value;
        public IntPtr Value { get; }
        public T Method<T>(int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Value), slot * IntPtr.Size));
        public void Dispose()
        {
            if (Value != IntPtr.Zero)
                Marshal.Release(Value);
        }
    }

    private delegate int NoArguments(IntPtr self);
    private delegate int SetGuid(IntPtr self, ref Guid name, ref Guid value);
    private delegate int SetUInt32(IntPtr self, ref Guid name, uint value);
    private delegate int SetUInt64(IntPtr self, ref Guid name, ulong value);
    private delegate int AddStream(IntPtr self, IntPtr type, out uint stream);
    private delegate int SetInputType(IntPtr self, uint stream, IntPtr mediaType, IntPtr parameters);
    private delegate int WriteSample(IntPtr self, uint stream, IntPtr sample);
    private delegate int ReadSample(IntPtr self, uint stream, uint control, out uint actual, out uint flags, out long time, out IntPtr sample);
    private delegate int LockBuffer(IntPtr self, out IntPtr bytes, out uint maximum, out uint actual);
    private delegate int SetBufferLength(IntPtr self, uint length);
    private delegate int SetTime(IntPtr self, long value);
    private delegate int AddBuffer(IntPtr self, IntPtr buffer);
    private delegate int AsBuffer(IntPtr self, out IntPtr buffer);

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint length, out IntPtr buffer);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSinkWriterFromURL(string path, IntPtr stream, IntPtr attributes, out IntPtr writer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string path, IntPtr attributes, out IntPtr reader);
}
