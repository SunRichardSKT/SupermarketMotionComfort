param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$BepInExDir = (Join-Path $PSScriptRoot '..\..\tools\bepinex')
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'Supermarket Together_Data\Managed'
$loader = Join-Path $BepInExDir 'BepInEx\core'
$versionFile = Join-Path $PSScriptRoot 'VersionInfo.cs'
$version = [regex]::Match((Get-Content -LiteralPath $versionFile -Raw), 'Version = "([0-9.]+)"').Groups[1].Value
$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = (& $dotnet --list-sdks | Select-Object -Last 1) -replace ' .*', ''
$compiler = Join-Path (Split-Path $dotnet) "sdk\$sdk\Roslyn\bincore\csc.dll"
$references = @(
    'mscorlib', 'System', 'System.Core', 'netstandard', 'Assembly-CSharp', 'Assembly-CSharp-firstpass', 'Mirror', 'Newtonsoft.Json', 'Unity.TextMeshPro', 'PlayMaker',
    'Unity.StarterAssets', 'Cinemachine', 'UnityEngine', 'UnityEngine.CoreModule',
    'UnityEngine.IMGUIModule', 'UnityEngine.InputLegacyModule', 'UnityEngine.UIModule', 'UnityEngine.PhysicsModule',
    'UnityEngine.TextRenderingModule', 'UnityEngine.UI',
    'Unity.RenderPipelines.Core.Runtime', 'Unity.RenderPipelines.Universal.Runtime'
) | ForEach-Object { "/reference:$managed\$_.dll" }

$dist = Join-Path $PSScriptRoot 'dist'
$plugins = Join-Path $dist 'BepInEx\plugins'
New-Item -ItemType Directory -Path $plugins -Force | Out-Null
$dll = Join-Path $plugins 'SupermarketMotionComfort.dll'
$compilerArgs = @(
    '/nologo', '/target:library', '/nostdlib+', '/langversion:9', '/optimize+', "/out:$dll"
    "/reference:$loader\BepInEx.dll", "/reference:$loader\0Harmony.dll"
    "/resource:$PSScriptRoot\StoreMap.html,SupermarketMotionComfort.StoreMap.html"
    "/resource:$PSScriptRoot\ProductSections.tsv,SupermarketMotionComfort.ProductSections.tsv"
)
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
& $dotnet $compiler @compilerArgs @references @sources
if ($LASTEXITCODE -ne 0) { throw 'Mod compilation failed.' }

$zip = Join-Path $dist "SupermarketMotionComfort-$version.zip"
Compress-Archive -LiteralPath (Join-Path $dist 'BepInEx'), (Join-Path $PSScriptRoot 'README.md') -DestinationPath $zip -Force
Get-Item -LiteralPath $dll, $zip
