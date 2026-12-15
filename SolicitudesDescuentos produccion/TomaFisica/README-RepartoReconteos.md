# Reparto de diferencias y reporte final

## Instalación
1. Ejecutar SQL/INV_DETTOMAFIS_COD_USUARIO.sql si aún falta la columna.
2. Ejecutar SQL/INV_OFFLINE_SYNC_CORRECCION.sql si faltan columnas de auditoría.
3. Ejecutar SQL/INV_TOMA_RECONTEO.sql una sola vez, propietario TOMAFIS. Crea dos tablas, no borra datos. Si una ya existe, revisar estructura antes de ejecutar el resto.
4. Publicar IIS y regenerar APK 1.3.1 (versionCode 8) y Windows local. Instalar sin desinstalar. Sincronizar capturas normales antes de generar el reparto y descargar de nuevo.

## Excel
Opción 5, solo toma A. Una fila por artículo con diferencia vigente o reconteo completado. CANT FINAL = suma CAN_EXISTE. T1/T2/Excel muestran cantidades vigentes al aplicar. DIF T1 y DIF FINAL restan Excel si aplica; si no, T2 o T1. Valores faltantes quedan vacíos. Sin T2 se omite esa columna. Hoja Reconteos contiene las cantidades anteriores por localización cuando hay tareas completadas. No hay reconstrucción retroactiva de diferencias que se corrigieron antes del nuevo flujo.

## Reparto
En Consultar / Aplicar, elegir participantes AM/EMP de compañía/sucursal configuradas y guardar. Una vez completos los conteos y Excel (si aplica), generar. Cada línea física de un artículo con diferencia es candidata, con autor original y todos los autores conocidos por auditoría. La concentración de diferencias se calcula por líneas físicas del autor original, advertencia >=30%; el administrador decide desmarcar usuarios. Reparto exclusivo entre usuarios marcados, con asignación inicial por menor carga y caminos de reasignación para equilibrar cuando sea posible. No se garantiza igualdad exacta cuando hay restricciones. Si alguna línea física no tiene participante elegible, no se publica un reparto parcial: se conserva el anterior y se indica el bloqueo. Los artículos sin ubicación/conteo físico se muestran aparte para resolución administrativa. Históricos sin autor comprobable de T1/T2 y artículos solo Excel sin ubicación física requieren revisión administrativa. Los nuevos conteos web también se auditan en INV_OFFLINE_SYNC para conocer el autor de cada etapa.

Regenerar reemplaza pendientes y conserva completadas (una ronda de reconteo por línea). Los UUID de las tareas sustituidas dejan de ser válidos. No genera una segunda ronda automática. El administrador debe revisar diferencias restantes y decidir CAN_EXISTE al aplicar; se impide aplicar mientras haya tareas asignadas pendientes. Se bloquean reemplazo Excel y eliminación web durante pendientes. Una vez iniciado reparto no se permite captura/consulta normal del módulo de conteos para esa toma; el administrador conserva su revisión en Crear / Aplicar.

## Aplicación
Descargar toma como siempre; el servidor devuelve solo asignaciones propias (sin T1/T2/T3 ni valores anteriores). Consulta muestra ubicación, código, descripción y cantidad vacía; solo el propio reconteo local puede aparecer. Guardar offline, Enviar sincroniza por UUID, verifica identidad, membresía, ubicación, etapa y versión original, y guarda T2 para tipos 2/3 o T1 para tipo 1/4, conserva autor, Excel, CAN_EXISTE, origen y batch. No permite que el autor conocido recuente su propia línea. Reintento del mismo ID/cantidad confirma sin duplicar. El servidor no devuelve cantidades de otros conteos. Preparaciones antiguas descargadas sin conexión en otros equipos no se pueden revocar remotamente; sincronizar y actualizar los clientes antes de distribuir. Las operaciones locales de un reparto sustituido quedan en conflicto y deben resolverse antes de descargar de nuevo.

## Verificación
Probar en IIS/Oracle: tipo 4 y 3; reparto equilibrado y restricciones por autores; concentración 30%; usuario sin tareas; descarga no contiene cantidades originales; sesión distinta; reenvío; reasignación; toma aplicada; T1/T2/Excel y autor original; datos locales y sincronización; Excel con diferencias positivas/negativas y cero final.

## Una sola toma local
Cada descarga exitosa sustituye atómicamente todas las preparaciones y operaciones previamente confirmadas del dispositivo, incluso si cambia etapa o usuario. Si hay conteos, códigos, reconteos o conflictos no confirmados, no se permite descargar otra toma. Una descarga fallida conserva la anterior. Si se actualiza desde una versión con varias tomas antiguas pendientes, deben resolverse primero; no se borran silenciosamente. Windows no permite restaurar un respaldo de otra toma sobre una preparación existente.
