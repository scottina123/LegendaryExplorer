using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>
    /// Small Windows shell icons by file type (cached per extension), so the changes tree shows the same icons as Explorer and Visual Studio.
    /// Only the extension is used: no file is read.
    /// </summary>
    internal static class ShellIcons
    {
        private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static ImageSource _folder;

        public static ImageSource Folder => _folder ??= Load("folder", FILE_ATTRIBUTE_DIRECTORY);

        public static ImageSource ForFile(string fileName)
        {
            var ext = Path.GetExtension(fileName.TrimEnd('/'));
            if (string.IsNullOrEmpty(ext)) ext = ".";
            if (!Cache.TryGetValue(ext, out var icon))
            {
                icon = Load("file" + ext, FILE_ATTRIBUTE_NORMAL);
                Cache[ext] = icon;
            }
            return icon;
        }

        private static unsafe ImageSource Load(string pseudoName, uint attributes)
        {
            var info = new SHFILEINFOW();
            try
            {
                IntPtr found;
                fixed (char* name = pseudoName) // .NET strings are NUL-terminated
                {
                    found = SHGetFileInfoW(name, attributes, &info, (uint)sizeof(SHFILEINFOW), SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES);
                }
                if (found == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                {
                    return null;
                }
                // The interop bitmap reads the icon handle lazily, so copy its pixels before the handle is destroyed below
                var copy = new WriteableBitmap(Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()));
                copy.Freeze();
                return copy;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (info.hIcon != IntPtr.Zero) DestroyIcon(info.hIcon);
            }
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SMALLICON = 0x1;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

        // Blittable declarations: LEX disables runtime marshalling for its assembly
        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct SHFILEINFOW
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            public fixed char szDisplayName[260];
            public fixed char szTypeName[80];
        }

        [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
        private static extern unsafe IntPtr SHGetFileInfoW(char* pszPath, uint dwFileAttributes, SHFILEINFOW* psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int DestroyIcon(IntPtr hIcon);
    }
}
