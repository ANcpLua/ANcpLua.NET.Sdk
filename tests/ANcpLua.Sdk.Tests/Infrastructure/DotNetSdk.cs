using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Meziantou.Framework;
using Microsoft.Deployment.DotNet.Releases;

namespace ANcpLua.Sdk.Tests.Infrastructure;

public static class DotNetSdk
{
    // DotNetSdkHelpers in ANcpLua.Roslyn.Utilities.Testing.MSBuild downloads into the same cache folder. It writes this
    // marker into a complete copy since 5.3.1 and locks {version}.lock beside the folder since 6.0.1; with the same name
    // and the same lock file each implementation takes the other's copy and waits while the other downloads.
    internal const string CompleteMarkerFileName = ".ancplua-sdk-complete";

    private static readonly HttpClient s_httpClient = new();
    private static readonly ConcurrentDictionary<NetSdkVersion, FullPath> s_resolved = new();
    private static readonly SemaphoreSlim s_downloadGate = new(1, 1);

    public static async Task<FullPath> GetAsync(NetSdkVersion version)
    {
        if (s_resolved.TryGetValue(version, out var cached))
            return cached;

        await s_downloadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (s_resolved.TryGetValue(version, out cached))
                return cached;

            var versionString = version switch
            {
                NetSdkVersion.Net110 => "11.0",
                _ => throw new NotSupportedException($"SDK version {version} is not supported")
            };

            var products = await ProductCollection.GetAsync().ConfigureAwait(false);
            var product = products.Single(p => p.ProductName == ".NET" && p.ProductVersion == versionString);
            var releases = await product.GetReleasesAsync().ConfigureAwait(false);
            var latestRelease = releases.Single(r => r.Version == product.LatestReleaseVersion);
            var latestSdk = latestRelease.Sdks.MaxBy(static sdk => sdk.Version)
                            ?? throw new InvalidOperationException($"No SDK found for .NET {versionString}");

            var runtimeIdentifier = RuntimeInformation.RuntimeIdentifier;
            // Windows gets both a .zip and a .tar.gz from .NET 11 on; take the native archive per OS.
            var archiveExtension = OperatingSystem.IsWindows() ? ".zip" : ".gz";
            var file = latestSdk.Files.Single(f =>
                f.Rid == runtimeIdentifier && Path.GetExtension(f.Name) == archiveExtension);
            var finalFolderPath = FullPath.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) /
                                  "ANcpLua" / "dotnet" / latestSdk.Version.ToString();
            var finalDotnetPath = finalFolderPath / (OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            var finalMarkerPath = finalFolderPath / CompleteMarkerFileName;
            if (File.Exists(finalMarkerPath) && File.Exists(finalDotnetPath))
                return s_resolved[version] = finalDotnetPath;

            // The gate covers this process; the lock file covers other test processes, those of
            // ANcpLua.Roslyn.Utilities included.
            var cacheLock = await AcquireCacheLockAsync(finalFolderPath.Parent / $"{latestSdk.Version}.lock").ConfigureAwait(false);
            await using (cacheLock.ConfigureAwait(false))
            {
                if (!File.Exists(finalMarkerPath) || !File.Exists(finalDotnetPath))
                    await InstallAsync(file.Address, archiveExtension, finalFolderPath, finalDotnetPath, finalMarkerPath)
                        .ConfigureAwait(false);
            }

            if (!File.Exists(finalDotnetPath))
                throw new InvalidOperationException($"SDK download failed. Expected dotnet at: {finalDotnetPath}");

            return s_resolved[version] = finalDotnetPath;
        }
        finally
        {
            s_downloadGate.Release();
        }
    }

    // Puts a complete SDK into finalFolderPath; the caller holds the cache lock.
    private static async Task InstallAsync(Uri address, string extension, FullPath finalFolderPath,
        FullPath finalDotnetPath, FullPath finalMarkerPath)
    {
        // A folder without the marker was written before the marker existed: by this class, or by DotNetSdkHelpers
        // 5.2.10 and older. On Windows both unpacked the .zip completely, so the copy is complete; mark it rather
        // than delete one a build server may still run from. On Linux and macOS DotNetSdkHelpers dropped the
        // tarball's 426 symbolic links (11.0.101), and csc fails with MSB6006 on such a copy, so it is replaced.
        if (OperatingSystem.IsWindows() && File.Exists(finalDotnetPath))
        {
            await File.WriteAllTextAsync(finalMarkerPath, address.ToString()).ConfigureAwait(false);
            return;
        }

        // Extract next to the cache folder, so the move below stays on one volume.
        var tempFolder = finalFolderPath.Parent / $"{finalFolderPath.Name}.{Guid.NewGuid():N}.tmp";
        try
        {
            var bytes = await s_httpClient.GetByteArrayAsync(address).ConfigureAwait(false);
            Directory.CreateDirectory(tempFolder);
            using var ms = new MemoryStream(bytes);
            if (extension is ".zip")
            {
                using var zip = new ZipArchive(ms);
                await zip.ExtractToDirectoryAsync(tempFolder, true).ConfigureAwait(false);
            }
            else
            {
                // TarFile keeps symbolic links, hard links and Unix file modes. The .NET 11 SDK archives
                // deduplicate Roslyn's assemblies with symlinks (Roslyn/bincore -> sdk root), so an
                // extractor that writes regular files only leaves csc unable to load Microsoft.CodeAnalysis.
                await using var gz = new GZipStream(ms, CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gz, tempFolder, overwriteFiles: true).ConfigureAwait(false);
            }

            await File.WriteAllTextAsync(tempFolder / CompleteMarkerFileName, address.ToString()).ConfigureAwait(false);

            if (Directory.Exists(finalFolderPath))
                Directory.Delete(finalFolderPath, recursive: true);
            Directory.Move(tempFolder, finalFolderPath);
        }
        finally
        {
            // A failed or cancelled download leaves no partial SDK behind.
            if (Directory.Exists(tempFolder))
                Directory.Delete(tempFolder, recursive: true);
        }
    }

    // Takes the lock file of one SDK version, waiting while another process holds it, for example while it downloads
    // the same SDK. On Linux and macOS FileShare.None is an advisory flock, which this class and DotNetSdkHelpers honour.
    private static async Task<FileStream> AcquireCacheLockAsync(FullPath lockPath)
    {
        lockPath.CreateParentDirectory();
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromMinutes(30))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            }
        }
    }
}
