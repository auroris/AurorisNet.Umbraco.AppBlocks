param(
    [Parameter(Mandatory)][string] $Project,
    [string] $FilterClass
)

$file = Get-Item -LiteralPath $Project -ErrorAction Stop
$bin = Join-Path $file.DirectoryName "bin/Release/net10.0"
$results = "artifacts/test-results/$($file.BaseName)"
$options = if ($FilterClass) { '--filter-class', $FilterClass } else { @() }
dotnet test --root-directory $bin --test-modules "$($file.BaseName).dll" --minimum-expected-tests 1 --fail-skips on --report-xunit-junit --results-directory $results @options
$code = $LASTEXITCODE

# The five slowest classes, from the JUnit report, show where a long run spends its time.
$seconds = @{}
foreach ($report in Get-ChildItem -LiteralPath $results -Recurse -Filter *.junit.xml -ErrorAction SilentlyContinue) {
    foreach ($case in ([xml](Get-Content -LiteralPath $report.FullName -Raw)).SelectNodes('//testcase')) {
        $seconds[$case.classname] += [double]$case.time
    }
}
foreach ($class in @($seconds.Keys | Sort-Object { $seconds[$_] } -Descending | Select-Object -First 5)) {
    Write-Host ('  {0,5:0}s {1}' -f $seconds[$class], $class)
}
exit $code
