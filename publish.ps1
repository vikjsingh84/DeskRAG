#!/usr/bin/env pwsh
<#
.SYNOPSIS
  Builds DeskRAG as self-contained single-file servers (no .NET or Node needed on the target).

.DESCRIPTION
  For each runtime, writes <Output>/<runtime>/ containing:
    DeskRAG(.exe)       the server with the web UI embedded
    appsettings.json    settings (from deploy/appsettings.json)
    README.txt          deployment notes (from deploy/README.txt)
    data/deskrag.db     the knowledge base, when -Database is given
    embedding-server/   the local embeddings server and model (Windows builds)

  Windows builds also get the embeddings server from -EmbeddingServer (default: embedding-server/), copied to
  <runtime>/embedding-server/ next to the executable. DeskRAG launches it with the app; see EmbeddingServer in
  appsettings.json.

.EXAMPLE
  ./publish.ps1 -Database deploy/ucollect.db
.EXAMPLE
  ./publish.ps1 -Runtimes linux-arm64 -Output out
.EXAMPLE
  ./publish.ps1 -EmbeddingServer ''     # leave the embeddings server out
.EXAMPLE
  ./publish.ps1 -Database deploy/ucollect.db -DemoLogin     # local test build with one-click staff sign-in
#>
param(
    [string[]] $Runtimes = @('win-x64', 'linux-x64'),
    [string] $Output = 'Publish',
    [string] $Database = '',
    [string] $EmbeddingServer = 'embedding-server',
    # Turns on one-click staff sign-in (Auth:DemoLogin) in the published appsettings.json. For local testing only.
    [switch] $DemoLogin
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = [IO.Path]::GetFullPath((Join-Path $root $Output))
$dist = Join-Path $root 'frontend/dist'

if ($Database) {
    $Database = [IO.Path]::GetFullPath((Join-Path $root $Database))
    if (-not (Test-Path $Database)) { throw "Database not found: $Database" }
    foreach ($sidecar in "$Database-wal", "$Database-journal") {
        if ((Test-Path $sidecar) -and (Get-Item $sidecar).Length -gt 0) {
            throw "$sidecar has unsaved changes. Stop the server that uses the database first."
        }
    }
    # Work from a copy: the source may sit inside an output folder that is about to be rebuilt.
    $snapshot = Join-Path ([IO.Path]::GetTempPath()) "deskrag-publish-$PID.db"
    Copy-Item $Database $snapshot -Force
    $Database = $snapshot
}

if ($EmbeddingServer) {
    $EmbeddingServer = [IO.Path]::GetFullPath((Join-Path $root $EmbeddingServer))
    if (-not (Test-Path $EmbeddingServer)) { throw "Embedding server folder not found: $EmbeddingServer (pass -EmbeddingServer '' to skip it)" }
}

Write-Host '==> Building frontend'
Push-Location (Join-Path $root 'frontend')
try {
    if (-not (Test-Path node_modules)) { npm ci; if ($LASTEXITCODE) { throw 'npm ci failed' } }
    npm run build; if ($LASTEXITCODE) { throw 'Frontend build failed' }
} finally { Pop-Location }

foreach ($rid in $Runtimes) {
    $target = Join-Path $out $rid
    Write-Host "==> Publishing $rid to $target"
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }

    dotnet publish (Join-Path $root 'backend/DeskRAG.Api/DeskRAG.Api.csproj') `
        -c Release -r $rid -o $target `
        -p:DeskRagBundle=true "-p:FrontendDist=$dist" --nologo
    if ($LASTEXITCODE) { throw "dotnet publish failed for $rid" }

    # Anything besides the executable is build residue the bundle does not need.
    Get-ChildItem $target | Where-Object { $_.Name -notin 'DeskRAG', 'DeskRAG.exe' } | Remove-Item -Recurse -Force
    Copy-Item (Join-Path $root 'deploy/appsettings.json') $target
    if ($DemoLogin) {
        $settings = Join-Path $target 'appsettings.json'
        $text = Get-Content $settings -Raw
        if ($text -notmatch '"DemoLogin":\s*false') { throw 'Could not find "DemoLogin": false in deploy/appsettings.json' }
        Set-Content $settings ($text -replace '"DemoLogin":\s*false', '"DemoLogin": true') -NoNewline
        Write-Host '    demo sign-in enabled (Auth:DemoLogin = true); do not deploy this build to a shared server'
    }
    Copy-Item (Join-Path $root 'deploy/README.txt') $target
    if ($Database) {
        New-Item -ItemType Directory -Force (Join-Path $target 'data') | Out-Null
        Copy-Item $Database (Join-Path $target 'data/deskrag.db')
    }
    # The embeddings server binaries are Windows builds, so only Windows runtimes get them. They sit beside the
    # executable (not inside it), so they can be replaced or upgraded without rebuilding.
    if ($EmbeddingServer -and $rid -like 'win-*') {
        Write-Host "    copying embeddings server from $EmbeddingServer"
        $dest = Join-Path $target 'embedding-server'
        Copy-Item $EmbeddingServer $dest -Recurse
        Get-ChildItem $dest -Recurse -File -Filter 'README*' | Remove-Item -Force
    }
}

if ($Database) { Remove-Item $Database -Force }
Write-Host "==> Done: $out"
