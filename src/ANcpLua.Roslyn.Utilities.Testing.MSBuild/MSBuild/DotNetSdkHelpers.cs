using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Meziantou.Framework;
using Meziantou.Framework.Threading;
using Microsoft.Deployment.DotNet.Releases;

namespace ANcpLua.Roslyn.Utilities.Testing.MSBuild;

/// <summary>
///     Supported .NET SDK versions for testing.
/// </summary>
/// <remarks>
///     <list type="bullet">
///         <item>Each enum value corresponds to a major .NET SDK release</item>
///         <item>Used by <see cref="DotNetSdkHelpers" /> to download specific SDK versions</item>
///     </list>
/// </remarks>
/// <seealso cref="DotNetSdkHelpers" />
public enum NetSdkVersion
{
    /// <summary>
    ///     .NET 10.0 SDK.
    /// </summary>
    Net100,

    /// <summary>
    ///     .NET 11.0 SDK.
    /// </summary>
    Net110,

    /// <summary>
    ///     The SDK already installed where the tests run: the <c>dotnet</c> that launched them
    ///     (<c>DOTNET_HOST_PATH</c>), else the first <c>dotnet</c> on <c>PATH</c>. Nothing is downloaded and
    ///     the project carries no <c>global.json</c> pin, so the SDK resolves as for any project in that directory.
    /// </summary>
    Ambient
}

/// <summary>
///     Helper for downloading, extracting, and caching .NET SDK versions for integration testing.
/// </summary>
/// <remarks>
///     <para>
///         This class provides functionality to automatically download and cache .NET SDK installations
///         for use in integration tests. SDKs are downloaded from official Microsoft release channels
///         and cached in the user's local application data folder.
///     </para>
///     <list type="bullet">
///         <item>Downloads SDKs from official Microsoft .NET release channels</item>
///         <item>Caches SDKs in <c>%LocalAppData%/ANcpLua/dotnet/{version}</c></item>
///         <item>A keyed async lock within a process and a lock file across processes keep one download per version</item>
///         <item>Automatically detects the current runtime identifier for cross-platform support</item>
///         <item>Handles both ZIP (Windows) and TAR.GZ (Linux/macOS) archive formats</item>
///         <item>Keeps the archive's symbolic links and Unix file modes on Linux and macOS</item>
///         <item>A cache folder without the completion marker comes from 5.2.10 or older: on Linux and macOS it is extracted again, which heals the copies whose links those releases dropped; on Windows it is complete and gets the marker</item>
///     </list>
/// </remarks>
/// <seealso cref="NetSdkVersion" />
public static class DotNetSdkHelpers
{
    /// <summary>
    ///     Shared HTTP client for downloading SDK archives.
    /// </summary>
    private static readonly HttpClient s_httpClient = new();

    /// <summary>
    ///     Cache of resolved SDK paths indexed by version.
    /// </summary>
    private static readonly ConcurrentDictionary<NetSdkVersion, FullPath> s_values = new();

    /// <summary>
    ///     Keyed async lock to prevent concurrent downloads of the same SDK version.
    /// </summary>
    private static readonly KeyedAsyncLock<NetSdkVersion> s_keyedAsyncLock = new();

    /// <summary>
    ///     The file written into a cache folder once its extraction is complete; a folder without it is extracted again.
    /// </summary>
    internal const string CompleteMarkerFileName = ".ancplua-sdk-complete";

    /// <summary>
    ///     Gets the release channel (<c>major.minor</c>) of a downloadable SDK version.
    /// </summary>
    /// <param name="version">The SDK version.</param>
    /// <returns>The channel, such as <c>11.0</c>, or <see langword="null" /> for <see cref="NetSdkVersion.Ambient" />.</returns>
    internal static string? Channel(NetSdkVersion version) => version switch
    {
        NetSdkVersion.Net100 => "10.0",
        NetSdkVersion.Net110 => "11.0",
        _ => null
    };

    /// <summary>
    ///     Gets the path to the dotnet executable for the specified SDK version.
    ///     Downloads and caches the SDK if not already present.
    /// </summary>
    /// <param name="version">The .NET SDK version to retrieve.</param>
    /// <returns>
    ///     The full path to the dotnet executable (<c>dotnet.exe</c> on Windows, <c>dotnet</c> on Unix).
    /// </returns>
    /// <remarks>
    ///     <para>
    ///         This method performs the following operations:
    ///     </para>
    ///     <list type="bullet">
    ///         <item>Checks the in-memory cache for a previously resolved path</item>
    ///         <item>Checks if a complete copy of the SDK (one with the completion marker) exists in the cache directory</item>
    ///         <item>If not, downloads the latest SDK release for the specified major version</item>
    ///         <item>Extracts the SDK, with its symbolic links and file modes, into a temporary sibling folder</item>
    ///         <item>Replaces an incomplete cache folder and moves the new copy to the cache location</item>
    ///     </list>
    ///     <para>
    ///         The SDK is downloaded from the official Microsoft .NET release channels using
    ///         <see cref="ProductCollection" />. The runtime identifier is automatically detected
    ///         to download the appropriate platform-specific archive.
    ///     </para>
    ///     <para>
    ///         Cache location: <c>{LocalApplicationData}/ANcpLua/dotnet/{sdkVersion}</c>. On macOS that is
    ///         <c>~/Library/Application Support/ANcpLua/dotnet</c>, and setting <c>HOME</c> does not move it (measured
    ///         2026-12-12): to test against an empty cache, move that folder aside instead.
    ///     </para>
    /// </remarks>
    /// <exception cref="NotSupportedException">
    ///     Thrown when the specified <paramref name="version" /> is not supported.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the SDK download or extraction fails and the dotnet executable is not found.
    /// </exception>
    /// <seealso cref="NetSdkVersion" />
    /// <seealso cref="ClearCache" />
    public static async Task<FullPath> Get(NetSdkVersion version)
    {
        if (version is NetSdkVersion.Ambient)
            return s_values.GetOrAdd(version, static _ => FindAmbientDotnet());

        if (s_values.TryGetValue(version, out var result))
            return result;

        using (await s_keyedAsyncLock.LockAsync(version).ConfigureAwait(false))
        {
            if (s_values.TryGetValue(version, out result))
                return result;

            var versionString = Channel(version)
                                ?? throw new NotSupportedException($"SDK version {version} is not supported");

            var products = await ProductCollection.GetAsync().ConfigureAwait(false);
            var product = products.Single(a => a.ProductName == ".NET" && a.ProductVersion == versionString);
            var releases = await product.GetReleasesAsync().ConfigureAwait(false);
            var latestRelease = releases.Single(r => r.Version == product.LatestReleaseVersion);
            var latestSdk = latestRelease.Sdks.MaxBy(static sdk => sdk.Version)
                            ?? throw new InvalidOperationException($"No SDK found for .NET {versionString}");

            // Windows is offered as .zip and as .tar.gz (11.0.101); Linux and macOS as .tar.gz only.
            var runtimeIdentifier = RuntimeInformation.RuntimeIdentifier;
            var archiveExtension = OperatingSystem.IsWindows() ? ".zip" : ".gz";
            var file = latestSdk.Files.Single(file =>
                file.Rid == runtimeIdentifier && Path.GetExtension(file.Name) == archiveExtension);
            var finalFolderPath = FullPath.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) / "ANcpLua" /
                                  "dotnet" / latestSdk.Version.ToString();
            var finalDotnetPath = finalFolderPath / (OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            var finalMarkerPath = finalFolderPath / CompleteMarkerFileName;
            if (File.Exists(finalMarkerPath) && File.Exists(finalDotnetPath))
            {
                s_values[version] = finalDotnetPath;
                return finalDotnetPath;
            }

            // The keyed lock covers this process; the lock file covers test processes that run side by side.
            var cacheLock = await AcquireCacheLockAsync(finalFolderPath.Parent / $"{latestSdk.Version}.lock").ConfigureAwait(false);
            await using (cacheLock.ConfigureAwait(false))
            {
                if (!File.Exists(finalMarkerPath) || !File.Exists(finalDotnetPath))
                    await InstallAsync(file.Address, Path.GetExtension(file.Name), finalFolderPath, finalDotnetPath,
                        finalMarkerPath).ConfigureAwait(false);
            }

            if (!File.Exists(finalDotnetPath))
                throw new InvalidOperationException($"SDK download failed. Expected dotnet at: {finalDotnetPath}");

            s_values[version] = finalDotnetPath;
            return finalDotnetPath;
        }
    }

    /// <summary>
    ///     Puts a complete SDK into <paramref name="finalFolderPath" />; the caller holds the cache lock.
    /// </summary>
    private static async Task InstallAsync(Uri address, string extension, FullPath finalFolderPath,
        FullPath finalDotnetPath, FullPath finalMarkerPath)
    {
        // A folder without the marker comes from 5.2.10 or older. Those releases extracted to a temporary folder and
        // moved it here when done, so on Windows, where they unpacked the .zip completely, it is complete; mark it
        // rather than delete a copy that a build server may still run from. On Linux and macOS their extraction
        // dropped the tarball's symbolic links and file modes, so the copy is replaced.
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
                var zip = new ZipArchive(ms);
                await using var zipScope = zip.ConfigureAwait(false);
                await zip.ExtractToDirectoryAsync(tempFolder, true).ConfigureAwait(false);
            }
            else
            {
                var gz = new GZipStream(ms, CompressionMode.Decompress);
                await using var gzScope = gz.ConfigureAwait(false);
                // TarFile keeps the archive's symbolic links and Unix file modes. The SDK tarballs link
                // duplicate files (11.0.101: 426 links, among them Roslyn/bincore/Microsoft.CodeAnalysis.dll),
                // and csc cannot start without them.
                await TarFile.ExtractToDirectoryAsync(gz, tempFolder, overwriteFiles: true).ConfigureAwait(false);
            }

            await File.WriteAllTextAsync(tempFolder / CompleteMarkerFileName, address.ToString()).ConfigureAwait(false);

            if (Directory.Exists(finalFolderPath))
                Directory.Delete(finalFolderPath, recursive: true);
            Directory.Move(tempFolder, finalFolderPath);
        }
        finally
        {
            // A failed or cancelled extraction leaves no partial SDK behind.
            if (Directory.Exists(tempFolder))
                Directory.Delete(tempFolder, recursive: true);
        }
    }

    /// <summary>
    ///     Takes the lock file of one SDK version, waiting while another process holds it (for example while it
    ///     downloads the same SDK). On Linux and macOS <see cref="FileShare.None" /> is an advisory <c>flock</c>,
    ///     which every process using this class honours.
    /// </summary>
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

    /// <summary>
    ///     Clears the in-memory cache of SDK paths.
    /// </summary>
    /// <remarks>
    ///     <list type="bullet">
    ///         <item>Clears only the in-memory path cache, not the downloaded SDKs on disk</item>
    ///         <item>Subsequent calls to <see cref="Get" /> will re-check the disk cache</item>
    ///         <item>Useful for testing scenarios where cache behavior needs to be verified</item>
    ///     </list>
    /// </remarks>
    /// <seealso cref="Get" />
    public static void ClearCache()
    {
        s_values.Clear();
    }

    private static FullPath FindAmbientDotnet()
    {
        var executable = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath && File.Exists(hostPath))
            return FullPath.FromPath(hostPath);

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(directory, executable)))
                return FullPath.FromPath(Path.Combine(directory, executable));

        throw new InvalidOperationException($"No {executable} found through DOTNET_HOST_PATH or PATH.");
    }
}
