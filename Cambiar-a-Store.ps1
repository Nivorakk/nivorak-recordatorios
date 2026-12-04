[CmdletBinding()]
param(
    # Solo restaura los datos de una copia ya hecha (por si la instalacion desde la Store se hizo aparte).
    [switch]$SoloRestaurar,
    [string]$Copia
)

# Cambia la version de pruebas de nivorak por la version oficial de Microsoft Store conservando los datos:
# 1. copia los datos, 2. comprueba la copia, 3. quita la version de pruebas, 4. abre la Store para instalar,
# 5. espera a que termine la instalacion, 6. restaura los datos y abre la app.

$ErrorActionPreference = 'Stop'
$name = 'Nivorak.ai.nivorak'
$storeId = '9NFSK0N2N1J0'
$exeName = 'Nivorak.Recordatorios.Outlook'

function Restore-Data([string]$backupDir) {
    $package = Get-AppxPackage -Name $name | Where-Object { $_.SignatureKind -eq 'Store' }
    if (-not $package) { throw 'No esta instalada la version de la Store de nivorak.' }
    $savedCache = Join-Path $backupDir 'Paquete\LocalCache'
    if (-not (Test-Path -LiteralPath $savedCache)) { throw "La copia no contiene datos del paquete: $backupDir" }
    Get-Process -Name $exeName -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    $newCache = Join-Path $env:LOCALAPPDATA ('Packages\' + $package.PackageFamilyName + '\LocalCache')
    New-Item -ItemType Directory -Path $newCache -Force | Out-Null
    Copy-Item -Path (Join-Path $savedCache '*') -Destination $newCache -Recurse -Force
    Write-Output ('6/6 Datos restaurados en la version ' + $package.Version + ' de la Store. Abriendo nivorak...')
    Start-Process ('shell:AppsFolder\' + $package.PackageFamilyName + '!App')
    Write-Output "Listo. Conserva la copia de $backupDir hasta comprobar que todo esta bien."
}

if ($SoloRestaurar) {
    if ([string]::IsNullOrWhiteSpace($Copia)) { throw 'Indica la carpeta de la copia con -Copia "ruta".' }
    Restore-Data $Copia
    return
}

$installed = Get-AppxPackage -Name $name
if (-not $installed) { throw 'No se encontro nivorak instalada.' }
if ($installed.SignatureKind -eq 'Store') {
    Write-Output ('Ya tienes la version de la Store (' + $installed.Version + '). No hay que hacer nada.')
    return
}
if (Get-Process -Name $exeName -ErrorAction SilentlyContinue) {
    throw 'La app nivorak esta abierta. Cierrala y vuelve a ejecutar el script.'
}

# 1. Copia de seguridad.
$packageData = Join-Path $env:LOCALAPPDATA ('Packages\' + $installed.PackageFamilyName)
$backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ('Copia nivorak ' + (Get-Date -Format 'yyyy-MM-dd HH-mm-ss'))
New-Item -ItemType Directory -Path $backup | Out-Null
if (Test-Path -LiteralPath $packageData) {
    Copy-Item -LiteralPath $packageData -Destination (Join-Path $backup 'Paquete') -Recurse
}
Write-Output "1/6 Copia de seguridad hecha en: $backup"

# 2. Sin recordatorios en la copia no se quita nada.
$stores = @(Get-ChildItem -LiteralPath $backup -Recurse -Filter 'recordatorios.json' -File -ErrorAction SilentlyContinue)
if ($stores.Count -eq 0) {
    throw "No se encontro recordatorios.json en la copia. No se ha quitado nada. Copia en: $backup"
}
Write-Output '2/6 Recordatorios encontrados en la copia.'

# 3. Quitar la version de pruebas.
Remove-AppxPackage -Package $installed.PackageFullName
Write-Output ('3/6 Quitada la version de pruebas ' + $installed.Version)

# 4. Abrir la ficha de nivorak en la Store.
Start-Process ('ms-windows-store://pdp/?ProductId=' + $storeId)
Write-Output '4/6 Se ha abierto la Store: pulsa "Obtener" o "Instalar" en la pagina de nivorak.'

# 5. Esperar a que la Store termine de instalarla.
Write-Output '5/6 Esperando a que termine la instalacion (hasta 30 minutos)...'
$deadline = (Get-Date).AddMinutes(30)
do {
    Start-Sleep -Seconds 5
    $fromStore = Get-AppxPackage -Name $name | Where-Object { $_.SignatureKind -eq 'Store' }
} until ($fromStore -or (Get-Date) -gt $deadline)
if (-not $fromStore) {
    throw ("No se detecto la instalacion desde la Store. Tus datos estan a salvo en: $backup`n" +
        "Cuando la instales, ejecuta: .\Cambiar-a-Store.ps1 -SoloRestaurar -Copia `"$backup`"")
}
Start-Sleep -Seconds 5

# 6. Restaurar los datos y abrir la app.
Restore-Data $backup
