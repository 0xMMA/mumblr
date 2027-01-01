# Runs `mumblr` as it is typed, in every shell an agent or a person on Windows has. What counts here cannot be seen in
# a unit test: that the shell waits for the answer, gets to read it, and learns how it ended.
#
#   .github/check-commands.ps1 publish
#
# It writes into the settings of whoever runs it. It is made for a runner.
param([Parameter(Mandatory)] [string] $publish)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$env:PATH = "$(Resolve-Path "$publish/bin");$env:PATH"
$settings = "$env:APPDATA/mumblr/config.json"
$work = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP "commands-$PID")
$failures = 0

function Check([string] $what, [bool] $isRight, $instead) {
    if ($isRight) { Write-Host "ok    $what"; return }
    Write-Host "WRONG $what, but: $instead"
    $script:failures++
}

# Without a pipe of its own, as an agent does it: what the command says goes straight to whoever started the shell.
$shells = [ordered]@{
    'pwsh'       = @{ file = 'a.ps1'; run = { param($f) pwsh -NoProfile -ExecutionPolicy Bypass -File $f 2>&1 }; exit = 'exit $LASTEXITCODE' }
    'powershell' = @{ file = 'a.ps1'; run = { param($f) powershell -NoProfile -ExecutionPolicy Bypass -File $f 2>&1 }; exit = 'exit $LASTEXITCODE' }
    'cmd'        = @{ file = 'a.cmd'; run = { param($f) cmd /d /c $f 2>&1 }; exit = 'exit /b %ERRORLEVEL%' }
    'bash'       = @{ file = 'a.sh'; run = { param($f) & "$env:ProgramFiles/Git/bin/bash.exe" ($f -replace '\\', '/') 2>&1 }; exit = 'exit $?' }
}

function Run([string] $shell, [string] $command) {
    $it = $shells[$shell]
    $file = Join-Path $work $it.file
    $lines = @(if ($shell -eq 'cmd') { '@echo off' }) + $command + $it.exit
    [IO.File]::WriteAllText($file, ($lines -join "`n") + "`n")
    $said = (& $it.run $file | Out-String).Trim()
    return @{ said = $said; exit = $LASTEXITCODE }
}

foreach ($shell in $shells.Keys) {
    $r = Run $shell 'mumblr -?'
    Check "$shell, help" ($r.exit -eq 0 -and $r.said -like 'mumblr * - think out loud*mumblr keyterms add*') "$($r.exit) $($r.said)"

    $r = Run $shell "mumblr keyterms add `"D&D $shell`" Vallaki"
    Check "$shell, add" ($r.exit -eq 0 -and $r.said -like "Added D&D $shell.*") "$($r.exit) $($r.said)"

    $r = Run $shell 'mumblr keyterms'
    Check "$shell, list" ($r.exit -eq 0 -and $r.said -like "*D&D $shell*") "$($r.exit) $($r.said)"

    $r = Run $shell 'mumblr keyterms add "a<b"'
    Check "$shell, refused" ($r.exit -eq 1 -and $r.said -like '*a<b*was not added*') "$($r.exit) $($r.said)"

    $r = Run $shell 'mumblr --bogus'
    Check "$shell, mistyped" ($r.exit -eq 2 -and $r.said -like '*See mumblr --help*') "$($r.exit) $($r.said)"

    $r = Run $shell 'mumblr keyterms remove Vallaki'
    Check "$shell, remove" ($r.exit -eq 0 -and $r.said -like 'Removed Vallaki.') "$($r.exit) $($r.said)"
}

# An umlaut there and back: in through the command line, out as UTF-8.
$word = "$([char]0xDC)berpr$([char]0xFC)fung"
$heard = Join-Path $work 'heard.txt'
mumblr keyterms add $word | Out-Null
Start-Process mumblr -ArgumentList keyterms -NoNewWindow -Wait -RedirectStandardOutput $heard
$terms = (Get-Content $settings -Raw -Encoding utf8 | ConvertFrom-Json).keyterms
Check 'an umlaut in the settings' ($terms -contains $word) ($terms -join ', ')
Check 'an umlaut in the answer' ([IO.File]::ReadAllText($heard, [Text.Encoding]::UTF8).Contains($word)) (Get-Content $heard -Raw)

# A folder: the window opens there, and the shell has long gone on. Through a pipe, which must not stay open with it.
$folder = New-Item -ItemType Directory -Path (Join-Path $work 'a folder')
Push-Location $folder
$clock = [Diagnostics.Stopwatch]::StartNew()
$r = Run 'bash' 'mumblr . | cat'
$waited = $clock.Elapsed.TotalSeconds
Pop-Location
for ($i = 0; $i -lt 60 -and -not (Get-ChildItem $folder -Filter 'dictated-*.md'); $i++) { Start-Sleep -Milliseconds 500 }
Check 'a window opens in that folder' ((Get-ChildItem $folder -Filter 'dictated-*.md').Count -eq 1) "$($r.exit) $($r.said) $((Get-ChildItem $folder).Name)"
Check 'and is not waited for' ($waited -lt 10) "$waited s"

$window = Get-Process mumblr -ErrorAction SilentlyContinue
Check 'there is one of them, and it is the one with the window' (@($window).Count -eq 1 -and $window.Path -eq (Resolve-Path "$publish/mumblr.exe").Path) ($window.Path -join ', ')
$window | Stop-Process -Force

if ($failures -gt 0) { throw "$failures of them went wrong" }
