# Build the packages used by the two plugins from sibling checkouts. Run npm ci
# in AurorisNet.InteractiveReports first. These packages are for testing only.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$feed = New-Item -ItemType Directory -Force -Path (Join-Path $root 'artifacts/dependencies')

function Get-PluginDependencyVersion([string] $Plugin, [string] $Package) {
    $project = [xml](Get-Content -Raw -LiteralPath (Join-Path $root "plugins/$Plugin/src/AppBlocks.$Plugin.csproj"))
    $reference = $project.SelectSingleNode("//PackageReference[@Include='$Package']")
    if (!$reference.Version) { throw "Missing version for $Package in $Plugin." }
    $reference.Version
}

function Invoke-DependencyPack([string] $Project, [string] $Version) {
    dotnet pack $Project -c Release -o $feed.FullName "-p:Version=$Version" --nologo
    if ($LASTEXITCODE) { throw "Packing $Project failed." }
}

Push-Location (Join-Path $root '../AurorisNet.Pressroom')
try {
    Invoke-DependencyPack src/Pressroom.Client (Get-PluginDependencyVersion Documents AurorisNet.Pressroom.Client)
} finally { Pop-Location }

Push-Location (Join-Path $root '../AurorisNet.InteractiveReports')
try {
    npm run build:client
    if ($LASTEXITCODE) { throw 'Building the report client failed.' }
    # Use the checked-in screenshots without starting the Workbench or rewriting the docs.
    node scripts/build-help.mjs
    if ($LASTEXITCODE) { throw 'Building the report help pages failed.' }
    $version = Get-PluginDependencyVersion InteractiveReports AurorisNet.InteractiveReports
    foreach ($project in 'Core', 'AspNetCore', 'Client.Json', 'Client.FileDownload') {
        Invoke-DependencyPack "src/InteractiveReport.$project" $version
    }
} finally { Pop-Location }
