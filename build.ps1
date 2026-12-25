#!/usr/bin/env pwsh
# Packs the SDK and the templates to artifacts/ with the version CI computes (nuget-publish.yml).

param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [Parameter(ValueFromRemainingArguments = $true)]$RemainingArgs
)

$ErrorActionPreference = "Stop"

Write-Host "Building version: $Version" -ForegroundColor Cyan

# Clean old .nupkg files
Get-ChildItem artifacts/*.nupkg -ErrorAction SilentlyContinue | Remove-Item -Force
Write-Host "Cleaned old .nupkg files"

dotnet pack src/ANcpLua.NET.Sdk.csproj -c Release -o artifacts "-p:Version=$Version" @RemainingArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet pack src/ANcpLua.NET.Sdk.Templates.csproj -c Release -o artifacts "-p:Version=$Version" @RemainingArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
