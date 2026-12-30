param(
  [string]$GameDir = "C:\SteamGames\Steam\steamapps\common\SimplePlanes 2",
  [string]$PluginName = "SP2AC5Tunnel",
  [switch]$NoDeploy
)

$ErrorActionPreference = "Stop"
$Managed = Join-Path $GameDir "SimplePlanes 2_Data\Managed"
$Bep     = Join-Path $GameDir "BepInEx\core"
$OutDir  = Join-Path $PSScriptRoot "dist"
$OutDll  = Join-Path $OutDir ($PluginName + ".dll")
$Csc     = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$Pack    = Join-Path $PSScriptRoot "assets\assets.pack"
$GroundAlbedo = Join-Path $PSScriptRoot "assets\ground_albedo.png"
$GroundNormal = Join-Path $PSScriptRoot "assets\ground_normal.png"
$TunnelMapPng = Join-Path $PSScriptRoot "assets\tunnel_minimap.png"

if (-not (Test-Path $Csc))     { throw "csc.exe not found: $Csc" }
if (-not (Test-Path $Managed)) { throw "game Managed folder not found: $Managed" }
if (-not (Test-Path $Pack))    { throw "assets pack not found (run tools\build_assets.py first): $Pack" }
if (-not (Test-Path $GroundAlbedo)) { throw "ground albedo texture not found: $GroundAlbedo" }
if (-not (Test-Path $GroundNormal)) { throw "ground normal texture not found: $GroundNormal" }
if (-not (Test-Path $TunnelMapPng)) { throw "tunnel minimap texture not found (run tools\build_arena_assets.py first): $TunnelMapPng" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$modules = @(
  "mscorlib.dll","System.dll","System.Core.dll","System.Xml.dll","System.Xml.Linq.dll","netstandard.dll",
  "UnityEngine.CoreModule.dll","UnityEngine.dll",
  "UnityEngine.InputLegacyModule.dll","UnityEngine.TextRenderingModule.dll",
  "UnityEngine.IMGUIModule.dll","UnityEngine.UIModule.dll",
  "UnityEngine.PhysicsModule.dll","UnityEngine.ImageConversionModule.dll","UnityEngine.UI.dll","UnityEngine.ParticleSystemModule.dll",
  "UnityEngine.AudioModule.dll","UnityEngine.UnityWebRequestModule.dll","UnityEngine.UnityWebRequestAudioModule.dll",
  "FishNet.Runtime.dll","Game.dll","Jundroo.Packages.dll","Jundroo.Common.dll","Unity.Mathematics.dll","Newtonsoft.Json.dll","UniTask.dll","GameKit.Dependencies.dll",
  "UnityEngine.TerrainModule.dll","UnityEngine.TerrainPhysicsModule.dll"
)
$refs = $modules | ForEach-Object { "-r:""$Managed\$_""" }
$refs += "-r:""$Bep\BepInEx.dll"""
$refs += "-r:""$Bep\0Harmony.dll"""

$srcFiles = Get-ChildItem (Join-Path $PSScriptRoot "src") -Filter *.cs -Recurse |
  ForEach-Object { $_.FullName }
Write-Host "building..."
# 2026-12-30 (0.13.26): resources are no longer embedded in the DLL.
# assets.pack, ground_albedo.png, ground_normal.png and tunnel_minimap.png
# are shipped in the separate resource package and loaded from
# <plugin dir>\resources\ at runtime. The DLL is now the small code/params part.
& $Csc /noconfig /nostdlib+ /target:library /langversion:5 /codepage:65001 /optimize+ "/out:$OutDll" @refs $srcFiles
if ($LASTEXITCODE -ne 0) { throw "build failed (csc exit $LASTEXITCODE)" }
if (-not (Test-Path $OutDll)) { throw "build failed" }
Write-Host ("ok  {0} bytes  ->  {1}" -f (Get-Item $OutDll).Length, $OutDll)

if ($NoDeploy) {
  Write-Host "NoDeploy: skipped copy."
  exit 0
}

$PluginDir = Join-Path $GameDir ("BepInEx\plugins\" + $PluginName)
if (Get-Process -Name "SimplePlanes 2","SimplePlanes2" -ErrorAction SilentlyContinue) {
  Write-Host "game is running - close it and run again to deploy." -ForegroundColor Yellow
  exit 0
}
New-Item -ItemType Directory -Force -Path $PluginDir | Out-Null
Copy-Item $OutDll $PluginDir -Force
Write-Host "deployed to $PluginDir"
