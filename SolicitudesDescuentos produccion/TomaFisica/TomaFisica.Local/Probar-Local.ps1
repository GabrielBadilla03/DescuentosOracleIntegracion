param([string]$Url = "http://localhost:5080")
$ErrorActionPreference = "Stop"
$paths = @("/", "/health", "/offline/conteos.html", "/offline/conteos.css",
    "/js/toma-offline-db.js", "/js/toma-offline-ui.js", "/imagenes/lanco.png")
foreach ($path in $paths) {
    try {
        $r = Invoke-WebRequest -Uri ($Url + $path) -UseBasicParsing -MaximumRedirection 5
        if ($r.StatusCode -ne 200) { throw "HTTP $($r.StatusCode)" }
        Write-Host "[OK] $path ($($r.StatusCode))" -ForegroundColor Green
    } catch {
        Write-Host "[ERROR] $path : $_" -ForegroundColor Red
        exit 1
    }
}
Write-Host "Servidor local listo. Pruebe importar una preparación, capturar un conteo, exportar y aplicar un resultado." -ForegroundColor Green
