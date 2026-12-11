namespace ANcpLua.Sdk.Tests.Infrastructure;

public enum NetSdkVersion
{
    Net110
}

public readonly record struct NuGetReference(string Name, string Version);

public static class Tfm
{
    public const string NetStandard20 = "netstandard2.0";
    public const string Net110 = "net11.0";
}

public static class Prop
{
    public const string TargetFramework = "TargetFramework";
    public const string OutputType = "OutputType";
}

public static class Val
{
    public const string Library = "Library";
    public const string Exe = "Exe";
}

/// <summary>The project SDKs a consumer's project names; ANcpLua.NET.Sdk comes in through Directory.Build.props.</summary>
public static class ProjectSdk
{
    public const string Default = "Microsoft.NET.Sdk";
    public const string Web = "Microsoft.NET.Sdk.Web";
}
