using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorerCore.Sound.Wwise;

/// <summary>
/// Encodes WAV files to game-ready Wwise media without an installed Wwise authoring tool.
/// </summary>
/// <remarks>
/// LE2 and LE3 mono, stereo and 5.1 audio at the sample rates the game's own banks use is encoded by
/// the built-in encoder, which reproduces Wwise 7110's setups and decoder allocations exactly.
/// Everything else (original ME3, other channel layouts and sample rates) goes to <see cref="ExtendedEncoder"/>.
/// </remarks>
public static class WwiseConversion
{
    /// <summary>
    /// Encoder for input the built-in LE encoder does not cover: original ME3, and LE2/LE3 audio in other channel
    /// layouts or at other sample rates. The desktop app supplies one. Arguments: game, WAV path, sample rate
    /// (0 keeps the input's rate) and cancellation; it returns the encoded media.
    /// </summary>
    public static Func<MEGame, string, int, CancellationToken, byte[]> ExtendedEncoder { get; set; }

    /// <summary>Whether <paramref name="game"/>'s Wwise media can be encoded here.</summary>
    public static bool SupportsEncoding(MEGame game) =>
        game is MEGame.LE2 or MEGame.LE3 || game == MEGame.ME3 && ExtendedEncoder != null;

    /// <summary>Encodes a WAV in memory synchronously. A sample rate of 0 keeps the input's rate.</summary>
    public static byte[] Encode(MEGame game, string wavePath, int sampleRate,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(wavePath)) throw new FileNotFoundException("WAV not found.", wavePath);
        return EncodeCore(game, Path.GetFullPath(wavePath), sampleRate, cancellationToken);
    }

    /// <summary>Encodes a WAV in memory. A sample rate of 0 keeps the input's rate.</summary>
    public static Task<byte[]> EncodeAsync(MEGame game, string wavePath, int sampleRate,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(wavePath)) throw new FileNotFoundException("WAV not found.", wavePath);
        return Task.Run(() => EncodeCore(game, Path.GetFullPath(wavePath), sampleRate, cancellationToken), cancellationToken);
    }

    /// <summary>Converts a WAV file or a folder of WAVs. Returns the output file or folder, respectively.</summary>
    public static Task<string> ConvertAsync(MEGame game, string fileOrFolder, int sampleRate,
        string outputDirectory = null, CancellationToken cancellationToken = default)
    {
        string path = Path.GetFullPath(fileOrFolder);
        bool folder = Directory.Exists(path);
        string[] inputs = folder ? Directory.GetFiles(path, "*.wav") : [path];
        if (inputs.Length == 0) throw new InvalidDataException("No WAV files to convert.");
        outputDirectory ??= Path.Combine(folder ? path : Path.GetDirectoryName(path), "Converted");
        string extension = game == MEGame.ME3 ? ".ogg" : ".wem";
        return Task.Run(() =>
        {
            foreach (string input in inputs)
            {
                if (!File.Exists(input)) throw new FileNotFoundException("WAV not found.", input);
                if (!Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Expected a WAV file: {input}");
            }

            // Stage the batch before publishing any output, including when a later WAV is invalid.
            var temp = Directory.CreateTempSubdirectory("LEX_Wwise_");
            try
            {
                var files = new string[inputs.Length];
                for (int i = 0; i < inputs.Length; i++)
                {
                    files[i] = Path.Combine(temp.FullName, Path.ChangeExtension(Path.GetFileName(inputs[i]), extension));
                    File.WriteAllBytes(files[i], EncodeCore(game, inputs[i], sampleRate, cancellationToken));
                }
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(outputDirectory);
                foreach (string file in files)
                    File.Copy(file, Path.Combine(outputDirectory, Path.GetFileName(file)), true);
                return folder ? outputDirectory : Path.Combine(outputDirectory, Path.GetFileName(files[0]));
            }
            finally
            {
                temp.Delete(true);
            }
        }, cancellationToken);
    }

    private static byte[] EncodeCore(MEGame game, string wavePath, int sampleRate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (game is not (MEGame.LE2 or MEGame.LE3 or MEGame.ME3))
            throw new NotSupportedException($"Wwise encoding is not supported for {game}.");
        ArgumentOutOfRangeException.ThrowIfNegative(sampleRate);

        if (game is MEGame.LE2 or MEGame.LE3 && WwiseVorbisEncoder.TryGetRate(wavePath, sampleRate, out int rate))
            return WwiseVorbisEncoder.Encode(wavePath, rate, cancellationToken);
        if (ExtendedEncoder != null)
            return ExtendedEncoder(game, wavePath, sampleRate, cancellationToken);
        if (game == MEGame.ME3)
            throw new NotSupportedException("Original ME3 encoding needs the extended encoder supplied by Legendary Explorer.");
        // Reports which channel layouts and sample rates the built-in encoder accepts.
        return WwiseVorbisEncoder.Encode(wavePath, sampleRate, cancellationToken);
    }
}
