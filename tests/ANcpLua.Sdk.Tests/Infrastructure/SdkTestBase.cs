using System.Diagnostics.CodeAnalysis;

namespace ANcpLua.Sdk.Tests.Infrastructure;

public abstract class SdkTestBase(PackageFixture fixture)
{
    protected PackageFixture Fixture { get; } = fixture;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The factory returns the builder unowned; every call site wraps the result in `await using`.")]
    protected SdkProjectBuilder CreateProject(params string[] recordedProperties) =>
        SdkProjectBuilder.Create(Fixture).RecordProperties(recordedProperties);
}
