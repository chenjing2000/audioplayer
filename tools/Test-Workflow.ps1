$ErrorActionPreference = 'Stop'
$testScript = Join-Path $PSScriptRoot 'Test.ps1'
if (-not (Test-Path -LiteralPath $testScript)) { throw 'The unified Test.ps1 entry point is missing.' }
. (Join-Path $PSScriptRoot 'Test.Common.ps1')
$global:workflowForceFailure = $false
function global:dotnet { $global:LASTEXITCODE = if ($global:workflowForceFailure) { 1 } else { 0 } }
function global:powershell.exe { $global:LASTEXITCODE = 0 }
try {
    $output = & $testScript -Suite Core *>&1 | Out-String
    if ($output -notmatch 'Failed: 0') { throw 'Core checks did not report success.' }
    Write-Host 'PASS successful commands produce a passing summary'
    $global:workflowForceFailure = $true
    $rejected = $false
    try { & $testScript -Suite Core *> $null } catch { $rejected = $true }
    if (-not $rejected) { throw 'A failed native test was accepted.' }
    Write-Host 'PASS failed native commands reject the test run'
    $global:workflowForceFailure = $false
    $output = & $testScript -Suite Full *>&1 | Out-String
    if ($output -notmatch 'Skipped: [1-9]') { throw 'Missing external media was not reported as skipped.' }
    Write-Host 'PASS unavailable optional integration data is explicitly skipped'

    $fixture = New-TestDirectory
    try {
        $managed = Join-Path $fixture 'tools'
        $dist = Join-Path $fixture 'dist'
        New-Item -ItemType Directory -Path $managed, $dist | Out-Null
        $source = Join-Path $managed 'Managed.ps1'
        [IO.File]::WriteAllText($source, "Write-Host 'ok'")
        [IO.File]::WriteAllText((Join-Path $dist 'Personal.ps1'), [string][char]0x4E2D + ' {')
        [IO.File]::WriteAllText((Join-Path $fixture 'Personal.ps1'), 'if (')
        Test-PowerShellSource $fixture
        Write-Host 'PASS source check ignores scripts outside tools'

        [IO.File]::WriteAllText($source, "# " + [char]0x4E2D)
        $rejected = $false
        try { Test-PowerShellSource $fixture }
        catch {
            if ($_ -notmatch 'English ASCII text only') { throw }
            $rejected = $true
        }
        if (-not $rejected) { throw 'Managed non-ASCII script was accepted.' }
        Write-Host 'PASS source check rejects non-ASCII managed scripts'

        [IO.File]::WriteAllText($source, 'if (')
        $rejected = $false
        try { Test-PowerShellSource $fixture }
        catch {
            if ($_ -notmatch 'PowerShell parsing failed') { throw }
            $rejected = $true
        }
        if (-not $rejected) { throw 'Managed invalid script syntax was accepted.' }
        Write-Host 'PASS source check rejects invalid managed script syntax'
    }
    finally {
        Remove-TestDirectory $fixture
    }
}
finally {
    Remove-Item Function:\dotnet, Function:\powershell.exe
    Remove-Variable workflowForceFailure -Scope Global
}
