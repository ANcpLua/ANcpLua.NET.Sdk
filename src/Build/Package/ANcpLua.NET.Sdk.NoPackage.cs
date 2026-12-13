// NuGet compiles this file, packed as contentFiles/cs/any/, into a C# project that references ANcpLua.NET.Sdk as a
// package. build/ANcpLua.NET.Sdk.props fails such a build first with ANCPSDK004; a reference with
// ExcludeAssets="build;buildTransitive" skips that file and built without the rule set and without a word
// (debunk D4.5, 2026-12-11), so the compiler stops it here. Only a reference that excludes contentFiles as well
// gets past both, and such a reference adds nothing to the project at all.
#error ANCPSDK004: ANcpLua.NET.Sdk 6 is an MSBuild SDK, not a package: this reference brings no rule set, also with ExcludeAssets. Remove the PackageReference or GlobalPackageReference to ANcpLua.NET.Sdk, put <Sdk Name="ANcpLua.NET.Sdk" /> in the root Directory.Build.props and pin the version under msbuild-sdks in global.json (README of ANcpLua.NET.Sdk, 'Moving to 6.0').
