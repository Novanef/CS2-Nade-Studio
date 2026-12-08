<#
.SYNOPSIS
    Construit l'addon Workshop « nadestudio » (HUD + menus radio) depuis hud-addon\.

.DESCRIPTION
    1. Copie hud-addon\ dans <CS2>\content\csgo_addons\nadestudio\ (sources).
    2. Compile la mise en page Panorama (et sa feuille de style) avec le
       resourcecompiler.exe des Workshop Tools vers <CS2>\game\csgo_addons\nadestudio\.
    3. Copie tels quels les fichiers non compilés (resource\ui\radiopanel.txt) et
       crée addoninfo.txt dans le dossier game\.

    La publication se fait ensuite avec le CS2 Workshop Manager d'Angel, qui lit
    publish_rules.txt (sans lui, resource\ui serait exclu du paquet).

.PARAMETER Cs2Dir
    Dossier d'installation du client CS2 (avec les Workshop Tools).
#>

[CmdletBinding()]
param(
    [string]$Cs2Dir = "C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive"
)

$ErrorActionPreference = "Stop"

$source = Join-Path $PSScriptRoot "..\hud-addon"
$source = [System.IO.Path]::GetFullPath($source)
$contentDir = Join-Path $Cs2Dir "content\csgo_addons\nadestudio"
$gameDir = Join-Path $Cs2Dir "game\csgo_addons\nadestudio"
$compiler = Join-Path $Cs2Dir "game\bin\win64\resourcecompiler.exe"

if (-not (Test-Path $compiler)) {
    throw "resourcecompiler.exe introuvable ($compiler) — installer les CS2 Workshop Tools."
}

Write-Host "==> Sources : $source -> $contentDir"
New-Item -ItemType Directory -Force -Path $contentDir | Out-Null
Copy-Item -Path (Join-Path $source "*") -Destination $contentDir -Recurse -Force

Write-Host "==> Compilation Panorama"
New-Item -ItemType Directory -Force -Path $gameDir | Out-Null
Get-ChildItem -Path (Join-Path $contentDir "panorama\layout") -Filter "*.xml" -Recurse | ForEach-Object {
    # La feuille de style incluse est compilée avec la mise en page. -f force la
    # recompilation : sans lui, une mise en page inchangée est sautée ("1 skipped")
    # et une feuille de style modifiée n'est pas recompilée.
    & $compiler -nop4 -f -i $_.FullName | Select-String -Pattern "OK:|ERROR|failed" | ForEach-Object { Write-Host "   $_" }
    if ($LASTEXITCODE -ne 0) { throw "Échec de compilation : $($_.FullName)" }
}

Write-Host "==> Compilation des images Panorama (SVG -> .vsvg_c)"
$imagesDir = Join-Path $contentDir "panorama\images"
if (Test-Path $imagesDir) {
    Get-ChildItem -Path $imagesDir -Filter "*.svg" -Recurse | ForEach-Object {
        & $compiler -nop4 -f -i $_.FullName | Select-String -Pattern "OK:|ERROR|failed" | ForEach-Object { Write-Host "   $_" }
        if ($LASTEXITCODE -ne 0) { throw "Échec de compilation : $($_.FullName)" }
    }
}

Write-Host "==> Fichiers non compilés"
$radioSource = Join-Path $contentDir "resource\ui\radiopanel.txt"
$radioDest = Join-Path $gameDir "resource\ui"
New-Item -ItemType Directory -Force -Path $radioDest | Out-Null
Copy-Item -Path $radioSource -Destination $radioDest -Force
Set-Content -Path (Join-Path $gameDir "addoninfo.txt") -Encoding ascii -Value "`"AddonInfo`"`r`n{`r`n`t`"IsPlayable`"`t`"0`"`r`n}"

Write-Host "==> Contenu de $gameDir"
Get-ChildItem -Path $gameDir -Recurse -File | ForEach-Object { "   " + $_.FullName.Substring($gameDir.Length + 1) }
