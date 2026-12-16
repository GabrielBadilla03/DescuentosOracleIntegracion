# Ejecutar desde PowerShell. Requiere JDK 17, Gradle 8.9, SDK Android 35 y ADB.
[CmdletBinding()]
param(
    [string]$ServidorWeb = 'http://190.61.84.124:84/TOMAFIS/',
    [string]$VersionApp = '1.4.2',
    [ValidateRange(1,2100000000)][int]$CodigoVersion = 14,
    [switch]$Release,
    [switch]$Instalar,
    [switch]$Abrir,
    [string]$Dispositivo,
    [string]$Destino
)
$ErrorActionPreference = 'Stop'
$gradle = Get-Command gradle -ErrorAction Stop
if ($Release) {
    foreach ($variable in 'TOMA_KEYSTORE','TOMA_STORE_PASSWORD','TOMA_KEY_ALIAS','TOMA_KEY_PASSWORD') {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($variable))) {
            throw "Falta configurar $variable para firmar el APK de producción."
        }
    }
}
if ($ServidorWeb.StartsWith('http://', [StringComparison]::OrdinalIgnoreCase)) {
    Write-Warning 'IIS usa HTTP: las credenciales y los datos no viajan cifrados. Use HTTPS para producción.'
}
$tarea = if ($Release) { ':app:assembleRelease' } else { ':app:assembleDebug' }
$tipo = if ($Release) { 'release' } else { 'debug' }
& $gradle.Source '-p' $PSScriptRoot $tarea "-PservidorWeb=$ServidorWeb" "-PversionApp=$VersionApp" "-PcodigoVersion=$CodigoVersion"
if ($LASTEXITCODE -ne 0) { throw "Gradle terminó con código $LASTEXITCODE." }
$apk = Join-Path $PSScriptRoot "app\build\outputs\apk\$tipo\app-$tipo.apk"
if (!(Test-Path -LiteralPath $apk -PathType Leaf)) { throw "No se encontró el APK esperado: $apk" }
Write-Host "APK: $apk"
if ($Destino) {
    if (!$Release) { throw 'Use -Release para copiar un APK de distribución. El APK debug es solo para pruebas.' }
    $directorio = Split-Path -Parent $Destino
    if ($directorio) { New-Item -ItemType Directory -Force -Path $directorio | Out-Null }
    Copy-Item -LiteralPath $apk -Destination $Destino -Force
    Write-Host "Distribución: $Destino"
}
if ($Instalar -or $Abrir) {
    $adb = Get-Command adb -ErrorAction Stop
    $adbArgs = @()
    if ($Dispositivo) { $adbArgs += @('-s',$Dispositivo) }
    if ($Instalar) {
        & $adb.Source @adbArgs install -r $apk
        if ($LASTEXITCODE -ne 0) { throw 'ADB no pudo instalar el APK. Revise la conexión, firma y versionCode.' }
    }
    if ($Abrir) {
        & $adb.Source @adbArgs shell am start -n 'cr.lanco.tomafisica/.MainActivity'
        if ($LASTEXITCODE -ne 0) { throw 'ADB no pudo iniciar Toma Física.' }
    }
}

