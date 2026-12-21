using System;
using System.IO;
using Microsoft.Win32;

namespace Tarsnezet.Preview.Core;

internal static class WindowsStartup
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Tarsnezet";

    public static void EnsureDefaultEnabled(string dataDirectory)
    {
        try
        {
            var marker = Path.Combine(dataDirectory, "startup-configured");
            if (File.Exists(marker))
                return;
            if (SetEnabled(true))
            {
                Directory.CreateDirectory(dataDirectory);
                File.WriteAllText(marker, "");
            }
        }
        catch
        {
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (key is null)
                return false;
            if (enabled)
            {
                var exePath = typeof(WindowsStartup).Assembly.Location;
                if (string.IsNullOrWhiteSpace(exePath))
                    return false;
                key.SetValue(ValueName, $"\"{exePath}\" --talcan");
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
