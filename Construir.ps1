[CmdletBinding()]
param(
    [Alias('Output')]
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $PSScriptRoot 'dist\Nivorak.Recordatorios.exe'
}

$frameworks = @('Framework64', 'Framework') | ForEach-Object {
    Join-Path $env:WINDIR "Microsoft.NET\$_\v4.0.30319"
}
$framework = $frameworks | Where-Object {
    (Test-Path -LiteralPath (Join-Path $_ 'csc.exe')) -and
    (Test-Path -LiteralPath (Join-Path $_ 'WPF\PresentationFramework.dll'))
} | Select-Object -First 1

if (-not $framework) {
    throw 'No se encontro el compilador de .NET Framework y las bibliotecas WPF de Windows.'
}

$outputFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($outputFile) -ine '.exe') {
    throw 'La ruta de salida debe terminar en .exe.'
}

$source = Join-Path $PSScriptRoot 'src'
$assets = Join-Path $PSScriptRoot 'assets'
$sources = @(Get-ChildItem -LiteralPath $source -Filter '*.cs' -File | Sort-Object Name)
if ($sources.Count -eq 0) {
    throw 'No se encontraron archivos C# en src.'
}

$references = @(
    'WPF\PresentationFramework.dll'
    'WPF\PresentationCore.dll'
    'WPF\WindowsBase.dll'
    'System.Xaml.dll'
    'System.Web.dll'
    'System.Web.Extensions.dll'
    'System.Net.Http.dll'
    'System.Security.dll'
    'System.Runtime.Serialization.dll'
    'System.Xml.dll'
    'System.Drawing.dll'
    'System.Windows.Forms.dll'
)

$compilerArguments = @(
    '/nologo'
    '/utf8output'
    '/codepage:65001'
    '/langversion:5'
    '/target:winexe'
    '/platform:anycpu'
    '/optimize+'
    '/warn:4'
    "/out:$outputFile"
    "/resource:$(Join-Path $assets 'nivorak.jpg'),Nivorak.Brand.jpg"
    "/win32icon:$(Join-Path $assets 'nivorak.ico')"
    "/win32manifest:$(Join-Path $source 'app.manifest')"
)
$compilerArguments += $references | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
$compilerArguments += $sources.FullName

[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputFile))
& (Join-Path $framework 'csc.exe') @compilerArguments
if ($LASTEXITCODE -ne 0) {
    throw "La compilacion de Nivorak Recordatorios termino con codigo $LASTEXITCODE."
}

Write-Output $outputFile
