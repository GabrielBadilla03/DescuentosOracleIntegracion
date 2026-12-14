# Cámara en Toma Física web

La vista ConteoTomaFisica incorpora botones Escanear en localización, artículo, batch y filtros de consulta. ZXing Browser 0.1.5 se restaura con LibMan durante el build y se sirve desde wwwroot/lib/zxing/umd/zxing-browser.min.js. No hay envío de fotogramas al servidor ni dependencias CDN en tiempo de ejecución para el lector. No se modifica el APK ni Windows local.

## Publicación
Desde la carpeta TomaFisica ejecutar el dotnet publish habitual (con restauración de NuGet y acceso a jsDelivr en la máquina de compilación). Verificar en la salida publicada que exista wwwroot/lib/zxing/umd/zxing-browser.min.js. Si no se restauró, en Visual Studio hacer clic derecho sobre libman.json > Restore Client-Side Libraries y publicar de nuevo. En IIS configurar un binding HTTPS con certificado válido para el nombre de host utilizado; no se modifica automáticamente el binding ni la URL HTTP existente para evitar afectar a los clientes instalados. El navegador bloqueará la cámara en HTTP de red, pero la digitación y el lector físico seguirán disponibles. En producción usar HTTPS.

## Pruebas
Chrome Android y Safari iOS recientes: permiso concedido/denegado, cancelar antes de autorizar, cámara trasera, linterna si es compatible, lectura EAN/UPC/Code128/QR, ceros iniciales, código inválido, cambio de toma, validación de localización/artículo, batch confirma según Enter actual, filtros consultan. La cámara debe apagarse al leer, cancelar, cambiar de pestaña o salir. La web continúa siendo online para validar y guardar en Oracle.
