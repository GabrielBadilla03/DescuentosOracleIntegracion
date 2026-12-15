# Autor del primer conteo físico

Antes de publicar, ejecutar SQL/INV_DETTOMAFIS_COD_USUARIO.sql. COD_USUARIO es VARCHAR2(30 BYTE) nullable. No se modifica USUARIO del encabezado ni la clave del detalle.

El primer conteo físico confirmado de un detalle (secuencia, lote, artículo y localización) guarda el código de usuario autenticado. En sincronización Windows/Android se usa el usuario de la sesión IIS, y el cliente ya verifica que coincida con el usuario de la preparación offline. Los bloqueos existentes serializan las operaciones; el siguiente conteo, reintentos, eliminación o edición de datos auxiliares no reemplazan el autor. Una fila de Excel sin conteo físico se crea en 999 con COD_USUARIO nulo; si luego se cuenta físicamente esa misma fila, se registra el primer usuario. Excel y aplicación de la toma no modifican autores existentes.

Los registros históricos que ya tienen conteos pero no tienen autor permanecen sin autor conocido. No se asigna el usuario de un conteo posterior como si fuera el primero. Tampoco se modifica ningún autor previamente registrado. Si se desea recuperar autores históricos, revisar primero la auditoría INV_OFFLINE_SYNC; no se ejecuta backfill automático.

Pruebas: primer conteo con A, segundo con B conserva A; reenvío idempotente conserva A; mismo artículo en otra ubicación tiene autor propio; Excel sobre fila existente conserva A; Excel sin detalle crea 999 con null; primer conteo físico posterior en 999 con C guarda C; aplicar conserva todos los autores. Publicar solo web; no cambia el contrato de los clientes.
