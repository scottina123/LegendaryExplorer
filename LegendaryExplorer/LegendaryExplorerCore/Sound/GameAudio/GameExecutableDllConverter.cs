using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorerCore.Sound.GameAudio;

/// <summary>
/// Converts installed Mass Effect Legendary Edition x64 game executables (<c>MassEffect1.exe</c>,
/// <c>MassEffect2.exe</c>, <c>MassEffect3.exe</c>) into loadable Windows x64 DLLs without modifying
/// the source executables.
/// </summary>
public static class GameExecutableDllConverter
{
    private const int ConverterVersion = 1;
    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort ImageNtOptionalHdr64Magic = 0x020B;
    private const ushort ImageFileDll = 0x2000;

    private const int DirectoryEntryImport = 1;
    private const int DirectoryEntrySecurity = 4;
    private const int DirectoryEntryBaseReloc = 5;

    // Non-system game/mod DLLs that audio DSP code never calls. Stripping bink2w64.dll is critical
    // because modded LE installations replace it with the ASI loader, which must never load into LEX.
    private static readonly HashSet<string> StrippedImportDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "bink2w64.dll",
        "oo2core_8_win64.dll",
        "amd_ags_x64.dll",
        "openal32.dll",
        "dinput8.dll",
        "xinput1_4.dll",
    };

    /// <summary>Default cache directory for converted game audio DLLs.</summary>
    public static string DefaultCacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LegendaryExplorerFork", "GameAudioDlls");

    /// <summary>Resolves the installed executable path for an LE game, or <c>null</c> if unavailable.</summary>
    public static string ResolveGameExecutablePath(MEGame game, string gameRootOverride = null)
    {
        string path = game switch
        {
            MEGame.LE1 => LE1Directory.GetExecutablePath(gameRootOverride),
            MEGame.LE2 => LE2Directory.GetExecutablePath(gameRootOverride),
            MEGame.LE3 => LE3Directory.GetExecutablePath(gameRootOverride),
            _ => null
        };
        return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Ensures a converted DLL exists and is up to date for <paramref name="game"/>, returning its path.
    /// </summary>
    public static string EnsureConvertedDll(MEGame game, string cacheDirectory = null, string gameRootOverride = null)
    {
        string exePath = ResolveGameExecutablePath(game, gameRootOverride)
            ?? throw new FileNotFoundException($"Could not locate the installed {game} executable.");
        return EnsureConvertedDllFromExecutable(exePath, game, cacheDirectory);
    }

    /// <summary>
    /// Ensures a converted DLL exists for the specified executable file and returns its path.
    /// </summary>
    public static string EnsureConvertedDllFromExecutable(string sourceExePath, MEGame game, string cacheDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(sourceExePath) || !File.Exists(sourceExePath))
            throw new FileNotFoundException("Game executable not found.", sourceExePath);

        string dir = string.IsNullOrWhiteSpace(cacheDirectory) ? DefaultCacheDirectory : cacheDirectory;
        Directory.CreateDirectory(dir);

        var info = new FileInfo(sourceExePath);
        string stamp = $"v{ConverterVersion}|{Path.GetFullPath(sourceExePath)}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        string baseName = game switch
        {
            MEGame.LE1 => "MassEffect1",
            MEGame.LE2 => "MassEffect2",
            MEGame.LE3 => "MassEffect3",
            _ => Path.GetFileNameWithoutExtension(sourceExePath)
        };

        string dllPath = Path.Combine(dir, $"{baseName}.audio.dll");
        string metaPath = dllPath + ".meta";

        if (File.Exists(dllPath) && File.Exists(metaPath))
        {
            try
            {
                if (string.Equals(File.ReadAllText(metaPath).Trim(), stamp, StringComparison.Ordinal))
                    return dllPath;
            }
            catch (IOException)
            {
                // Fall through and regenerate.
            }
        }

        byte[] converted = ConvertExecutableBytesToDll(File.ReadAllBytes(sourceExePath), out _);
        WriteAtomic(dllPath, converted, ref dllPath, dir, baseName, info.LastWriteTimeUtc.Ticks);
        try
        {
            File.WriteAllText(dllPath + ".meta", stamp);
        }
        catch (IOException)
        {
            // Non-fatal: worst case the DLL is regenerated next session.
        }
        return dllPath;
    }

    /// <summary>
    /// Patches an x64 PE executable image in memory into a relocatable, loadable Windows x64 DLL.
    /// </summary>
    public static byte[] ConvertExecutableBytesToDll(byte[] exeBytes, out PeConversionSummary summary)
    {
        ArgumentNullException.ThrowIfNull(exeBytes);
        byte[] data = (byte[])exeBytes.Clone();
        var span = data.AsSpan();

        if (data.Length < 0x100 || BinaryPrimitives.ReadUInt16LittleEndian(span) != 0x5A4D)
            throw new InvalidDataException("Input is not a valid MZ/PE executable.");

        int eLfanew = BinaryPrimitives.ReadInt32LittleEndian(span[0x3C..]);
        if (eLfanew <= 0 || eLfanew + 0x108 > data.Length)
            throw new InvalidDataException("Invalid PE header offset.");

        if (BinaryPrimitives.ReadUInt32LittleEndian(span[eLfanew..]) != 0x00004550)
            throw new InvalidDataException("Missing PE signature.");

        int coffOffset = eLfanew + 4;
        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(span[coffOffset..]);
        if (machine != ImageFileMachineAmd64)
            throw new NotSupportedException($"Expected an x64 PE image (0x8664), found 0x{machine:X4}.");

        ushort sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(span[(coffOffset + 2)..]);
        ushort optionalHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(span[(coffOffset + 16)..]);
        ushort characteristics = BinaryPrimitives.ReadUInt16LittleEndian(span[(coffOffset + 18)..]);

        int optionalOffset = eLfanew + 24;
        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(span[optionalOffset..]);
        if (magic != ImageNtOptionalHdr64Magic)
            throw new NotSupportedException($"Expected a PE32+ image (0x020B), found 0x{magic:X4}.");

        uint numberOfRvaAndSizes = BinaryPrimitives.ReadUInt32LittleEndian(span[(optionalOffset + 108)..]);
        if (numberOfRvaAndSizes < 6)
            throw new InvalidDataException("PE image does not expose standard data directories.");

        int dataDirOffset = optionalOffset + 112;
        int sectionTableOffset = optionalOffset + optionalHeaderSize;

        var sections = new SectionInfo[sectionCount];
        SectionInfo? relocSection = null;
        for (int i = 0; i < sectionCount; i++)
        {
            int off = sectionTableOffset + i * 40;
            string name = Encoding.ASCII.GetString(span.Slice(off, 8)).TrimEnd('\0');
            uint virtualSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(off + 8)..]);
            uint virtualAddress = BinaryPrimitives.ReadUInt32LittleEndian(span[(off + 12)..]);
            uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(off + 16)..]);
            uint rawPointer = BinaryPrimitives.ReadUInt32LittleEndian(span[(off + 20)..]);
            var sec = new SectionInfo(name, virtualAddress, virtualSize, rawPointer, rawSize);
            sections[i] = sec;
            if (name == ".reloc")
                relocSection = sec;
        }

        // 1. Mark PE image as a DLL so the Windows loader loads and relocates it as a library.
        BinaryPrimitives.WriteUInt16LittleEndian(span[(coffOffset + 18)..], (ushort)(characteristics | ImageFileDll));

        // 2. Restore the full BASERELOC directory size by walking the .reloc section blocks.
        //    Shipping LE1/LE2/LE3 executables leave BASERELOC.Size truncated to 0x20 even though
        //    the entire relocation table (~350k DIR64 entries) is intact in .reloc.
        uint trueRelocSize = 0;
        if (relocSection is { } reloc)
        {
            int pos = (int)reloc.RawPointer;
            int limit = Math.Min(data.Length, (int)(reloc.RawPointer + reloc.RawSize));
            while (pos + 8 <= limit)
            {
                uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(pos + 4)..]);
                if (blockSize < 8 || (blockSize & 1) != 0 || pos + blockSize > limit)
                    break;
                pos += (int)blockSize;
            }
            trueRelocSize = (uint)(pos - reloc.RawPointer);
            if (trueRelocSize == 0)
                throw new InvalidDataException("Executable .reloc section contains no valid relocation blocks.");
            BinaryPrimitives.WriteUInt32LittleEndian(span[(dataDirOffset + DirectoryEntryBaseReloc * 8)..], reloc.VirtualAddress);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(dataDirOffset + DirectoryEntryBaseReloc * 8 + 4)..], trueRelocSize);
        }
        else
        {
            throw new InvalidDataException("Executable has no .reloc section and cannot be relocated as a DLL.");
        }

        // 3. Strip non-system game/mod DLLs (notably bink2w64.dll / ASI loader) from the import table.
        int originalImports = 0;
        int keptImports = 0;
        uint importRva = BinaryPrimitives.ReadUInt32LittleEndian(span[(dataDirOffset + DirectoryEntryImport * 8)..]);
        if (importRva != 0 && TryRvaToFileOffset(sections, importRva, out int importOffset))
        {
            var keptDescriptors = new List<byte[]>();
            while (importOffset + (originalImports + 1) * 20 <= data.Length)
            {
                int descOff = importOffset + originalImports * 20;
                uint oft = BinaryPrimitives.ReadUInt32LittleEndian(span[descOff..]);
                uint nameRva = BinaryPrimitives.ReadUInt32LittleEndian(span[(descOff + 12)..]);
                uint ft = BinaryPrimitives.ReadUInt32LittleEndian(span[(descOff + 16)..]);
                if (oft == 0 && nameRva == 0 && ft == 0)
                    break;

                bool keep = true;
                if (TryRvaToFileOffset(sections, nameRva, out int nameOff))
                {
                    string dllName = ReadNullTerminatedAscii(span, nameOff);
                    if (StrippedImportDlls.Contains(dllName))
                        keep = false;
                }

                if (keep)
                    keptDescriptors.Add(span.Slice(descOff, 20).ToArray());

                originalImports++;
            }

            keptImports = keptDescriptors.Count;
            for (int i = 0; i < keptImports; i++)
                keptDescriptors[i].CopyTo(span.Slice(importOffset + i * 20, 20));

            span.Slice(importOffset + keptImports * 20, (originalImports - keptImports + 1) * 20).Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(
                span[(dataDirOffset + DirectoryEntryImport * 8 + 4)..],
                (uint)((keptImports + 1) * 20));
        }

        // 4. Clear Authenticode signature directory (image is modified), zero entry point so
        //    LoadLibrary does not invoke WinMainCRTStartup, and clear the PE checksum.
        BinaryPrimitives.WriteUInt32LittleEndian(span[(dataDirOffset + DirectoryEntrySecurity * 8)..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(dataDirOffset + DirectoryEntrySecurity * 8 + 4)..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(optionalOffset + 16)..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(optionalOffset + 64)..], 0);

        summary = new PeConversionSummary(trueRelocSize, originalImports, keptImports);
        return data;
    }

    private static void WriteAtomic(string targetPath, byte[] bytes, ref string finalPath, string dir, string baseName, long ticks)
    {
        string tempPath = Path.Combine(dir, $"{baseName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            try
            {
                File.Move(tempPath, targetPath, overwrite: true);
                finalPath = targetPath;
            }
            catch (IOException)
            {
                // Target may be loaded in another LEX instance; fall back to a timestamped copy.
                string altPath = Path.Combine(dir, $"{baseName}.{ticks:X}.audio.dll");
                if (!File.Exists(altPath))
                    File.Move(tempPath, altPath, overwrite: true);
                else
                    File.Delete(tempPath);
                finalPath = altPath;
            }
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore cleanup failure */ }
            }
            throw;
        }
    }

    private static bool TryRvaToFileOffset(SectionInfo[] sections, uint rva, out int fileOffset)
    {
        foreach (var s in sections)
        {
            uint span = Math.Max(s.VirtualSize, s.RawSize);
            if (rva >= s.VirtualAddress && rva < s.VirtualAddress + span)
            {
                uint delta = rva - s.VirtualAddress;
                if (delta < s.RawSize)
                {
                    fileOffset = (int)(s.RawPointer + delta);
                    return true;
                }
            }
        }
        fileOffset = 0;
        return false;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> data, int offset)
    {
        int end = offset;
        while (end < data.Length && data[end] != 0)
            end++;
        return Encoding.ASCII.GetString(data[offset..end]);
    }

    private readonly record struct SectionInfo(string Name, uint VirtualAddress, uint VirtualSize, uint RawPointer, uint RawSize);
}

/// <summary>Summary metadata from converting a game executable to a loadable DLL.</summary>
public readonly record struct PeConversionSummary(uint RelocationTableSize, int OriginalImportCount, int KeptImportCount);
