# Conteos sin conexión (Windows) — instalación y operación

Este modo afecta **únicamente** a los conteos de Toma Física. Crear, aprobar,
aplicar y administrar tomas físicas continúa requiriendo conexión a Oracle.

## Requisitos

- IIS/servidor publicado por **HTTPS** (o `localhost` para desarrollo).
- Microsoft Edge o Chrome en Windows, con IndexedDB y Service Worker habilitados.
- Ejecutar **una sola vez** `sql/01_INV_OFFLINE_SYNC.sql` en Oracle 11g con el
  propietario TOMAFIS antes de utilizar la sincronización. Dar SELECT e INSERT
  al usuario de conexión si no es TOMAFIS.
- No utilizar modo privado/incógnito. Mantener el mismo perfil Windows/navegador.
- No borrar datos del sitio ni la caché de la aplicación durante conteos pendientes.
- Asegurar espacio local disponible para catálogos y conteos.

## Preparación con internet

1. Iniciar sesión normalmente y entrar a **Conteo Toma Física**.
2. Seleccionar Conteo 1, Conteo 2 o Verificación, y la toma correspondiente.
3. Pulsar **Preparar esta toma para contar sin internet**. Esperar la confirmación
   de descarga: artículos, códigos de barras, localizaciones, orígenes, batches,
   y detalle de conteos existentes en Oracle.
4. Pulsar **Abrir conteo offline** y **guardar esa URL en Favoritos de Edge/Chrome**.
   Conviene abrirla una vez antes de desconectar el equipo.
5. Se puede preparar más de una combinación de toma y etapa mientras haya
   internet. Cada combinación se almacena separada por usuario/compañía/sucursal.

Sólo se preparan tomas con estado `L` y de tipo compatible con el modo seleccionado.

## Capturar sin conexión

1. Abrir la página de conteos offline desde Favoritos.
2. Seleccionar una preparación almacenada.
3. Indicar localización, artículo/código de barras, cantidad, origen y batch.
4. Pulsar **Guardar en este dispositivo**. La confirmación se muestra sólo
   cuando IndexedDB ha finalizado la transacción.
5. Los registros pendientes se mantienen aunque se cierre el navegador.
   Se puede actualizar una captura local *pendiente* de la misma fila, sin
   duplicarla. Un conteo confirmado o en conflicto no se sobrescribe localmente.

**Conteo 2**: sólo acepta el artículo/localización si su Conteo 1 estaba
registrado en Oracle al preparar la toma. **Verificación**: exige Conteo 2
registrado en Oracle al preparar. Conteos pendientes de otro PC, o conteos
agregados después de la preparación, **no** son elegibles para esas etapas
offline. Si se sincronizó el conteo previo, se debe preparar de nuevo el modo
siguiente estando conectado.

**Batch** obligatorio únicamente cuando `TIPOINVENTARIO = PRODUCTO TERMINADO`
y `REQUIEREBATCH = S`. Se comprueba contra el catálogo PNORDENES/PRDBATCH
descargado y vuelve a validarse en Oracle al sincronizar.

## Sincronización manual

1. Recuperar internet / red interna con acceso al servidor.
2. Mantener o renovar sesión **con el mismo usuario, compañía y sucursal**
   que preparó la toma. Las cookies del proyecto vencen tras 30 minutos
   de inactividad del servidor, aunque haya capturas offline.
3. Desde la pantalla offline pulsar **Sincronizar manualmente**.
4. Revisar estado por registro: `sincronizado`, `conflicto`, `error` o
   `incierto`. Los errores de red permanecen locales. Reintentar con el
   **mismo ID** es seguro: el servidor reconoce confirmaciones anteriores.

El servidor no modifica un campo CONTEO1/2/3 ya ocupado; responde conflicto.
El servidor revalida toma activa, sucursal, localización, artículo, origen,
batch y conteos previos, incluso si el catálogo del PC está desactualizado.

Para conflictos se conserva la captura local y se muestra el motivo. **No
se fuerza sobrescritura.** Un supervisor debe decidir qué dato mantener.
La operación `Descartar` elimina sólo la copia local; nunca modifica Oracle.
Los registros confirmados se mantienen visibles para consulta y no se vuelven
a enviar.

## Respaldo y restauración

- **Exportar respaldo** crea un JSON con la preparación y los registros de esa
  combinación de toma y etapa; guárdelo en carpeta segura.
- **Restaurar respaldo** importa la preparación y los registros que todavía no
  existan en este navegador; no sobrescribe versiones locales existentes.
- Este JSON contiene datos de inventario: no debe compartirse por canales
  públicos ni almacenarse sin protección en equipos compartidos.
- El almacenamiento del navegador puede perderse si se elimina el perfil o
  se limpian datos del sitio; exportar respaldos periódicamente.

## Pruebas mínimas antes de producción

1. Preparar Conteo 1 con internet, desconectar la red, **cerrar y volver a abrir**
   el navegador en la URL offline; guardar varios conteos y verificar persistencia.
2. Comprobar código de barras y código con cantidad embebida (delimitador del
   proyecto), localización válida/inválida, origen obligatorio y batch obligatorio.
3. Preparar Conteo 2 con un Conteo 1 ya sincronizado y con otro Conteo 1
   únicamente pendiente en otro PC: sólo el primero debe dejar continuar.
4. Sincronizar con conexión y corroborar CONTEO1/2/3 en TOMAFIS.INV_DETTOMAFIS.
5. Simular pérdida de respuesta tras guardar: reintentar el mismo UUID y
   verificar **un solo** registro en TOMAFIS.INV_OFFLINE_SYNC.
6. En otro equipo registrar primero el mismo artículo/localización/modo:
   la sincronización posterior debe marcar CONFLICTO, sin sobrescribir.
7. Probar sesión expirada, estado de toma cerrado, actualización de origen/batch,
   exportación e importación de respaldo.
8. Validar catálogos grandes, varios equipos y restricciones de almacenamiento
   del navegador antes del despliegue general.

## Archivos incluidos

- `Controllers/ConteoTomaFisicaOffline.cs`: preparar / identificar / sincronizar.
- `Controllers/ConteoTomaFisicaController.cs`: controlador parcial, reutiliza
  las validaciones del conteo en línea; batch respeta transacciones existentes.
- `Views/ConteoTomaFisica/Index.cshtml`: botón Preparar + acceso al modo offline.
- `wwwroot/offline/conteos.html` / `conteos.css`: pantalla offline independiente.
- `wwwroot/js/toma-offline-db.js`: IndexedDB persistente.
- `wwwroot/js/toma-offline-ui.js`: captura, validación local y sincronización manual.
- `wwwroot/sw-conteos.js`: precache **sólo** recursos estáticos de la pantalla
  offline; nunca guarda respuestas autenticadas de Oracle en Cache Storage.
- `sql/01_INV_OFFLINE_SYNC.sql`: bitácora de idempotencia.

**Importante:** el control de duplicados de operaciones requiere esta tabla
instalada. No se habilitan inserciones offline directas desde el cliente a Oracle.
