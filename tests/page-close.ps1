# Checks that a page calling window.close() closes only its own tab. The WebView2 control would close the whole window
# (see BrowserTab.LetPagesCloseOnlyTheirTab), and a new version of its package could bring that back.
# Runs on a profile of its own, next to a Halcyon you may be using.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'

$dir = Join-Path ([IO.Path]::GetTempPath()) "halcyon-page-close-$(Get-Random)"
New-Item -ItemType Directory $dir | Out-Null
$page = Join-Path $dir 'closes-itself.html'
'<!doctype html><title>Closes itself</title><script>setTimeout(() => window.close(), 6000)</script>' | Set-Content $page
$session = Join-Path $dir 'profile\session.json' # follows the open tabs, two seconds behind

function Wait-Until([scriptblock]$Condition, [string]$What) {
    for ($i = 0; $i -lt 80; $i++) {
        if ($app.HasExited) { throw "Halcyon closed (exit code $($app.ExitCode)) while waiting for: $What" }
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out waiting for: $What"
}
function Test-Tab([string]$Name) { (Test-Path $session) -and (Get-Content $session -Raw) -like "*$Name*" }

$before = $env:HALCYON_DATA_DIR
$env:HALCYON_DATA_DIR = Join-Path $dir 'profile'
try {
    $app = Start-Process $Exe -PassThru
    $null = $app.Handle # keeps the exit code readable
    Wait-Until { Test-Tab 'halcyon://welcome' } 'the first tab'
    Start-Process $Exe "--open-link `"$page`"" # handed to the running one
    Wait-Until { Test-Tab 'closes-itself' } 'the page that closes itself'
    Wait-Until { -not (Test-Tab 'closes-itself') } 'its tab to close'
    if (-not (Test-Tab 'halcyon://welcome')) { throw 'The other tab is gone too' }
    Start-Sleep 2
    if ($app.HasExited) { throw "Halcyon closed (exit code $($app.ExitCode)) after the page did" }
    'Only the tab closed'
}
finally {
    $env:HALCYON_DATA_DIR = $before
    if ($app -and -not $app.HasExited) { taskkill /PID $app.Id /T /F | Out-Null; Start-Sleep 2 }
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}
