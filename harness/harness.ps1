# Runs the tracking harness with the settings of this folder.
#
#   .\harness.ps1 run                      runs every row of experiments.csv
#   .\harness.ps1 run --only velocity*     runs the rows whose name matches
#   .\harness.ps1 report                   rebuilds the index and the report
#   .\harness.ps1 scene --name <dataset> --animals 4 --duration 300
#
# The harness program is built from the package repository named in harness.json, which is this computer's
# copy of harness.example.json.
param(
    [Parameter(Position = 0)][string]$Command = "run",
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$config = Join-Path $here "harness.json"
if (-not (Test-Path $config)) {
    throw "harness.json is missing. Copy harness.example.json to harness.json and set the folders of this computer in it."
}
$settings = Get-Content $config -Raw | ConvertFrom-Json
$project = Join-Path $settings.packageRepository "tools\TrackingHarness"

$arguments = @("run", "--project", $project, "-c", "Release", "--", $Command, "--config", $config)
if ($Command -eq "run" -and -not ($Rest -contains "--experiments")) {
    $arguments += @("--experiments", (Join-Path $here "experiments.csv"))
}
if ($Rest) { $arguments += $Rest }
& dotnet @arguments
exit $LASTEXITCODE
