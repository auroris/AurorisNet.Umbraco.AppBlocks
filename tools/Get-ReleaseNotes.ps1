param(
    [Parameter(Mandatory)][string] $Version,
    [string] $AdditionalNotes,
    [switch] $IncludeUnreleased,
    [string] $Changelog = (Join-Path $PSScriptRoot '../CHANGELOG.md')
)

$log = Get-Content -LiteralPath $Changelog -Raw
$headings = @($Version)
if ($IncludeUnreleased) { $headings += 'Unreleased' }
foreach ($heading in $headings) {
    $pattern = '(?ms)^## ' + [regex]::Escape($heading) + '[ \t]*\r?\n(.*?)(?=^## |\z)'
    $section = [regex]::Match($log, $pattern)
    if ($section.Success) { break }
}
$parts = if ($section.Success) { $section.Groups[1].Value.Trim() }
(@($parts, $AdditionalNotes) | Where-Object { ![string]::IsNullOrWhiteSpace($_) }) -join "`n`n"
