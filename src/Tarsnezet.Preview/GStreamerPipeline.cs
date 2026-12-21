using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Tarsnezet.Preview;

// Native GStreamer appsrc/appsink bindings for the isolated Windows video probe.
internal sealed class GStreamerPipeline : IDisposable
{
    private const string Core = "gstreamer-1.0-0.dll";
    private const string App = "gstapp-1.0-0.dll";
    private static string? runtimePath;
    private IntPtr pipeline;
    private IntPtr sink;
    private IntPtr source;
    private IntPtr bus;

    public static void Initialize(string runtime)
    {
        var directory = Path.GetFullPath(runtime);
        if (runtimePath is not null)
        {
            if (!string.Equals(runtimePath, directory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A folyamatban már másik GStreamer futtatókörnyezet működik.");
            return;
        }
        var bin = Path.Combine(directory, "bin");
        var plugins = Path.Combine(directory, "lib", "gstreamer-1.0");
        if (!File.Exists(Path.Combine(bin, Core)) || !Directory.Exists(plugins))
            throw new DirectoryNotFoundException("A GStreamer x64 futtatókörnyezet mappája szükséges.");
        VerifyWindowsLibraries();
        if (!SetDllDirectory(bin))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        Environment.SetEnvironmentVariable("PATH", bin + ";" + Environment.GetEnvironmentVariable("PATH"));
        Environment.SetEnvironmentVariable("GST_PLUGIN_PATH_1_0", "");
        Environment.SetEnvironmentVariable("GST_PLUGIN_SYSTEM_PATH_1_0", plugins);
        var scanner = Path.Combine(directory, "libexec", "gstreamer-1.0", "gst-plugin-scanner.exe");
        if (File.Exists(scanner))
            Environment.SetEnvironmentVariable("GST_PLUGIN_SCANNER_1_0", scanner);
        gst_init(IntPtr.Zero, IntPtr.Zero);
        runtimePath = directory;
    }

    public static bool HasElement(string name)
    {
        if (runtimePath is null)
            return false;
        var factory = gst_element_factory_find(name);
        if (factory == IntPtr.Zero)
            return false;
        gst_object_unref(factory);
        return true;
    }

    private static void VerifyWindowsLibraries()
    {
        foreach (var name in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll" })
            VerifyWindowsLibrary(name, 9, "A Microsoft Visual C++ x64 futtatókörnyezet hiányzik vagy hibás");
        foreach (var name in new[] { "mfplat.dll", "mfreadwrite.dll" })
            VerifyWindowsLibrary(name, 10, "A Windows Media Foundation hiányzik vagy hibás");
    }

    private static void VerifyWindowsLibrary(string name, int diagnosticCode, string message)
    {
        const uint searchSystem32 = 0x00000800;
        var module = LoadLibraryEx(name, IntPtr.Zero, searchSystem32);
        if (module == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new VideoRuntimeFailure(diagnosticCode, $"{message} ({name}, Windows-hiba {error}).");
        }
        FreeLibrary(module);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string name, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);

    public GStreamerPipeline(string description, bool hasSource)
    {
        pipeline = gst_parse_launch(description, out var error);
        try
        {
            if (error != IntPtr.Zero)
                throw new IOException(ReadError(error));
            if (pipeline == IntPtr.Zero)
                throw new IOException("A GStreamer nem tudta létrehozni a videófeldolgozást.");
            sink = gst_bin_get_by_name(pipeline, "probeSink");
            if (hasSource)
                source = gst_bin_get_by_name(pipeline, "probeSource");
            bus = gst_element_get_bus(pipeline);
            if (sink == IntPtr.Zero || (hasSource && source == IntPtr.Zero) || bus == IntPtr.Zero)
                throw new IOException("Hiányzik a GStreamer videó bemenete, kimenete vagy eseménysora.");
            if (gst_element_set_state(pipeline, 4) == 0) // GST_STATE_PLAYING
            {
                ThrowPipelineError();
                throw new IOException("A GStreamer videófeldolgozása nem indult el.");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (error != IntPtr.Zero)
                g_error_free(error);
        }
    }

    public int Read(ref byte[] image, int milliseconds)
    {
        ThrowPipelineError();
        var sample = gst_app_sink_try_pull_sample(sink, (ulong)milliseconds * 1_000_000);
        if (sample == IntPtr.Zero)
        {
            ThrowPipelineError();
            return 0;
        }
        try
        {
            var buffer = gst_sample_get_buffer(sample);
            if (buffer == IntPtr.Zero)
                return 0;
            var length = checked((int)gst_buffer_get_size(buffer).ToUInt64());
            if (image.Length < length)
                image = new byte[length];
            if (gst_buffer_extract(buffer, UIntPtr.Zero, image, (UIntPtr)length).ToUInt64() != (ulong)length)
                throw new IOException("A GStreamer videóképkocka hiányosan érkezett.");
            return length;
        }
        finally { gst_mini_object_unref(sample); }
    }

    public ulong PendingInputBuffers => source != IntPtr.Zero
        ? gst_app_src_get_current_level_buffers(source)
        : throw new InvalidOperationException("A GStreamer-folyamatnak nincs appsrc bemenete.");

    public void Push(byte[] frame)
    {
        var buffer = gst_buffer_new_allocate(IntPtr.Zero, (UIntPtr)frame.Length, IntPtr.Zero);
        if (buffer == IntPtr.Zero)
            throw new IOException("A GStreamer nem tudott videópuffert foglalni.");
        if (gst_buffer_fill(buffer, UIntPtr.Zero, frame, (UIntPtr)frame.Length).ToUInt64() != (ulong)frame.Length)
        {
            gst_mini_object_unref(buffer);
            throw new IOException("A beérkezett videóképkocka nem fért a GStreamer pufferébe.");
        }
        if (gst_app_src_push_buffer(source, buffer) != 0) // appsrc takes ownership even on failure
        {
            ThrowPipelineError();
            throw new IOException("A GStreamer nem fogadta a beérkezett videóképkockát.");
        }
    }

    public void EndInput()
    {
        if (source != IntPtr.Zero)
            gst_app_src_end_of_stream(source);
    }

    private void ThrowPipelineError()
    {
        var message = gst_bus_pop_filtered(bus, 2); // GST_MESSAGE_ERROR
        if (message == IntPtr.Zero)
            return;
        try
        {
            gst_message_parse_error(message, out var error, out var detail);
            try { throw new IOException(error == IntPtr.Zero ? "GStreamer videóhiba." : ReadError(error)); }
            finally
            {
                if (error != IntPtr.Zero)
                    g_error_free(error);
                if (detail != IntPtr.Zero)
                    g_free(detail);
            }
        }
        finally { gst_mini_object_unref(message); }
    }

    private static string ReadError(IntPtr error) =>
        Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(error, 8)) ?? "GStreamer videóhiba.";

    public void Dispose()
    {
        if (pipeline != IntPtr.Zero)
            gst_element_set_state(pipeline, 1); // GST_STATE_NULL
        Release(ref source);
        Release(ref sink);
        Release(ref bus);
        Release(ref pipeline);
    }

    private static void Release(ref IntPtr reference)
    {
        if (reference != IntPtr.Zero)
            gst_object_unref(reference);
        reference = IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string directory);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern void gst_init(IntPtr argc, IntPtr argv);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_element_factory_find(string name);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_parse_launch(string description, out IntPtr error);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern int gst_element_set_state(IntPtr element, int state);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_bin_get_by_name(IntPtr bin, string name);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_element_get_bus(IntPtr element);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_bus_pop_filtered(IntPtr bus, uint types);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern void gst_message_parse_error(IntPtr message, out IntPtr error, out IntPtr detail);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_sample_get_buffer(IntPtr sample);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern UIntPtr gst_buffer_get_size(IntPtr buffer);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_buffer_new_allocate(IntPtr allocator, UIntPtr size, IntPtr parameters);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern UIntPtr gst_buffer_fill(IntPtr buffer, UIntPtr offset, byte[] source, UIntPtr count);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern UIntPtr gst_buffer_extract(IntPtr buffer, UIntPtr offset, [Out] byte[] target, UIntPtr count);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern void gst_object_unref(IntPtr instance);
    [DllImport(Core, CallingConvention = CallingConvention.Cdecl)] private static extern void gst_mini_object_unref(IntPtr instance);
    [DllImport(App, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr gst_app_sink_try_pull_sample(IntPtr sink, ulong timeout);
    [DllImport(App, CallingConvention = CallingConvention.Cdecl)] private static extern int gst_app_src_push_buffer(IntPtr source, IntPtr buffer);
    [DllImport(App, CallingConvention = CallingConvention.Cdecl)] private static extern ulong gst_app_src_get_current_level_buffers(IntPtr source);
    [DllImport(App, CallingConvention = CallingConvention.Cdecl)] private static extern int gst_app_src_end_of_stream(IntPtr source);
    [DllImport("glib-2.0-0.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void g_error_free(IntPtr error);
    [DllImport("glib-2.0-0.dll", CallingConvention = CallingConvention.Cdecl)] private static extern void g_free(IntPtr memory);
}

internal sealed class VideoRuntimeFailure : IOException
{
    public VideoRuntimeFailure(int diagnosticCode, string message) : base(message) => DiagnosticCode = diagnosticCode;
    public int DiagnosticCode { get; }
}
