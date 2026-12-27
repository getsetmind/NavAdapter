#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (!$env:DALAMUD_HOME) { $env:DALAMUD_HOME = "$env:APPDATA/XIVLauncher/addon/Hooks/dev" }
    if (!(Test-Path "$env:DALAMUD_HOME/Dalamud.dll")) { throw 'Set DALAMUD_HOME to the Dalamud API 15 SDK directory.' }
    $manifest = Get-Content src/NavAdapter.json -Raw | ConvertFrom-Json
    $version = ([xml](Get-Content src/NavAdapter.csproj -Raw)).Project.PropertyGroup.Version
    if ($manifest.AssemblyVersion -ne "$version.0") { throw 'Manifest and project versions differ.' }
    if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne "v$version") { throw 'Release tag does not match version.' }
    dotnet build src -c Release -warnaserror
    if ($LASTEXITCODE) { throw 'Build failed.' }
    foreach ($project in 'tests', 'tests/Standalone', 'tests/MultiEngine') {
        dotnet run --project $project -c Release
        if ($LASTEXITCODE) { throw "Failed $project" }
    }
    $out = 'src/bin/Release/net10.0-windows'
    Compress-Archive -LiteralPath "$out/NavAdapter.dll","$out/NavAdapter.json","$out/NavAdapter.deps.json",'LICENSE','THIRD_PARTY_NOTICES.md' -DestinationPath latest.zip -Force
    (Get-FileHash latest.zip).Hash.ToLowerInvariant() | Set-Content latest.zip.sha256 -Encoding ascii
} finally { Pop-Location }
