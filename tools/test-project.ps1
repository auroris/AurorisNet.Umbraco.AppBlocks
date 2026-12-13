param(
    [Parameter(Mandatory)][string] $Project,
    [string] $FilterClass,
    # Processes to divide the project's test classes over. Umbraco keeps state in static fields, so the site tests in
    # one process run one after another; several processes run them side by side.
    [ValidateRange(1, 16)][int] $Shards = 1
)

$file = Get-Item -LiteralPath $Project -ErrorAction Stop
$bin = Join-Path $file.DirectoryName "bin/Release/net10.0"
$results = "artifacts/test-results/$($file.BaseName)"

# Prints the slowest classes of a run from its JUnit reports, which shows which ones need a timing in test-timings.json.
function Show-SlowClasses([string] $Folder) {
    $seconds = @{}
    foreach ($report in Get-ChildItem -LiteralPath $Folder -Recurse -Filter *.junit.xml -ErrorAction SilentlyContinue) {
        foreach ($case in ([xml](Get-Content -LiteralPath $report.FullName -Raw)).SelectNodes('//testcase')) {
            $seconds[$case.classname] += [double]$case.time
        }
    }
    foreach ($class in @($seconds.Keys | Sort-Object { $seconds[$_] } -Descending | Select-Object -First 5)) {
        Write-Host ('  {0,5:0}s {1}' -f $seconds[$class], $class)
    }
}

if ($FilterClass -or $Shards -le 1) {
    $options = if ($FilterClass) { '--filter-class', $FilterClass } else { @() }
    dotnet test --root-directory $bin --test-modules "$($file.BaseName).dll" --minimum-expected-tests 1 --fail-skips on --report-xunit-junit --results-directory $results @options
    $code = $LASTEXITCODE
    Show-SlowClasses $results
    exit $code
}

$ErrorActionPreference = 'Stop'
$extension = if ($IsWindows) { '.exe' } else { '' }
$exe = (Get-Item -LiteralPath (Join-Path $bin "$($file.BaseName)$extension")).FullName

# A class nobody lists would never run, so the classes come from the test executable itself.
$testName = '^\s+((?:\w+\.)+\w+)\.\w+\s*(\(|$)'
$listed = & $exe --list-tests --no-ansi
if ($LASTEXITCODE) { throw "Listing the tests failed with exit code $LASTEXITCODE." }
$tests = @($listed | ForEach-Object { if ($_ -match $testName) { $Matches[1] } })
$found = if (($listed -join "`n") -match 'found (\d+) test') { [int]$Matches[1] } else { -1 }
if ($tests.Count -ne $found -or !$tests.Count) { throw "The test list names $found tests, of which $($tests.Count) could be read." }
$classes = @($tests | Sort-Object -Unique)

# tests/test-timings.json holds the seconds each slow class took in CI. A class without one counts as ten seconds:
# most classes start no site and take a second or two, and the file lists the slow ones.
$timingsFile = Join-Path $PSScriptRoot '../tests/test-timings.json'
$timings = if (Test-Path -LiteralPath $timingsFile) { Get-Content -LiteralPath $timingsFile -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
function Get-Seconds([string] $Class) { if ($timings.ContainsKey($Class)) { [double]$timings[$Class] } else { 10.0 } }

# The longest classes first, each to the process with the least so far.
$Shards = [Math]::Min($Shards, $classes.Count)
$plan = @(1..$Shards | ForEach-Object { @{ Number = $_; Classes = [Collections.Generic.List[string]]::new(); Seconds = 0.0 } })
foreach ($class in $classes | Sort-Object @{ Expression = { Get-Seconds $_ }; Descending = $true }, @{ Expression = { $_ } }) {
    $shard = $plan | Sort-Object { $_.Seconds }, { $_.Number } | Select-Object -First 1
    $shard.Classes.Add($class)
    $shard.Seconds += Get-Seconds $class
}

$clock = [Diagnostics.Stopwatch]::StartNew()
$failed = $false
$ran = 0
$executed = 0
try {
    foreach ($shard in $plan) {
        $shard.Folder = [IO.Path]::GetFullPath((Join-Path $results "shard-$($shard.Number)"))
        [IO.Directory]::CreateDirectory($shard.Folder) | Out-Null
        $info = [Diagnostics.ProcessStartInfo]::new($exe)
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $info.WorkingDirectory = (Get-Item -LiteralPath $bin).FullName
        foreach ($class in $shard.Classes) { $info.ArgumentList.Add('--filter-class'); $info.ArgumentList.Add($class) }
        # A process can draw only explicit tests, which it reports as not run, so the check that tests ran covers the
        # processes together, below, in place of each process's --minimum-expected-tests. Exit code 8 means none ran.
        foreach ($argument in '--ignore-exit-code', '8', '--fail-skips', 'on', '--report-xunit-junit', '--results-directory', $shard.Folder, '--no-progress', '--no-ansi') {
            $info.ArgumentList.Add($argument)
        }
        $shard.Process = [Diagnostics.Process]::Start($info)
        $shard.Output = $shard.Process.StandardOutput.ReadToEndAsync()
        $shard.Error = $shard.Process.StandardError.ReadToEndAsync()
    }
    Write-Host "Running $($tests.Count) tests of $($classes.Count) classes in $Shards processes."

    $waiting = [Collections.Generic.List[object]]::new($plan)
    while ($waiting.Count) {
        Start-Sleep -Milliseconds 500
        foreach ($shard in @($waiting | Where-Object { $_.Process.HasExited })) {
            $waiting.Remove($shard) | Out-Null
            $shard.Process.WaitForExit()
            $output = $shard.Output.GetAwaiter().GetResult() + $shard.Error.GetAwaiter().GetResult()
            Set-Content -LiteralPath (Join-Path $shard.Folder 'output.log') -Value $output
            $total = if ($output -match '(?m)^\s+total: (\d+)') { [int]$Matches[1] } else { 0 }
            $failures = if ($output -match '(?m)^\s+failed: (\d+)') { [int]$Matches[1] } else { 0 }
            $succeeded = if ($output -match '(?m)^\s+succeeded: (\d+)') { [int]$Matches[1] } else { 0 }
            $ran += $total
            $executed += $succeeded + $failures
            $passed = $shard.Process.ExitCode -eq 0
            if (!$passed) { $failed = $true }
            Write-Host ('Process {0}: {1} tests of {2} classes, {3} failed, after {4:mm\:ss}{5}' -f $shard.Number, $total, $shard.Classes.Count, $failures,
                $clock.Elapsed, $(if ($passed) { '' } else { " (exit code $($shard.Process.ExitCode))" }))
            # A process that passed has nothing more to say than its line above.
            if (!$passed) { Write-Host $output }
        }
    }
} finally {
    # An interrupted run would otherwise leave sites running on their temporary folders.
    foreach ($shard in $plan) { if ($shard.Process -and !$shard.Process.HasExited) { $shard.Process.Kill($true) } }
}

if ($ran -ne $tests.Count) {
    $failed = $true
    Write-Host "$($tests.Count) tests were listed and $ran ran."
}
if (!$executed) {
    $failed = $true
    Write-Host 'No test ran.'
}
Show-SlowClasses $results
Write-Host ('{0} after {1:mm\:ss}.' -f $(if ($failed) { 'Failed' } else { 'Passed' }), $clock.Elapsed)
exit $(if ($failed) { 1 } else { 0 })
