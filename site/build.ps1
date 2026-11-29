#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds the docs site: the docs app at the root and the live demo in demo/, ready for a static host.

.DESCRIPTION
    Publishes site/Novis.Docs and site/Novis.Docs.Demo, puts them together in one folder, and sets
    their base path. GitHub Pages serves a project site under /<repository>/, so the workflow passes
    -BasePath /Novis/. For a local look:

        pwsh site/build.ps1 -BasePath /Novis/ -Output site/_site/Novis
        python -m http.server 5300 --directory site/_site       (then open http://localhost:5300/Novis/)

.PARAMETER BasePath
    Where the site is served from, such as / or /Novis/.

.PARAMETER Output
    The folder to write the site to. It's emptied first.
#>
param(
    [string] $BasePath = "/",
    [string] $Output = (Join-Path $PSScriptRoot "_site"),
    [string] $Configuration = "Release"
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$BasePath = "/" + $BasePath.Trim("/") + "/"
if ($BasePath -eq "//") { $BasePath = "/" }

$publish = Join-Path $PSScriptRoot "obj/publish"
foreach ($project in "Novis.Docs", "Novis.Docs.Demo") {
    $target = Join-Path $publish $project
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    dotnet publish (Join-Path $PSScriptRoot $project) --configuration $Configuration --output $target
    if ($LASTEXITCODE -ne 0) { throw "Publishing $project failed." }
}

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Force $Output | Out-Null
Copy-Item (Join-Path $publish "Novis.Docs/wwwroot/*") $Output -Recurse
$demo = Join-Path $Output "demo"
New-Item -ItemType Directory -Force $demo | Out-Null
Copy-Item (Join-Path $publish "Novis.Docs.Demo/wwwroot/*") $demo -Recurse

# Static hosts such as GitHub Pages compress on their own and ignore precompressed copies, which
# would also go stale when the pages are rewritten below.
Get-ChildItem $Output -Recurse -File -Include *.br, *.gz | Remove-Item

function Set-Content-Utf8([string] $path, [string] $text) {
    [System.IO.File]::WriteAllText($path, $text, [System.Text.UTF8Encoding]::new($false))
}

function Set-BaseHref([string] $page, [string] $href) {
    $html = [System.IO.File]::ReadAllText($page)
    if (-not $html.Contains('<base href="/" />')) { throw "$page has no <base href=""/"" /> to set." }
    Set-Content-Utf8 $page $html.Replace('<base href="/" />', "<base href=""$href"" />")
}

Set-BaseHref (Join-Path $Output "index.html") $BasePath
Set-BaseHref (Join-Path $demo "index.html") "${BasePath}demo/"
$notFound = Join-Path $Output "404.html"
Set-Content-Utf8 $notFound ([System.IO.File]::ReadAllText($notFound).Replace("__BASE__", $BasePath))

# GitHub Pages runs Jekyll unless told not to, and Jekyll leaves out folders starting with an
# underscore, such as _framework.
Set-Content-Utf8 (Join-Path $Output ".nojekyll") ""

Write-Host "The site is in $Output, for $BasePath"
