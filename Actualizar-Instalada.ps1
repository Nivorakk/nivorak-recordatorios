[CmdletBinding()]
param()

# Sustituye la app nivorak instalada por la version de dist\paquete conservando los datos:
# 1. copia los datos, 2. comprueba la copia, 3. desinstala, 4. instala la nueva, 5. restaura los datos.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$manifestPath = Join-Path $root 'dist\paquete\AppxManifest.xml'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw 'Falta dist\paquete. Ejecuta primero .\Empaquetar.ps1 -InstalarEnEstePC'
}

$installed = Get-AppxPackage -Name 'Nivorak.ai.nivorak'
if (-not $installed) {
    throw 'No se encontro la app nivorak instalada.'
}
if (Get-Process -Name 'Nivorak.Recordatorios.Outlook' -ErrorAction SilentlyContinue) {
    throw 'La app nivorak esta abierta. Cierrala y vuelve a ejecutar el script.'
}

# 1. Copia de seguridad de todos los sitios donde la app puede guardar datos.
$packageData = Join-Path $env:LOCALAPPDATA ('Packages\' + $installed.PackageFamilyName)
$realData = Join-Path $env:LOCALAPPDATA 'NivorakRecordatorios'
$backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ('Copia nivorak ' + (Get-Date -Format 'yyyy-MM-dd HH-mm-ss'))
New-Item -ItemType Directory -Path $backup | Out-Null
if (Test-Path -LiteralPath $packageData) {
    Copy-Item -LiteralPath $packageData -Destination (Join-Path $backup 'Paquete') -Recurse
}
if (Test-Path -LiteralPath $realData) {
    Copy-Item -LiteralPath $realData -Destination (Join-Path $backup 'NivorakRecordatorios') -Recurse
}
Write-Output "1/5 Copia de seguridad hecha en: $backup"

# 2. Sin recordatorios en la copia no se desinstala nada.
$stores = @(Get-ChildItem -LiteralPath $backup -Recurse -Filter 'recordatorios.json' -File -ErrorAction SilentlyContinue)
if ($stores.Count -eq 0) {
    throw "No se encontro recordatorios.json en la copia. No se ha desinstalado nada. Copia en: $backup"
}
Write-Output ('2/5 Recordatorios encontrados en la copia: ' + (($stores | ForEach-Object { $_.FullName }) -join ', '))

# 3. Desinstalar la version anterior (Windows borra aqui los datos del paquete; ya estan copiados).
Remove-AppxPackage -Package $installed.PackageFullName
Write-Output ('3/5 Desinstalada la version ' + $installed.Version)

# 4. Instalar la version nueva.
Add-AppxPackage -Register $manifestPath
$updated = Get-AppxPackage -Name 'Nivorak.ai.nivorak'
Write-Output ('4/5 Instalada la version ' + $updated.Version)

# 5. Restaurar los datos del paquete.
$savedCache = Join-Path $backup 'Paquete\LocalCache'
if (Test-Path -LiteralPath $savedCache) {
    $newCache = Join-Path $env:LOCALAPPDATA ('Packages\' + $updated.PackageFamilyName + '\LocalCache')
    New-Item -ItemType Directory -Path $newCache -Force | Out-Null
    Copy-Item -Path (Join-Path $savedCache '*') -Destination $newCache -Recurse -Force
}
Write-Output '5/5 Datos restaurados. Abriendo nivorak...'
Start-Process ('shell:AppsFolder\' + $updated.PackageFamilyName + '!App')
Write-Output "Listo. Conserva la copia de $backup hasta comprobar que todo esta bien."
