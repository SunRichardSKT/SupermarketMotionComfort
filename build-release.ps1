param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$BepInExDir
)

$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot 'dist'
$versionFile = Join-Path $PSScriptRoot 'VersionInfo.cs'
$product = Get-Content -LiteralPath $versionFile -Raw
$version = [regex]::Match($product, 'Version = "([0-9]+\.[0-9]+\.[0-9]+)"').Groups[1].Value
$repo = [regex]::Match($product, 'Repository = "([A-Za-z0-9._/-]+)"').Groups[1].Value
if (!$version -or !$repo) { throw 'Version or repository missing from VersionInfo.cs.' }
& (Join-Path $PSScriptRoot 'build.ps1') -GameDir $GameDir -BepInExDir $BepInExDir
$packageName = "SupermarketMotionComfort-$version.zip"
$package = Join-Path $dist $packageName

Add-Type -AssemblyName System.IO.Compression.FileSystem
$loaderBundle = Join-Path $dist 'bepinex-bundle.zip'
if (Test-Path -LiteralPath $loaderBundle) { Remove-Item -LiteralPath $loaderBundle }
$archive = [IO.Compression.ZipFile]::Open($loaderBundle, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version')) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $BepInExDir $name), $name) | Out-Null
    }
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $BepInExDir 'BepInEx\core') -File -Filter '*.dll') {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "BepInEx/core/$($file.Name)") | Out-Null
    }
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'licenses') -File -Filter '*.txt') {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "BepInEx/licenses/SupermarketMotionComfort/$($file.Name)") | Out-Null
    }
}
finally { $archive.Dispose() }

$dotnet = (Get-Command dotnet -CommandType Application).Source
$sdk = (& $dotnet --list-sdks | Select-Object -Last 1) -replace ' .*', ''
$compiler = Join-Path (Split-Path $dotnet) "sdk\$sdk\Roslyn\bincore\csc.dll"
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$references = @('mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms',
    'System.Web.Extensions', 'System.IO.Compression', 'System.IO.Compression.FileSystem') |
    ForEach-Object { "/reference:$framework\$_.dll" }
$installer = Join-Path $dist "SupermarketMotionComfort-Setup-$version.exe"
$args = @('/nologo', '/target:winexe', '/platform:x64', '/nostdlib+', '/langversion:9', '/optimize+', "/out:$installer",
    "/resource:$package,comfort.zip", "/resource:$loaderBundle,bepinex.zip")
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'setup') -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
& $dotnet $compiler @args @references @sources $versionFile
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
try { Copy-Item -LiteralPath $installer -Destination (Join-Path $dist 'SupermarketMotionComfort-Setup.exe') -Force }
catch [System.IO.IOException] { Write-Host 'The generic installer is in use. The versioned EXE is ready.' }

$manifest = [ordered]@{
    version = $version
    url = "https://github.com/$repo/releases/download/v$version/$packageName"
    sha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
}
$update = Join-Path $dist 'update.json'
[IO.File]::WriteAllText($update, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
Remove-Item -LiteralPath $loaderBundle
Get-Item -LiteralPath $installer, $package, $update
