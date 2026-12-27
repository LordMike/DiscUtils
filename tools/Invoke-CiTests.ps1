[CmdletBinding(DefaultParameterSetName = 'Test')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Test')]
    [ValidateSet('net46', 'net48', 'net10.0', 'net11.0')]
    [string] $Framework,

    [Parameter(Mandatory, ParameterSetName = 'Summary')]
    [switch] $Summary,

    [string] $ResultsDirectory = 'TestResults'
)

$ErrorActionPreference = 'Stop'
# Inspect each native exit code so a failed project does not skip its siblings.
$PSNativeCommandUseErrorActionPreference = $false
$root = [IO.Path]::GetFullPath($ResultsDirectory)

function Get-TestProjects($tfm) {
    'LibraryTests'
    'RegistrationTests'
    if ($tfm -in 'net10.0', 'net11.0') { 'CorpusTests' }
    if ($tfm -eq 'net11.0') { 'SourceGeneratorTests' }
}

if (!$Summary) {
    $failed = $false
    foreach ($project in Get-TestProjects $Framework) {
        $dir = Join-Path $root "$Framework/$project"
        Write-Host "::group::$project ($Framework)"
        try {
            # A fresh directory prevents a failed invocation from reusing an old TRX.
            New-Item -ItemType Directory -Path $dir -ErrorAction Stop | Out-Null
            $options = @(
                '-c', 'Release', '-f', $Framework, '--no-build', '--no-restore', '-p:TestTfmsInParallel=false',
                '--logger', 'console;verbosity=detailed', '--logger', "trx;LogFileName=$project-$Framework.trx",
                '--results-directory', $dir, '--blame-hang', '--blame-hang-timeout', '5m', '--blame-hang-dump-type', 'mini'
            )
            if ($env:CI_VSTEST_DIAGNOSTICS -eq 'true') {
                $options += '--diag', (Join-Path $dir 'vstest.log')
            }
            dotnet test "Tests/$project/$project.csproj" @options
            $code = $LASTEXITCODE
            Set-Content -LiteralPath (Join-Path $dir 'exit-code.txt') -Value $code
            if ($code -ne 0) { $failed = $true }
        }
        catch {
            Write-Host "::error::$project ($Framework) could not run: $_"
            $failed = $true
        }
        finally { Write-Host '::endgroup::' }
    }
    if ($failed) { exit 1 }
    exit 0
}

function Write-Row($line) {
    Write-Host $line
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $line }
}

Write-Row "### Test results · $env:RUNNER_OS $env:RUNNER_ARCH"
$sdks = dotnet --list-sdks
if ($LASTEXITCODE -ne 0) { throw 'Could not list installed SDKs.' }
Write-Row ("SDKs " + (($sdks -replace ' .*') -join ', '))
Write-Row ''
Write-Row '| Framework | Project | Outcome | Total | Passed | Failed | Skipped | Duration (s) |'
Write-Row '| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |'

$failed = $false
$frameworks = if ($IsWindows) { 'net46', 'net48', 'net10.0', 'net11.0' } else { 'net10.0', 'net11.0' }
foreach ($tfm in $frameworks) {
    foreach ($project in Get-TestProjects $tfm) {
        $dir = Join-Path $root "$tfm/$project"
        try {
            [xml] $trx = Get-Content -Raw -LiteralPath (Join-Path $dir "$project-$tfm.trx")
            $run = $trx.TestRun
            $counts = $run.ResultSummary.Counters
            $results = @($run.Results.UnitTestResult | Where-Object { $_ })
            $skipped = @($results | Where-Object outcome -eq 'NotExecuted').Count
            $total = [int] $counts.total
            $passed = [int] $counts.passed
            $failures = [int] $counts.failed
            $duration = [Math]::Round(([DateTimeOffset]::Parse($run.Times.finish) - [DateTimeOffset]::Parse($run.Times.start)).TotalSeconds, 1)
            $exitCode = Get-Content -Raw -LiteralPath (Join-Path $dir 'exit-code.txt')
            $outcome = $run.ResultSummary.outcome
            if ($exitCode.Trim() -ne '0' -or $outcome -notin 'Completed', 'Passed' -or $failures -ne 0 -or
                $passed -eq 0 -or $results.Count -ne $total -or $total -ne ($passed + $failures + $skipped)) {
                $outcome = "Failed or incomplete (VSTest $($exitCode.Trim()))"
                $failed = $true
            }
            Write-Row "| $tfm | $project | $outcome | $total | $passed | $failures | $skipped | $duration |"
        }
        catch {
            Write-Row "| $tfm | $project | Missing or invalid result | — | — | — | — | — |"
            Write-Host "::error::$project ($tfm): $_"
            $failed = $true
        }
    }
}
Write-Row ''
Write-Row "See the test-results and test-diagnostics artifacts for this runner and attempt. Diagnostics are uploaded when available."
if ($failed) { exit 1 }
