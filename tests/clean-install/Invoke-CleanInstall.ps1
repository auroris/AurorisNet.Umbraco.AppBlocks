[CmdletBinding()]
param(
    [int] $Port = 5189,
    [Alias('InteractiveReportsFeed')]
    [string] $DependencyFeed = $env:AURORIS_DEPENDENCY_SOURCE
)
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
# A consumer site must not inherit the source checkout's Directory.Build.props and targets.
$run = Join-Path ([IO.Path]::GetTempPath()) ('appblocks-install-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$feed = New-Item -ItemType Directory -Path (Join-Path $run 'feed')
$address = "http://localhost:$Port"
$password = 'Clean!AppBlocks-' + [guid]::NewGuid().ToString('N')
$packageProperties = ([xml](Get-Content (Join-Path $repository 'Directory.Build.props') -Raw)).Project.PropertyGroup
$version = $packageProperties.Version
$umbracoVersion = ([xml](Get-Content (Join-Path $repository 'AppBlocks.Versions.props') -Raw)).Project.PropertyGroup.UmbracoVersion
function Invoke-Checked([string] $Log, [scriptblock] $Command) {
    & $Command *> (Join-Path $run $Log)
    if ($LASTEXITCODE -ne 0) {
        Get-Content (Join-Path $run $Log) -Tail 60
        throw "Command failed; see $run/$Log"
    }
}
function Verify-Site([string] $Site, [string] $Stage) {
    $project = Get-ChildItem -LiteralPath $Site -Filter '*.csproj' | Select-Object -First 1
    $executable = Join-Path $Site "bin/Debug/net11.0/$($project.BaseName).exe"
    $probe = Join-Path $Site 'driver-probe.json'
    if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe }
    $process = Start-Process -FilePath $executable -ArgumentList @('--urls', $address, '--environment', 'Development') -WorkingDirectory $Site -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run "$Stage-server.log") -RedirectStandardError (Join-Path $run "$Stage-server-error.log")
    try {
        $ready = $false
        for ($attempt = 0; $attempt -lt 90; $attempt++) {
            if ($process.HasExited) { throw "Host exited; see $Stage-server-error.log" }
            try { $ready = (Invoke-WebRequest "$address/umbraco" -TimeoutSec 2).StatusCode -eq 200 } catch { }
            # The HTTP listener can answer while the started notification is still seeding and probing drivers.
            if ($Stage -in @('functional', 'restart')) { $ready = $ready -and (Test-Path -LiteralPath $probe) }
            if ($ready) { break }
            Start-Sleep -Seconds 1
        }
        if (!$ready) { throw "Host did not start; see $Stage-server.log" }
        $env:APPBLOCKS_CLEAN_SITE = $Site
        $env:APPBLOCKS_CLEAN_URL = $address
        $env:APPBLOCKS_CLEAN_STAGE = $Stage
        if ($Stage -eq 'core') {
            Invoke-Checked 'wizard-tests.log' { node (Join-Path $PSScriptRoot 'wizard.mjs') }
            Get-Content (Join-Path $run 'wizard-tests.log')
        }
        Invoke-Checked "$Stage-tests.log" { node (Join-Path $PSScriptRoot 'verify.mjs') }
        Get-Content (Join-Path $run "$Stage-tests.log")
    } finally {
        if (!$process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
        $process.Dispose()
    }
    $startup = Get-Content (Join-Path $run "$Stage-server.log") -Raw
    if ($startup -match '\[FTL\]|The factory has not been configured with a proper connection string') {
        throw "Fatal startup error; see $Stage-server.log"
    }
}
Write-Host "Clean install artifacts: $run"
Push-Location $repository
$previous = @{}
foreach ($name in @('APPBLOCKS_CLEAN_SITE', 'APPBLOCKS_CLEAN_URL', 'APPBLOCKS_CLEAN_STAGE')) { $previous[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    Invoke-Checked 'template.log' { dotnet new install "Umbraco.Templates@$umbracoVersion" --force }
    $shared = Join-Path $repository '../AurorisNet.Build/scripts/Invoke-SharedDotnet.ps1'
    $packCommand = if (Test-Path -LiteralPath $shared) { $shared } else { 'dotnet' }
    $plugins = @(Get-ChildItem plugins/*/src/*.csproj,components/*/src/*.csproj)
    # Pack the family as one build graph so each shared layer builds once.
    $packageSolution = [xml]'<Solution />'
    foreach ($project in (Get-ChildItem src/*/*.csproj) + $plugins) {
        $entry = $packageSolution.CreateElement('Project')
        $entry.SetAttribute('Path', $project.FullName)
        $null = $packageSolution.DocumentElement.AppendChild($entry)
    }
    $solutionPath = Join-Path $run 'packages.slnx'
    $packageSolution.Save($solutionPath)
    $config = [xml]@'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="clean" value="feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="clean"><package pattern="AurorisNet.Umbraco.AppBlocks*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
  <config><add key="globalPackagesFolder" value="cache" /></config>
</configuration>
'@
    if ($DependencyFeed) {
        $source = if ($DependencyFeed -match '^https?://') { $DependencyFeed } else { (Resolve-Path -LiteralPath $DependencyFeed).Path }
        $entry = $config.CreateElement('add')
        $entry.SetAttribute('key', 'dependencies')
        $entry.SetAttribute('value', $source)
        $null = $config.configuration.packageSources.AppendChild($entry)
        $mapping = $config.CreateElement('packageSource')
        $mapping.SetAttribute('key', 'dependencies')
        foreach ($package in 'AurorisNet.InteractiveReports*', 'AurorisNet.Pressroom.Client') {
            $pattern = $config.CreateElement('package')
            $pattern.SetAttribute('pattern', $package)
            $null = $mapping.AppendChild($pattern)
        }
        $null = $config.configuration.packageSourceMapping.AppendChild($mapping)
    }
    $configPath = Join-Path $run 'NuGet.Config'
    $config.Save($configPath)
    Invoke-Checked 'pack.log' {
        & $packCommand pack $solutionPath -c Release --artifacts-path (Join-Path $run 'build') -o $feed.FullName --nologo -v minimal "-p:RestoreConfigFile=$configPath" -p:UseInteractiveReportsSource=false -p:UsePressroomSource=false
    }
    foreach ($mode in @('core', 'companions')) {
        $site = Join-Path $run $mode
        if ($mode -eq 'core') {
            Invoke-Checked "new-$mode.log" { dotnet new umbraco -n CleanAppBlocks -o $site --package-management PerProject --models-mode Nothing --no-restore }
        } else {
            Invoke-Checked "new-$mode.log" { dotnet new umbraco -n CleanAppBlocks -o $site --package-management PerProject --development-database-type SQLite --friendly-name 'Clean install tester' --email clean@appblocks.test --password $password --telemetry-level Minimal --models-mode Nothing --no-restore }
        }
        @{ UnattendedUserName = 'Clean install tester'; UnattendedUserEmail = 'clean@appblocks.test'; UnattendedUserPassword = $password } | ConvertTo-Json | Set-Content (Join-Path $site 'test-account.json')
        $packages = if ($mode -eq 'core') { 'AurorisNet.Umbraco.AppBlocks' } else {
            foreach ($plugin in $plugins) { "AurorisNet.Umbraco.$($plugin.BaseName)" }
        }
        foreach ($package in $packages) {
            Invoke-Checked "add-$package.log" { dotnet add "$site/CleanAppBlocks.csproj" package $package --version $version --no-restore }
        }
        $file = Join-Path $site 'appsettings.Development.json'
        $settings = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -AsHashtable
        $settings.Umbraco.CMS.Global = @{ UseHttps = $false }
        $settings.Umbraco.CMS.Plugins = @{ Cachebuster = 'clean-install' }
        $settings.Umbraco.CMS.Security = @{ AllowConcurrentLogins = $true }
        $settings.Umbraco.CMS.WebRouting = @{ UmbracoApplicationUrl = $address }
        $settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $file
        Invoke-Checked "restore-$mode.log" { dotnet restore "$site/CleanAppBlocks.csproj" --configfile "$run/NuGet.Config" --nologo }
        Invoke-Checked "build-$mode.log" { dotnet build "$site/CleanAppBlocks.csproj" --no-restore --nologo -v minimal }
        $schema = Get-Content (Join-Path $site 'appsettings-schema.json') -Raw | ConvertFrom-Json
        $schemaFile = 'appsettings-schema.AppBlocks.json'
        if ("$schemaFile#" -notin $schema.allOf.'$ref' -or !(Test-Path (Join-Path $site $schemaFile))) {
            throw "The $mode package installation did not register the AppBlocks settings schema."
        }
        Verify-Site $site $mode
        if ($mode -eq 'companions') {
            # The empty site above must work without optional drivers. Now install them as a site would.
            $drivers = ([xml](Get-Content (Join-Path $repository 'tests/AppBlocks.Site.Tests/AppBlocks.Site.Tests.csproj') -Raw)).Project.ItemGroup.PackageReference |
                Where-Object { $_.Include -in @('Npgsql', 'Oracle.ManagedDataAccess.Core') }
            if (@($drivers).Count -ne 2) { throw 'The site suite must declare both optional database drivers for the clean-install checks.' }
            foreach ($driver in $drivers) {
                Invoke-Checked "add-$($driver.Include).log" { dotnet add "$site/CleanAppBlocks.csproj" package $driver.Include --version $driver.Version --no-restore }
            }
            $settings.Umbraco.CMS.TypeFinder = @{ AdditionalAssemblyExclusionEntries = @('Oracle.ManagedDataAccess') }
            # Add ordinary website content only after automatic installation has passed on the empty site.
            Copy-Item samples/AppBlocks.Demo/DemoSeed.cs,samples/AppBlocks.Demo/DemoTasks.cs,samples/AppBlocks.Demo/DemoProcedures.cs -Destination $site
            Copy-Item -LiteralPath samples/AppBlocks.Demo/Schema -Destination $site -Recurse
            Copy-Item (Join-Path $PSScriptRoot 'SeedComposer.cs') -Destination $site
            Copy-Item samples/AppBlocks.Demo/Views/* -Destination "$site/Views" -Recurse -Force
            Copy-Item (Join-Path $PSScriptRoot 'Views/CleanDocument.cshtml') -Destination "$site/Views"
            # The seeded scenarios use the signed-in backoffice account on the public form and attachment endpoints.
            $settings.AppBlocks = @{ WebsiteIdentity = @{ IncludeBackOfficeUsers = $true } }
            $settings.AppBlocksDemo = @{ SeedContent = $true }
            $settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $file
            Invoke-Checked 'restore-drivers.log' { dotnet restore "$site/CleanAppBlocks.csproj" --configfile "$run/NuGet.Config" --nologo }
            Invoke-Checked 'build-seeded.log' { dotnet build "$site/CleanAppBlocks.csproj" --no-restore --nologo -v minimal }
            Verify-Site $site 'functional'
            Verify-Site $site 'restart'
        }
        $published = Join-Path $run "publish-$mode"
        Invoke-Checked "publish-$mode.log" { dotnet publish "$site/CleanAppBlocks.csproj" --no-restore --nologo -v minimal -o $published }
        if (Test-Path (Join-Path $published 'oracle/Oracle.ManagedDataAccess.dll')) { throw "The obsolete bundled Oracle driver reached the $mode site's publish output." }
        foreach ($driver in @('Npgsql.dll', 'Oracle.ManagedDataAccess.dll')) {
            if ((Test-Path (Join-Path $published $driver)) -ne ($mode -eq 'companions')) {
                throw "The $mode site's publish output must include $driver only when the site installs it."
            }
        }
    }
    Write-Host "Clean installation checks passed. Results: $run/results"
} finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    Pop-Location
}
