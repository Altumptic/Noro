#Requires -Version 7
<#
.SYNOPSIS
  The Windows download, before it is signed, is the same bytes built from any folder.

.DESCRIPTION
  Clones the repository at the current commit twice, to two paths of different length, publishes each as the
  release does (self-contained, win-x64, a folder), and compares every file: the app, its libraries and the
  .NET runtime that ships with it. Tor and Monero are not part of the comparison: they are downloaded and
  checked against pinned sums, not built. The signatures and the installer are not compared either, a
  signature carries the time it was made (docs/BUILD_VERIFY.md).

  Exit code 0 means identical. Anything else names the files that differed.
#>
param([string]$Dotnet = "dotnet")

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$commit = git -C $root rev-parse HEAD
$work = Join-Path ([IO.Path]::GetTempPath()) "noro-repro-$([guid]::NewGuid().ToString('N').Substring(0, 8))"

function Publish-Copy([string]$at) {
    git clone --quiet --no-hardlinks $root $at
    if ($LASTEXITCODE -ne 0) { throw "could not clone to $at" }
    git -C $at checkout --quiet $commit
    if ($LASTEXITCODE -ne 0) { throw "could not check out $commit" }
    Push-Location (Join-Path $at "desktop")
    try {
        & $Dotnet publish src/Umbrella.Wallet.App/Umbrella.Wallet.App.csproj -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=false -o (Join-Path $at "out") --nologo | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "publish failed in $at" }
    }
    finally { Pop-Location }
}

function Get-Sums([string]$folder) {
    $sums = @{}
    Get-ChildItem -LiteralPath $folder -Recurse -File | ForEach-Object {
        $sums[$_.FullName.Substring($folder.Length + 1)] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
    return $sums
}

try {
    $a = Join-Path $work "a"
    $b = Join-Path $work "a much longer path/b"
    Publish-Copy $a
    Publish-Copy $b

    $first = Get-Sums (Resolve-Path (Join-Path $a "out")).Path
    $second = Get-Sums (Resolve-Path (Join-Path $b "out")).Path
    $names = @($first.Keys) + @($second.Keys) | Sort-Object -Unique
    $different = @($names | Where-Object { $first[$_] -ne $second[$_] })

    if ($different.Count -gt 0) {
        $different | ForEach-Object { Write-Host "  DIFF  $_" }
        Write-Host "NOT reproducible: $($different.Count) of $($names.Count) files differ."
        exit 1
    }

    Write-Host "Reproducible: $($names.Count) published files are identical from two different folders ($commit)."
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
