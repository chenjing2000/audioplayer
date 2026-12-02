$ErrorActionPreference = 'Stop'
$exeName = 'AudioPlayer.exe'
$settingsName = 'AudioPlayer.settings.json'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('publish-tests-' + [Guid]::NewGuid().ToString('N'))
$scriptPath = Join-Path $PSScriptRoot 'Publish.ps1'
$script:passed = 0
$script:failed = 0

# Replace only the expensive build process; exercise the real publishing script and filesystem.
function global:dotnet {
    $outputIndex = [Array]::IndexOf($args, '-o')
    if ($outputIndex -lt 0) { throw 'Publish must supply a staging output directory.' }
    $output = $args[$outputIndex + 1]
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $output $exeName), 'new-release')
    if ($global:publishTestBuildMode -eq 'extra') {
        [IO.File]::WriteAllText((Join-Path $output 'unexpected.dll'), 'dependency')
    }
    if ($global:publishTestBuildMode -eq 'symbols') {
        [IO.File]::WriteAllText((Join-Path $output 'ReferencedProject.pdb'), 'debug-symbols')
        [IO.File]::WriteAllText((Join-Path $output 'Package.xml'), 'documentation')
    }
    $global:LASTEXITCODE = if ($global:publishTestBuildMode -eq 'failure') { 1 } else { 0 }
}

function Check($condition, $message) {
    if (-not $condition) { throw $message }
}

function Run-Case($name, [scriptblock]$body) {
    $caseRoot = Join-Path $testRoot ([Guid]::NewGuid().ToString('N'))
    $tools = Join-Path $caseRoot 'tools'
    $dist = Join-Path $caseRoot 'dist'
    New-Item -ItemType Directory -Path $tools, $dist, (Join-Path $caseRoot 'docs') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\FFmpeg-Setup.txt') -Destination (Join-Path $caseRoot 'docs\FFmpeg-Setup.txt')
    Copy-Item -LiteralPath $scriptPath -Destination (Join-Path $tools 'Publish.ps1')
    $release = Join-Path $dist $exeName
    $settings = Join-Path $dist $settingsName
    [IO.File]::WriteAllText($release, 'old-release')
    [IO.File]::WriteAllText($settings, 'user-settings')
    $playlist = Join-Path $dist 'AudioPlayer.playlist.json'
    [IO.File]::WriteAllText($playlist, 'user-playlist')
    [IO.File]::WriteAllText((Join-Path $dist 'user-notes.txt'), 'keep-me')
    $global:publishTestBuildMode = 'success'
    try {
        & $body
        Check ((Get-Content -LiteralPath $playlist -Raw) -eq 'user-playlist') 'Playlist changed.'
        Check ((Get-Content -LiteralPath (Join-Path $dist 'user-notes.txt') -Raw) -eq 'keep-me') 'User files changed.'
        Check (@(Get-ChildItem -LiteralPath $dist -Directory -Filter '.publish-*').Count -eq 0) 'Staging directory leaked.'
        $script:passed++
        Write-Host "PASS $name"
    }
    catch {
        $script:failed++
        Write-Host "FAIL ${name}: $_"
    }
}

try {
    Run-Case 'successful update preserves user configuration' {
        & (Join-Path $tools 'Publish.ps1')
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'new-release') 'Release was not updated in dist.'
        Check ((Get-Content -LiteralPath $settings -Raw) -eq 'user-settings') 'Settings changed.'
        $publishedSetup = Join-Path $dist 'FFmpeg-Setup.txt'
        Check (Test-Path -LiteralPath $publishedSetup -PathType Leaf) 'FFmpeg installation instructions were not published.'
        Check ((Get-FileHash -LiteralPath $publishedSetup).Hash -eq (Get-FileHash -LiteralPath (Join-Path $caseRoot 'docs\FFmpeg-Setup.txt')).Hash) 'Published instructions differ from source.'
        [IO.File]::WriteAllText($publishedSetup, 'old-instructions')
        & (Join-Path $tools 'Publish.ps1')
        Check ((Get-FileHash -LiteralPath $publishedSetup).Hash -eq (Get-FileHash -LiteralPath (Join-Path $caseRoot 'docs\FFmpeg-Setup.txt')).Hash) 'Existing instructions were not updated.'
    }
    Run-Case 'reference symbols and XML documentation are excluded from distribution' {
        $global:publishTestBuildMode = 'symbols'
        & (Join-Path $tools 'Publish.ps1')
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'new-release') 'Release with build symbols was rejected.'
        Check (-not (Test-Path -LiteralPath (Join-Path $dist 'ReferencedProject.pdb'))) 'Symbols were distributed.'
    }
    Run-Case 'failed build preserves the existing EXE and settings' {
        $global:publishTestBuildMode = 'failure'
        $rejected = $false
        try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
        Check $rejected 'Failed build was accepted.'
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Failed build replaced release.'
        Check ((Get-Content -LiteralPath $settings -Raw) -eq 'user-settings') 'Failed build changed settings.'
    }
    Run-Case 'unexpected dependency rejects the package without replacing the EXE' {
        $global:publishTestBuildMode = 'extra'
        $rejected = $false
        try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
        Check $rejected 'Multi-file output was accepted.'
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Invalid package replaced release.'
    }
    Run-Case 'missing setup instructions preserve the existing release' {
        Remove-Item -LiteralPath (Join-Path $caseRoot 'docs\FFmpeg-Setup.txt')
        $rejected = $false
        try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
        Check $rejected 'Missing instructions were accepted.'
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Missing instructions replaced the EXE.'
        Check ((Get-Content -LiteralPath $settings -Raw) -eq 'user-settings') 'Settings changed.'
    }
    Run-Case 'locked setup instructions preserve the existing release' {
        $setup = Join-Path $dist 'FFmpeg-Setup.txt'
        [IO.File]::WriteAllText($setup, 'old-instructions')
        $lock = [IO.File]::Open($setup, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
        try {
            $rejected = $false
            try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
            Check $rejected 'Locked instructions were accepted.'
        }
        finally { $lock.Dispose() }
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Locked instructions replaced the EXE.'
        Check ((Get-Content -LiteralPath $setup -Raw) -eq 'old-instructions') 'Locked instructions changed.'
        Check ((Get-Content -LiteralPath $settings -Raw) -eq 'user-settings') 'Settings changed.'
    }
    Run-Case 'directory at setup path preserves existing release and user files' {
        $setup = Join-Path $dist 'FFmpeg-Setup.txt'
        New-Item -ItemType Directory -Path $setup | Out-Null
        $userFile = Join-Path $setup 'user.txt'
        [IO.File]::WriteAllText($userFile, 'keep-me')
        $rejected = $false
        try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
        Check $rejected 'Directory-shaped instructions destination was accepted.'
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Invalid instructions destination replaced the EXE.'
        Check ((Get-Content -LiteralPath $userFile -Raw) -eq 'keep-me') 'User file changed.'
        Check (@(Get-ChildItem -LiteralPath $setup -Force).Count -eq 1) 'Unexpected file was copied into user directory.'
        Check ((Get-Content -LiteralPath $settings -Raw) -eq 'user-settings') 'Settings changed.'
    }
    Run-Case 'locked release is preserved' {
        $setup = Join-Path $dist 'FFmpeg-Setup.txt'
        [IO.File]::WriteAllText($setup, 'old-instructions')
        $lock = [IO.File]::Open($release, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
        try {
            $rejected = $false
            try { & (Join-Path $tools 'Publish.ps1') } catch { $rejected = $true }
            Check $rejected 'Locked release was accepted.'
        }
        finally { $lock.Dispose() }
        Check ((Get-Content -LiteralPath $release -Raw) -eq 'old-release') 'Locked release changed.'
        Check ((Get-Content -LiteralPath $setup -Raw) -eq 'old-instructions') 'Preflight failure changed instructions.'
    }
}
finally {
    Remove-Item Function:\dotnet
    $resolvedRoot = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
Write-Host "Passed: $script:passed; Failed: $script:failed"
if ($script:failed) { exit 1 }
