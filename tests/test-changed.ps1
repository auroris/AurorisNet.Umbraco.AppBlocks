[CmdletBinding()]
param(
    [string] $Base = 'origin/main',
    [switch] $Site,
    [switch] $All,
    [switch] $List
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Find-Files([string[]] $Patterns) {
    foreach ($pattern in $Patterns) {
        foreach ($file in Get-ChildItem -Path (Join-Path $repo $pattern) -File -ErrorAction SilentlyContinue) {
            [IO.Path]::GetRelativePath($repo, $file.FullName).Replace('\', '/')
        }
    }
}

$projects = @(Find-Files @('tests/*/*.Tests.csproj', 'plugins/*/tests/*.Tests.csproj', 'components/*/tests/*.Tests.csproj'))
$browser = @(Find-Files @('tests/ui/*.browser.test.mjs', 'plugins/*/tests/ui/*.browser.test.mjs', 'components/*/tests/ui/*.browser.test.mjs'))
$selection = @{}

function Read-References([string] $Path) {
    $project = [xml](Get-Content -LiteralPath (Join-Path $repo $Path) -Raw)
    @($project.SelectNodes('//ProjectReference') | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Include) })
}

# Plugins and components by project name. The project name is also the migration folder name, and differs
# from the folder under plugins/ or components/. The project references say which plugin a component presents.
$units = @{}
foreach ($path in Find-Files @('plugins/*/src/*.csproj', 'components/*/src/*.csproj')) {
    $name = [IO.Path]::GetFileNameWithoutExtension($path)
    $units[$name] = [pscustomobject]@{ Name = $name; Folder = $path.Substring(0, $path.IndexOf('/src/')); References = @(Read-References $path) }
}
# A default pack is a component that src/AppBlocks references, so the core package installs it.
$defaultPacks = @(Read-References 'src/AppBlocks/AppBlocks.csproj' | Where-Object { $units.ContainsKey($_) -and $units[$_].Folder -like 'components/*' })
# A core change leaves out the InteractiveReports plugin's tests, and those of a component that presents it.
$reportFolders = @('plugins/InteractiveReports') + @($units.Values | Where-Object { $_.Folder -like 'components/*' -and $_.References -contains 'AppBlocks.InteractiveReports' } | ForEach-Object Folder)

function Find-Unit([string] $Folder) { $units.Values | Where-Object Folder -eq $Folder | Select-Object -First 1 }

# The tests of a plugin or component folder, with those of each component that references it: the face of a
# plugin, or the form component whose definitions use a data type component.
function Get-UnitChecks([string] $Folder) {
    ($projects + $browser) -like "$Folder/*"
    $unit = Find-Unit $Folder
    if ($unit) {
        foreach ($component in $units.Values | Where-Object { $_.Folder -like 'components/*' -and $_.References -contains $unit.Name }) {
            ($projects + $browser) -like "$($component.Folder)/*"
        }
    }
}

function Add-Check([string] $Path, [string] $FilterClass = '') {
    if ($selection.ContainsKey($Path) -and !$selection[$Path].FilterClass) { return }
    $selection[$Path] = [pscustomobject]@{
        Path = $Path
        Kind = if ($Path.EndsWith('.csproj')) { 'project' } else { 'browser' }
        Name = [IO.Path]::GetFileNameWithoutExtension($Path)
        FilterClass = $FilterClass
    }
}

function Add-Project([string] $Name, [string] $FilterClass = '') {
    foreach ($path in $projects -like "*/$Name.csproj") { Add-Check $path $FilterClass }
}

# A plugin or component folder. -Core adds what src/AppBlocks selects, for a default pack's code or definitions.
function Add-Unit([string] $Folder, [switch] $Core) {
    $checks = @(Get-UnitChecks $Folder)
    if ($Core) { Add-Project 'AppBlocks.Forms.Tests'; Add-Core -Release }
    elseif (!$checks) { Add-Unrecognised; return }
    foreach ($path in $checks) { Add-Check $path }
    if ($Site) { Add-Project 'AppBlocks.Site.Tests' }
}

function Add-Core([switch] $Release) {
    Add-Project 'AppBlocks.Tests'
    Add-Project 'AppBlocks.Site.Tests'
    if ($Release) { Add-Project 'AppBlocks.Release.Tests' }
    foreach ($path in ($projects + $browser) -match '^(plugins|components)/') {
        if (!($reportFolders | Where-Object { $path -like "$_/*" })) { Add-Check $path }
    }
    foreach ($path in $browser -like 'tests/ui/*') { Add-Check $path }
}

# The project references are the source of truth for the transitive layer consumers.
$layers = @{}
foreach ($path in Find-Files 'src/AppBlocks.*/*.csproj') {
    $name = [IO.Path]::GetFileNameWithoutExtension($path)
    if ($name -eq 'AppBlocks.Testing') { continue }
    $project = [xml](Get-Content -LiteralPath (Join-Path $repo $path) -Raw)
    $layers[$name] = @($project.SelectNodes('//ProjectReference') | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Include) })
}
function Add-Layer([string] $Name) {
    $affected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [void]$affected.Add($Name)
    do {
        $previous = $affected.Count
        foreach ($layer in $layers.Keys) {
            if ($affected.Overlaps([string[]]$layers[$layer])) { [void]$affected.Add($layer) }
        }
    } while ($previous -ne $affected.Count)
    foreach ($layer in $affected) { Add-Project "$layer.Tests" }
    Add-Core
}

function Add-Unrecognised {
    Add-Core -Release
    foreach ($layer in $layers.Keys) { Add-Project "$layer.Tests" }
}

# git from PATH, or the copy GitHub Desktop installs when PATH has none.
$git = (Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$git -and $env:LOCALAPPDATA) {
    $git = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'GitHubDesktop/app-*/resources/app/git/cmd/git.exe') -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1 -ExpandProperty FullName
}

function Read-Git([string[]] $Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($git ? $git : 'git')
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $repo
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $output = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode) { throw "git $($Arguments[0]) failed ($($process.ExitCode))." }
        return $output
    } finally { $process.Dispose() }
}

function Get-ChangedPaths {
    $commit = (Read-Git @('rev-parse', '--verify', '--end-of-options', "$Base^{commit}")).Trim()
    # --no-renames reports both paths of a committed rename. Porcelain -z puts the old path
    # of a staged or working rename in a separate record, after the destination.
    (Read-Git @('diff', '--name-only', '--no-renames', '-z', "$commit...HEAD", '--')).Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
    $status = (Read-Git @('status', '--porcelain=v1', '-z', '--untracked-files=all')).Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
    for ($i = 0; $i -lt $status.Length; $i++) {
        $record = $status[$i]
        $record.Substring(3)
        if ($record.Substring(0, 2) -match '[RC]') { $status[++$i] }
    }
}

if (!$All) {
    try { $paths = @(Get-ChangedPaths | Sort-Object -Unique) }
    catch { Write-Warning "$($_.Exception.Message) Selecting all tests."; $All = $true }
}
if ($All) {
    foreach ($path in $projects + $browser) { Add-Check $path }
} else {
    foreach ($path in $paths) {
        switch -Regex ($path) {
            '^docs/site-integration\.md$|^src/AppBlocks/SettingsSchema/' {
                Add-Project 'AppBlocks.Site.Tests' 'AurorisNet.AppBlocks.InteractiveReports.Tests.SettingsSchemaTests'
                break
            }
            '^docs/business-rules\.md$' {
                Add-Project 'AppBlocks.Tests'
                foreach ($check in Get-UnitChecks 'plugins/AntiSpam') { Add-Check $check }
                break
            }
            '^docs/fields\.md$' {
                Add-Project 'AppBlocks.Release.Tests' 'AurorisNet.AppBlocks.Tests.DefinitionKeyTests'
                break
            }
            '^src/AppBlocks.Testing/(Attachments|Reports|PaperReports)Client\.cs$' {
                Add-Unit ('plugins/' + @{ Attachments = 'Attachments'; Reports = 'InteractiveReports'; PaperReports = 'Documents' }[$Matches[1]])
                break
            }
            '^(plugins|components)/([^/]+)/' {
                $folder = "$($Matches[1])/$($Matches[2])"
                $unit = Find-Unit $folder
                Add-Unit $folder -Core:($unit -and $defaultPacks -contains $unit.Name -and $path -like "$folder/src/*")
                break
            }
            '^Migrations/[^/]+/(AppBlocks\.[^/]+)/' {
                $name = $Matches[1]
                Add-Project 'AppBlocks.Release.Tests'
                if ($units.ContainsKey($name)) { Add-Unit $units[$name].Folder -Core:($defaultPacks -contains $name) }
                else { Add-Unrecognised }
                break
            }
            '^Migrations/Runtime/Setup/OwnedNodes\.Factories\.cs$' { Add-Layer 'AppBlocks.DataSources.Published'; break }
            '^Migrations/Runtime/Setup/' { Add-Layer 'AppBlocks.Definitions'; break }
            '^Migrations/Runtime/(Databases/|[^/]+\.cs$)' { Add-Layer 'AppBlocks.Databases'; break }
            '^tests/AppBlocks\.TestSupport/ShippedBlocks\.cs$' { Add-Project 'AppBlocks.Forms.Tests'; Add-Core -Release; break }
            '^tests/(AppBlocks\.TestFixtures/|LayerTestProject\.props$|TestProject\.props$)' { Add-Unrecognised; break }
            '^tests/(AppBlocks\.(?!Tests/)[^/]+\.Tests)/' { Add-Project $Matches[1]; break }
            '^src/(AppBlocks\.(?!Testing/)[^/]+)/' {
                if ($layers.ContainsKey($Matches[1])) { Add-Layer $Matches[1]; break }
                Add-Unrecognised
                break
            }
            '^src/(AppBlocks|AppBlocks\.Testing)/|^Migrations/([^/]+/AppBlocks|Testing)/|^tests/AppBlocks\.(Tests|TestSupport)/' {
                Add-Core -Release
                break
            }
            '^docs/|\.md$' { break }
            default { Add-Unrecognised }
        }
    }
}

$checks = @($selection.Values | Sort-Object Path)
if ($List) { $checks; return }
Push-Location -LiteralPath $repo
try {
    # A source checkout that shares outputs with AppHost uses the same build lock.
    $wrapper = Join-Path $repo '../AurorisNet.Build/scripts/Invoke-SharedDotnet.ps1'
    $dotnet = if (Test-Path $wrapper) { $wrapper } else { 'dotnet' }
    foreach ($check in $checks | Where-Object Kind -eq project) {
        $arguments = @('test', '--project', $check.Path)
        if ($check.FilterClass) { $arguments += '--filter-class', $check.FilterClass }
        & $dotnet @arguments
        if ($LASTEXITCODE) { throw "Tests failed in $($check.Path)." }
    }
    $files = @($checks | Where-Object Kind -eq browser | ForEach-Object Path)
    if ($files) {
        & node --test --test-concurrency=1 @files
        if ($LASTEXITCODE) { throw 'Browser tests failed.' }
    }
} finally { Pop-Location }
