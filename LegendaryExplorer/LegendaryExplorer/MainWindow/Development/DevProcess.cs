using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;

namespace LegendaryExplorer.MainWindow.Development
{
    internal sealed record DevProcessResult(int ExitCode, string StdOut, string StdErr)
    {
        public bool Success => ExitCode == 0;

        /// <summary>The most useful single message for a failed command: its last error output, else its last output.</summary>
        public string ErrorSummary
        {
            get
            {
                var text = string.IsNullOrWhiteSpace(StdErr) ? StdOut : StdErr;
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(l => !l.StartsWith("warning: in the working copy of", StringComparison.Ordinal)).ToArray();
                return lines.Length == 0 ? $"exit code {ExitCode}" : string.Join(Environment.NewLine, lines.TakeLast(4));
            }
        }
    }

    /// <summary>
    /// Runs the external tools used by Settings > Development (git, Git Credential Manager, MSBuild, dotnet) asynchronously with no window.
    /// </summary>
    internal static class DevProcess
    {
        public static async Task<DevProcessResult> RunAsync(string executable, IEnumerable<string> arguments, string workingDirectory,
            IReadOnlyDictionary<string, string> environment = null, string standardInput = null,
            Action<string> onOutputLine = null, CancellationToken cancellationToken = default)
        {
            var stdOut = new StringBuilder();
            var stdErr = new StringBuilder();
            PipeTarget outTarget = PipeTarget.ToStringBuilder(stdOut, Encoding.UTF8);
            PipeTarget errTarget = PipeTarget.ToStringBuilder(stdErr, Encoding.UTF8);
            if (onOutputLine != null)
            {
                outTarget = PipeTarget.Merge(outTarget, PipeTarget.ToDelegate(onOutputLine, Encoding.UTF8));
                errTarget = PipeTarget.Merge(errTarget, PipeTarget.ToDelegate(onOutputLine, Encoding.UTF8));
            }

            var command = Cli.Wrap(executable)
                .WithArguments(arguments)
                .WithWorkingDirectory(workingDirectory ?? Environment.CurrentDirectory)
                .WithValidation(CommandResultValidation.None)
                .WithStandardOutputPipe(outTarget)
                .WithStandardErrorPipe(errTarget)
                .WithStandardInputPipe(standardInput == null ? PipeSource.Null : PipeSource.FromString(standardInput, new UTF8Encoding(false)));
            if (environment != null)
            {
                command = command.WithEnvironmentVariables(environment);
            }

            var result = await command.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            return new DevProcessResult(result.ExitCode, stdOut.ToString(), stdErr.ToString());
        }

        /// <summary>Finds an executable on PATH, then in the given fallback locations.</summary>
        public static string FindExecutable(string fileName, params string[] fallbacks)
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), fileName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry
                }
            }
            return fallbacks.FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f));
        }

        public static bool IsSameOrUnder(string path, string directory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory)) return false;
            var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.TrimEndingDirectorySeparator(full), Path.TrimEndingDirectorySeparator(dir), StringComparison.OrdinalIgnoreCase);
        }
    }
}
