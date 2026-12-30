# TomaFisica.Android

Aplicación Android independiente (Honeywell y otros dispositivos Android 8.0/API 26 o superiores). No contiene Oracle, Kestrel ni credenciales de base de datos. El APK incluye los mismos HTML/CSS/JS de TomaFisica.Local y un transporte nativo que utiliza las APIs de IIS ya existentes.

## Requisitos
- JDK 17 y Gradle 8.9 en PATH (Android Gradle Plugin 8.7.3).
- Android SDK Platform 35, Build Tools 35.0.0, Platform Tools (ADB), licencias aceptadas.
- ANDROID_HOME apuntando al SDK, o local.properties con sdk.dir.
- WebView de Android actualizado (recomendado Chromium 92 o posterior; opcional chaining, IndexedDB y demás APIs modernas).
- Honeywell Scan Wedge habilitado, datos como teclado y sufijo Enter. No necesita permisos de cámara ni un SDK propietario para este modo.
- Conexión de red al IIS únicamente al iniciar sesión, descargar y sincronizar.

## Compilar e instalar para pruebas
Ejecutar desde la carpeta TomaFisica que contiene el .csproj web y las dos carpetas Local/Android:

```powershell
gradle -p .\TomaFisica.Android :app:assembleDebug
adb devices
adb install -r ".\TomaFisica.Android\app\build\outputs\apk\debug\app-debug.apk"
adb shell am start -n cr.lanco.tomafisica/.MainActivity
```

O en un solo comando:

```powershell
& .\TomaFisica.Android\Publicar-Android.ps1 -Instalar -Abrir
```

Si hay varios dispositivos, añadir -Dispositivo SERIAL al script. Depuración USB debe estar habilitada y autorizada en la handheld.

## Servidor IIS
El servidor se configura al compilar con -PservidorWeb=URL. El valor por defecto coincide con TomaFisica.Local. El script recibe -ServidorWeb URL. Debe incluir el directorio virtual (por ejemplo /TOMAFIS/).

HTTP está habilitado solo en compilaciones configuradas con HTTP para compatibilidad con IIS actual. Para producción configure HTTPS con certificado de confianza; HTTP no cifra contraseñas ni datos. No se deshabilita la validación de certificados.

## APK firmado para distribuir
Genere una clave propia una sola vez y consérvela fuera del repositorio:
```powershell
keytool -genkeypair -v -keystore "C:\Servicios\TomaFisica-release.jks" -alias tomafisica -keyalg RSA -keysize 2048 -validity 10000
```

Configure en el entorno del proceso TOMA_KEYSTORE (ruta absoluta), TOMA_STORE_PASSWORD, TOMA_KEY_ALIAS y TOMA_KEY_PASSWORD. No guardar contraseñas ni claves en Git. Ejecute:
```powershell
& .\TomaFisica.Android\Publicar-Android.ps1 -Release -Destino "C:\Servicios\TomaFis_Descargas\tomafisica.apk"
```

Suba ese APK al directorio configurado en TomaFisica:DescargaAndroid del appsettings web. La descarga requiere sesión IIS, igual que el ZIP Windows. No distribuya el APK debug como versión de producción. Para cada actualización, aumente CodigoVersion y firme con la MISMA clave; no desinstale la aplicación si hay conteos pendientes. Si una prueba debug usa una firma diferente a release, respalde los datos antes de migrar.

## Pruebas de aceptación antes de despliegue
1. Instalar en Honeywell, abrir, iniciar sesión; verificar compañía/sucursal/usuario y lista de etapas.
2. Descargar toma por consecutivo. Desactivar Wi-Fi; cerrar y volver a abrir, continuar con toma descargada.
3. Contar con lector físico, Enter/Tab y teclado táctil; probar código de barras con cantidad, localización nueva, batch vacío, nuevo y existente. Consultar y editar pendientes.
4. Exportar respaldo JSON a un documento local y restaurarlo. No borrar datos ni reinstalar sin respaldar.
5. Recuperar red, iniciar sesión con el mismo usuario y sincronizar. Confirmar que Oracle crea localizaciones/batches nuevos solo si corresponde.
6. Dos dispositivos sincronizando el mismo artículo/localización/etapa: solo se confirma el primero; el segundo muestra conflicto. Reintentar tras cortar red sin duplicar IDs.
7. Instalar actualización firmada con adb install -r y verificar que conserva IndexedDB.
8. Probar descarga de ZIP y APK en IIS, y las publicaciones Windows/web por separado.

No hay conexión a Oracle desde Android. La base IndexedDB reside en el perfil privado WebView; desinstalar o borrar datos elimina los pendientes. Los respaldos exportados contienen datos de inventario: mantenerlos en almacenamiento seguro.

## Escaneo por cámara (1.1.0)
Los botones Escanear aparecen únicamente en Android (captura de localización, artículo y batch, y filtros de consulta). CameraX y ML Kit con modelo incluido funcionan sin red. Conceda el permiso de cámara al primer uso; denegarlo no impide digitar o usar Scan Wedge. Encuadre un solo código, active la linterna si hace falta o cancele sin cambiar el campo. Al leer, se reutiliza Enter: localización/artículo avanzan tras validar, batch confirma el conteo si los datos anteriores son válidos y los filtros consultan. Pruebe en modo avión, permiso denegado, códigos con ceros iniciales, varios códigos en vista, cancelación y actualización sin borrar datos. Para distribución aumente versionCode si la versión instalada ya tiene un código igual o superior y use la misma firma.

## Reconteos en Android 1.4.3 (código 15)

Al descargar una toma con reparto se abre **Sin cantidad**. Enter en cajas pasa a unidades sueltas. Enter en unidades sueltas o el botón **Guardar reconteo** pasa la línea a **Con cantidad** al terminar de guardarla en el dispositivo, incluso si el total es cero. Si falla el guardado, la línea sigue visible. Los dos contadores respetan la búsqueda de artículo, código de barras y localización. **Limpiar** restablece la búsqueda y vuelve a **Sin cantidad**.

**Con cantidad** incluye los registros locales pendientes de enviar y los confirmados. Las incidencias de envío se revisan en **Enviar**. Al volver a descargar, las líneas confirmadas muestran su estado y quedan bloqueadas. La descarga no incluye el valor del reconteo confirmado.

La actualización solo requiere instalar la APK firmada con la clave habitual. Las pruebas de clasificación y cantidades se ejecutan desde TomaFisica con `node --test tests/reconteos-android.test.cjs tests/cantidades.test.cjs`.

## Reenvío manual en Android 1.4.4 (código 16)

Actualice la instalación existente con la misma firma y el mismo servidor. Conserve los datos de la app y no desinstale. Se mantienen el paquete, el origen del WebView y la base local en versión 2. Antes de distribuir, pruebe la actualización en un equipo con registros de prueba en conflicto.

Entre con el mismo usuario. Abra **Enviar** y pulse **Sincronizar con IIS**. La confirmación incluye los conflictos en el total. Se reenvían las capturas, correcciones y reconteos con su cantidad e identificadores guardados. Los confirmados se omiten. Si se repite el conflicto, puede volver a intentar en el siguiente envío manual. Sin confirmación del servidor, el registro queda incierto y se puede reenviar con el mismo identificador.

Revise **Ver registros locales**. Evite descartar los datos o regenerar el reparto durante la recuperación. Un reintento no recupera una asignación cancelada ni cambia las reglas del servidor. La cola de Windows conserva su comportamiento anterior.
