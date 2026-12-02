param(
    [Parameter(Mandatory)][ValidateSet("AppBlocks.Tests","AppBlocks.InteractiveReports.Tests","AppBlocks.Documents.Tests")] [string] $Project
)

$module = "tests/$Project/bin/Release/net10.0/$Project.dll"
dotnet test --test-modules $module --minimum-expected-tests 1 --fail-skips on --report-xunit-junit --results-directory "artifacts/test-results/$Project"
exit $LASTEXITCODE
