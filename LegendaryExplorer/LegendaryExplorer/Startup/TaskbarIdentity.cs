using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace LegendaryExplorer.Startup;

internal static class TaskbarIdentity
{
    // Keep the local fork separate from official LEX installations in the taskbar.
    internal const string AppId = "LegendaryExplorer.Fork";

    private static readonly PROPERTYKEY[] WindowProperties =
    [
        PKEY.PKEY_AppUserModel_RelaunchCommand,
        PKEY.PKEY_AppUserModel_RelaunchDisplayNameResource,
        PKEY.PKEY_AppUserModel_RelaunchIconResource,
        PKEY.PKEY_AppUserModel_ID
    ];

    internal static unsafe void InitializeProcess()
    {
        fixed (char* id = AppId)
        {
            LogFailure(Win32.SetCurrentProcessExplicitAppUserModelID(id));
        }
    }

    internal static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            UpdateWindow(handle, clear: false);
            // Window properties own native memory and must be cleared before destruction.
            HwndSource.FromHwnd(handle)?.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
            {
                if (message == (int)WM.WM_DESTROY) UpdateWindow(hwnd, clear: true);
                return 0;
            });
        };
    }

    private static unsafe void UpdateWindow(nint handle, bool clear)
    {
        IPropertyStore* store = null;
        HRESULT result = Win32.SHGetPropertyStoreForWindow((HWND)handle, Win32.__uuidof<IPropertyStore>(), (void**)&store);
        if (result.Value < 0)
        {
            LogFailure(result);
            return;
        }

        try
        {
            string executable = Environment.ProcessPath;
            string icon = GetTaskbarIconPath();
            string[] values = clear ? null : [$"\"{executable}\"", "Legendary Explorer", $"{icon},0", AppId];
            // Set the ID last: Windows refreshes the pinning information when it changes.
            for (int i = 0; i < WindowProperties.Length; i++)
            {
                PROPERTYKEY key = WindowProperties[i];
                PROPVARIANT value = default;
                try
                {
                    if (!clear)
                    {
                        fixed (char* text = values[i])
                        {
                            result = Win32.InitPropVariantFromString(text, &value);
                        }
                        if (result.Value < 0)
                        {
                            LogFailure(result);
                            return;
                        }
                    }
                    LogFailure(store->SetValue(&key, &value));
                }
                finally
                {
                    Win32.PropVariantClear(&value);
                }
            }
        }
        finally
        {
            store->Release();
        }
    }

    internal static string GetTaskbarIconPath()
    {
        string icon = Path.Combine(AppContext.BaseDirectory, "LEX_Taskbar_FullSize.ico");
        return File.Exists(icon) ? icon : Environment.ProcessPath;
    }

    private static void LogFailure(HRESULT result)
    {
        if (result.Value < 0)
            Trace.WriteLine($"Could not update LEX taskbar identity: {Marshal.GetExceptionForHR(result.Value)?.Message}");
    }
}
