using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Zapret.App;

/// <summary>Small window chrome helpers that the standard WPF properties do not cover.</summary>
internal static class WindowChrome
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>Matches the native title bar to the selected theme.</summary>
    public static void UseThemeTitleBar(Window window, bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            var value = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
        }
        catch
        {
            // older Windows builds use the system title bar
        }
    }
}
