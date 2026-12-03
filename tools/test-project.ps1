param(
    [Parameter(Mandatory)][string] $Project,
    [string] $FilterClass
)

$file = Get-Item -LiteralPath $Project -ErrorAction Stop
$bin = Join-Path $file.DirectoryName "bin/Release/net10.0"
$options = if ($FilterClass) { '--filter-class', $FilterClass } else { @() }
dotnet test --root-directory $bin --test-modules "$($file.BaseName).dll" --minimum-expected-tests 1 --fail-skips on --report-xunit-junit --results-directory "artifacts/test-results/$($file.BaseName)" @options
exit $LASTEXITCODE
