# TomaFisica.Local (sólo conteos)

Ejecutable local para computadoras Windows. Reutiliza la vista offline del proyecto TomaFisica y guarda los conteos en IndexedDB de Edge/Chrome, bajo el origen **http://localhost:5080**. No instala Oracle, no usa HTTPS y no necesita conexión para realizar conteos.

## Compilar y probar en Windows

Con el SDK .NET 6 instalado, desde esta carpeta:

```powershell
dotnet run
```

Se abre http://localhost:5080/offline/conteos.html. Para distribuir en equipos sin .NET:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publicado
```

Copie **toda** la carpeta `publicado` al equipo, no solamente el EXE (se necesitan los archivos estáticos en `wwwroot`). Ejecute `TomaFisica.Local.exe`. No ejecute simultáneamente dos copias porque usan el puerto 5080.

## Flujo completo

1. En el sistema principal conectado a Oracle, inicie sesión, abra Conteo Toma Física, elija la toma/etapa y pulse **Descargar para app local**.
2. En localhost pulse **Importar toma / respaldo** y seleccione el JSON descargado. No se requiere conexión para contar.
3. Capture y compruebe los conteos; quedan persistidos en el navegador de esta computadora.
4. Pulse **Exportar para sincronizar en la web** en localhost y conserve ese JSON. Los registros exportados quedan bloqueados para evitar cambios mientras se envían. **Exportar respaldo de seguridad** genera una copia separada que no bloquea los conteos.
5. Con conexión, en el sistema principal inicie sesión con el mismo usuario/compañía/sucursal y pulse **Sincronizar archivo local**; seleccione el respaldo. No cierre la ventana mientras se procesan las operaciones.
6. La página principal descargará un **resultado de sincronización**. Importe ese archivo en localhost mediante **Aplicar resultado de sincronización**. Sólo los conteos confirmados pasan a sincronizado; conflictos quedan guardados para revisión. Se puede repetir el envío del mismo respaldo para recuperar respuestas perdidas: el servidor reconoce IDs de operación.

## Flujo obligatorio solo en la aplicación local

La web de Conteo Toma Física ahora únicamente permite preparar archivos y sincronizar resultados. Las acciones web antiguas de consultar, guardar, editar y eliminar conteos responden HTTP 403. Se debe importar un JSON por toma y etapa. La app local dispone de pestañas para Conteo 1, Conteo 2 y Verificación; la etapa se habilita sólo si existe una preparación descargada. La pantalla local permite Capturar, Consultar los conteos del snapshot Oracle y los del dispositivo, y editar pendientes no exportados.

Para iniciar Conteo 2, sincronice Conteo 1 con Oracle, habilite la segunda etapa en la administración del servidor y descargue una preparación de Conteo 2. Para Verificación se aplica lo mismo respecto del Conteo 2. Un conteo pendiente de otra PC no se valida como conteo previo.

## Advertencias

- Nunca abra `conteos.html` mediante `file://`: debe servirse desde localhost.
- No borre los datos del navegador, use perfiles efímeros ni cambie de navegador; los conteos se guardan por perfil y origen. Exporte respaldos frecuentemente y almacénelos en un lugar protegido.
- No utilice el mismo `idOperacion` para otro conteo. Cada computadora conserva su propia base local.
- El Conteo 2 sólo usa Conteo 1 ya confirmado en Oracle al preparar la toma; lo mismo aplica al Conteo 3 respecto al 2.
- El servidor necesita la tabla `TOMAFIS.INV_OFFLINE_SYNC` configurada por la implementación offline previa.
- Antes de usar en producción, haga pruebas integrales con Oracle y backups; el proyecto no ha sido compilado aquí.
- .NET 6 ya no tiene soporte de seguridad; migrar este ejecutable a una versión LTS vigente al programar el despliegue. El proyecto se mantiene en net6.0 para compatibilidad con TomaFisica.
