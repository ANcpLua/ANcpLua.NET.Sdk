using System.Text.Json;
using Meziantou.Framework;

namespace ANcpLua.Sdk.Tests.Infrastructure;

// The .NET SDK the tests build their throwaway consumers with: the one this repository's global.json pins, which the
// consumers build with too. Renovate raises that pin in a pull request, and the tests move with it there. Until
// 2026-12-13 the tests downloaded the newest .NET 11 SDK into a per-user cache instead, so they could test another SDK
// than global.json named, and they shared that cache with DotNetSdkHelpers of ANcpLua.Roslyn.Utilities.
public static class DotNetSdk
{
    private static readonly Lazy<string> s_version = new(ReadPinnedVersion);

    /// <summary>The SDK version in the sdk entry of the repository's global.json.</summary>
    public static string Version => s_version.Value;

    /// <summary>The dotnet host that runs these tests; `dotnet test` names it in DOTNET_HOST_PATH.</summary>
    public static FullPath Host { get; } = ResolveHost();

    private static FullPath ResolveHost()
    {
        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(hostPath) && File.Exists(hostPath))
            return FullPath.FromPath(hostPath);

        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = new FileInfo(Path.Combine(folder, name));
            if (!candidate.Exists)
                continue;
            // /usr/local/bin/dotnet is a link to the host in the installation folder, whose sdk folder the tests need.
            var target = candidate.LinkTarget is not null ? candidate.ResolveLinkTarget(returnFinalTarget: true) : null;
            return FullPath.FromPath(target?.FullName ?? candidate.FullName);
        }

        throw new InvalidOperationException("No dotnet host: DOTNET_HOST_PATH is unset and PATH holds no " + name);
    }

    private static string ReadPinnedVersion()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "global.json")))
            folder = folder.Parent;
        if (folder is null)
            throw new InvalidOperationException("No global.json above " + AppContext.BaseDirectory);

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder.FullName, "global.json")));
        return document.RootElement.GetProperty("sdk").GetProperty("version").GetString()
               ?? throw new InvalidOperationException("global.json names no sdk version");
    }
}
