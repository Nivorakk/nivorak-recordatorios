[CmdletBinding()]
param(
    # Version del paquete. Debe ser mayor que la publicada (1.0.3.0).
    [string]$Version = '1.0.4.0',

    # Registra la carpeta del paquete en este PC para probarla (requiere el Modo de desarrollador de Windows).
    [switch]$InstalarEnEstePC
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$packageDir = Join-Path $root 'dist\paquete'
$msixPath = Join-Path $root ("dist\Nivorak.Store.$Version.msix")

# 1. Compilar el ejecutable con el nombre que espera el paquete.
& (Join-Path $root 'Construir.ps1') -OutputPath (Join-Path $packageDir 'Nivorak.Recordatorios.Outlook.exe') | Out-Null

# 2. Copiar el manifiesto y los logotipos, con la version indicada.
Copy-Item -LiteralPath (Join-Path $root 'paquete\Assets') -Destination $packageDir -Recurse -Force
$manifest = [IO.File]::ReadAllText((Join-Path $root 'paquete\AppxManifest.xml'))
$manifest = [regex]::Replace($manifest, '(<Identity\b[^>]*?\bVersion=")[^"]+(")', ('${1}' + $Version + '${2}'))
[IO.File]::WriteAllText((Join-Path $packageDir 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

if ($InstalarEnEstePC) {
    # Actualiza la app instalada a partir de la carpeta, sin crear el .msix. No desinstales la version
    # anterior antes: al desinstalar una app empaquetada Windows borra tambien sus datos.
    Add-AppxPackage -Register (Join-Path $packageDir 'AppxManifest.xml')
    Write-Output "nivorak $Version instalada desde $packageDir"
    return
}

# 3. Crear el .msix para subirlo a Microsoft Store (Partner Center lo firma al publicarlo).
$makeAppx = Get-ChildItem -Path (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\*\x64\makeappx.exe') -ErrorAction SilentlyContinue |
    Sort-Object FullName | Select-Object -Last 1
if (-not $makeAppx) {
    throw 'No se encontro makeappx.exe. Instala el SDK de Windows (por ejemplo: winget install Microsoft.WindowsSDK.10.0.26100) y vuelve a ejecutar el script.'
}
& $makeAppx.FullName pack /d $packageDir /p $msixPath /o | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "makeappx termino con codigo $LASTEXITCODE."
}
Write-Output $msixPath
