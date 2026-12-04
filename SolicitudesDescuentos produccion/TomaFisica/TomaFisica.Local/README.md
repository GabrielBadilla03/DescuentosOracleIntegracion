# TomaFisica.Local: conteos sin Oracle en el dispositivo

Este proyecto es **independiente** de `TomaFisica.csproj`. El ejecutable para Windows inicia exclusivamente un servicio en `http://localhost:5080` que presenta los formularios de conteo y actúa como cliente HTTP del sitio IIS. **No instala Oracle, no usa DbContext, no tiene credenciales Oracle y no se conecta a los puertos de la base de datos.** El sitio IIS conserva toda la aplicación de Toma Física (artículos, creación de tomas, conteos web, consulta y mantenimiento).

## Arquitectura

```text
Equipo Windows (TomaFisica.Local.exe + navegador localhost:5080)
     |   iniciar sesión, listar tomas, preparar y sincronizar (HTTP)
     v
http://190.61.84.124:84/TOMAFIS/
     |   Account/Login, ConteoTomaFisica/ListarTomas,
     |   OfflineIdentidad, OfflinePreparar, OfflineSincronizar
     v
Base Oracle (accesible SOLO al servidor IIS)
```

La URL del servidor se configura en `TomaFisica.Local/appsettings.json` mediante `TomaFisica:ServidorWeb`. La ruta **correcta** de Toma Física es `/TOMAFIS/`, NO `/SolicitudesDescuentos/` (es otra aplicación con distinta autenticación).

## Publicar y distribuir

Desde `TomaFisica.Local`:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publicado
```

Copie **toda** la carpeta `publicado` al dispositivo y ejecute `TomaFisica.Local.exe`. No use el ejecutable principal `TomaFisica.exe` del IIS para instalar localmente; ese sí necesita las conexiones Oracle.

También debe publicar los cambios del proyecto `TomaFisica` en IIS para que las rutas de preparación y sincronización estén disponibles. Los endpoints existentes mantienen la autenticación y las validaciones de Oracle.

## Pasos con internet y sin internet

1. Con acceso a la dirección HTTP de IIS, abra `http://localhost:5080/offline/conteos.html`. En **Conexión al servidor TOMAFIS** introduzca el usuario y contraseña habituales **de Toma Física**. El equipo no accede a Oracle: el ejecutable local envía el formulario al IIS y retiene la cookie de IIS únicamente en memoria.
2. Seleccione Conteo 1, Conteo 2 o Verificación. Pulse **Actualizar tomas** y **Descargar y preparar offline**. La API solicita a IIS un *snapshot* de los artículos, códigos, localizaciones, orígenes, batches y conteos previos indispensables para validar sin conexión; ese catálogo se almacena en IndexedDB **asociado a la toma**, no como tablas locales ni como módulo de administración de artículos.
3. Desconecte internet si hace falta: capture y consulte conteos. No se realizan peticiones a la red durante el conteo.
4. Con internet, inicie sesión otra vez si expiró la sesión. Pulse **Sincronizar con IIS**. La aplicación local envía cada registro a `OfflineSincronizar` mediante su proxy HTTP: Oracle se consulta solo desde IIS. Los registros previamente existentes dan conflicto y no se sobrescriben.
5. También permanecen disponibles las opciones de **exportar respaldo JSON**, **exportar para sincronizar en la web** y **aplicar resultado de sincronización** como mecanismo de respaldo/contingencia.
6. Para Conteo 2 o Verificación, primero debe sincronizar la etapa anterior, habilitar la siguiente etapa desde el servidor y descargar su preparación actualizada.

## Seguridad y despliegue

**ATENCIÓN: la URL proporcionada usa HTTP sin TLS. Usuario, contraseña, cookie y datos de inventario pueden interceptarse durante el tránsito por internet. Antes de utilizar este flujo con credenciales reales entre países, configure HTTPS con un certificado confiable y cambie `TomaFisica:ServidorWeb` a `https://...`.** No use la opción de ignorar certificados.

El servicio local escucha solo en localhost, exige un encabezado propio para las peticiones POST, no publica CORS y mantiene la sesión/cookies del IIS en memoria hasta cerrar el proceso. En despliegues con varios usuarios de Windows, ejecute una instancia por usuario, no como servicio compartido. Evite borrar IndexedDB del perfil del navegador, porque contiene los conteos pendientes; exporte respaldos antes de actualizar el equipo.

El servidor necesita la tabla `TOMAFIS.INV_OFFLINE_SYNC` de la integración offline previa. Este proyecto no ha podido compilarse ni probarse contra el IIS/Oracle real desde este entorno: ejecute pruebas de login, selección de tomas, Conteo 1/2/3, conflictos, sesión expirada y pérdida de internet antes de producción. `.NET 6` está fuera de soporte; planifique migración a una versión LTS soportada.
