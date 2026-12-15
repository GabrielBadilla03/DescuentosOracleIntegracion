# Eliminar línea de conteo desde diferencias (web)

Crear Toma Física > Consultar / Aplicar > Diferencias > Ver líneas > Eliminar línea. Solo AM y tomas L. Se elimina el detalle físico de la ubicación seleccionada (C1 y C2), no el artículo completo. Se muestra usuario original y batch para identificar la línea. Si contiene CONTEO3, se conserva íntegro trasladándolo a otro detalle existente, o a una fila 999 con autor nulo si no quedan detalles. Si la propia fila 999 es la única y contiene Excel, se limpia únicamente su información física. No se toca el autor de otras líneas ni el encabezado.

El servidor bloquea la toma, verifica la diferencia vigente, la clave exacta y la firma del detalle para evitar borrar datos modificados desde la consulta. Se recalculan las diferencias y el resumen; se invalida la selección del artículo afectado. La operación es definitiva y queda registrada en el log IIS; no elimina auditoría offline existente. Un conteo nuevo aún no sincronizado podría volver a crear una línea borrada: confirmar pendientes de otros equipos antes de eliminar. Sin DDL adicional. Publicar solo web.

Pruebas pendientes IIS/Oracle: eliminar una de varias ubicaciones, conservar Excel cero y positivo, última línea a 999, fila física 999, diferencia resuelta, cambio concurrente, acceso EMP rechazado, toma A rechazada.
