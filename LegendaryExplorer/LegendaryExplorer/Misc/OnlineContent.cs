using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace LegendaryExplorer.Misc
{
    /// <summary>
    /// Methods called from OnlineContent should be done only from background threads as they will block the current thread.
    /// </summary>
    public static class OnlineContent
    {
        private static readonly HttpClient SharedHttpClient = new();

        private static void DownloadToStream(string url, Stream destination, Action<long, long> progressCallback)
        {
            using var response = SharedHttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();

            long totalBytes = response.Content.Headers.ContentLength ?? -1L;
            using var contentStream = response.Content.ReadAsStream();
            var buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;
            while ((bytesRead = contentStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                destination.Write(buffer, 0, bytesRead);
                totalRead += bytesRead;
                progressCallback?.Invoke(totalRead, totalBytes);
            }
        }

        public static string EnsureStaticExecutable(string staticExecutableName, Action<long, long> progressCallback = null, string hash = null)
        {
            string staticExecutable = Path.Combine(AppDirectories.StaticExecutablesDirectory, staticExecutableName);
            if (!File.Exists(staticExecutable)) //In future we will want to have a way to hash check this or something so we can update this if necessary without user intervention.
            {
                var fullURL = AppDirectories.StaticFilesBaseURL + staticExecutableName;
                try
                {
                    using var fileStream = File.Create(staticExecutable);
                    DownloadToStream(fullURL, fileStream, progressCallback);
                    return null;
                }
                catch (Exception ex)
                {
                    if (File.Exists(staticExecutable))
                        File.Delete(staticExecutable);
                    return ex.Message;
                }
            }

            return null; //File exists
        }

        public static string EnsureStaticZippedExecutable(string staticZipName, string foldername, string executablename, Action<long, long> progressCallback = null, string hash = null, bool forceDownload = false)
        {
            string staticExecutable = Path.Combine(AppDirectories.StaticExecutablesDirectory, foldername, executablename);
            if (forceDownload || !File.Exists(staticExecutable)) //In future we will want to have a way to hash check this or something so we can update this if necessary without user intervention.
            {
                var fullURL = AppDirectories.StaticFilesBaseURL + staticZipName;
                try
                {
                    Debug.WriteLine("Fetching zip via " + fullURL);
                    using var memoryStream = new MemoryStream();
                    DownloadToStream(fullURL, memoryStream, progressCallback);
                    memoryStream.Position = 0;
                    using var za = new ZipArchive(memoryStream);
                    var outputdir = Directory.CreateDirectory(Path.Combine(AppDirectories.StaticExecutablesDirectory, foldername)).FullName;
                    za.ExtractToDirectory(outputdir, true);
                    return null;
                }
                catch (Exception ex)
                {
                    if (File.Exists(staticExecutable))
                        File.Delete(staticExecutable);
                    return ex.Message;
                }
            }

            return null; //File exists
        }
    }
}
