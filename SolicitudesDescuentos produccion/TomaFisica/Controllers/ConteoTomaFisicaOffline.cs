using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

// Extensión del controlador existente: conserva exactamente las mismas validaciones
// de compañía, bodega, localización, artículo, origen y batch.
public partial class ConteoTomaFisicaController
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult OfflineIdentidad([FromServices] IAntiforgery antiforgery)
    {
        var usuario = User.FindFirst(ClaimTypes.NameIdentifier)?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(usuario)) return Unauthorized(new { ok = false });
        // El HTML offline es estático: se obtiene un token nuevo sólo al sincronizar.
        var token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        return Json(new { ok = true, usuario, cia = ObtenerCodCia(),
            sucursal = ObtenerCodSucursal(), token });
    }

    // Se ejecuta CON conexión: la instantánea congela los conteos previos existentes
    // en Oracle. Conteo 2/3 jamás acepta datos previos pendientes en otro dispositivo.
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> OfflinePreparar(
        int secuencia, string? modo, CancellationToken cancellationToken)
    {
        var usuario = User.FindFirst(ClaimTypes.NameIdentifier)?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(usuario))
            return Unauthorized(new { ok = false, mensaje = "Debe iniciar sesión." });

        // Serializar la preparación con la generación del reparto: nunca
        // entregar el paquete normal mientras se está activando un reparto.
        await using var txPreparacion = await _context.Database.BeginTransactionAsync(cancellationToken);
        if(!await BloquearTomaAsync(secuencia,cancellationToken))
            return NotFound(new {ok=false,mensaje="La toma no existe."});
        var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo:true);
        if (!validacion.Ok)
            return BadRequest(new { ok = false, mensaje = validacion.Mensaje });

        var toma = validacion.Toma!;
        if (await _context.Set<INV_TOMA_DIF_ASIG>().AnyAsync(x => x.SECUENCIA == secuencia, cancellationToken))
            return await PrepararReconteoCiegoAsync(toma, validacion.Bodega!, usuario, cancellationToken);
        var cia = Normalizar(toma.COD_CIA);
        var bodega = Normalizar(toma.COD_BODEGA);

        var articulosDb = await _context.INV_ARTICULOs.AsNoTracking()
            .Select(x => new { x.COD_ARTICULO, x.DESCRIPCION, x.MEDIDA,
                x.TIPOINVENTARIO, x.REQUIEREBATCH, x.MULTIPLOCAJA })
            .ToListAsync(cancellationToken);
        var articulos = articulosDb.Select(x => new {
            codigo = Normalizar(x.COD_ARTICULO),
            descripcion = (x.DESCRIPCION ?? "").Trim(),
            medida = (x.MEDIDA ?? "").Trim(),
            multiploCaja = x.MULTIPLOCAJA,
            requiereBatch = false
        }).Where(x => x.codigo.Length > 0).ToList();

        var codigosDb = await _context.INV_ARTIC_CODBARs.AsNoTracking()
            .Where(x => x.COD_CIA != null && x.COD_CIA.Trim() == cia)
            .Select(x => new { x.COD_BARRAS, x.COD_ARTICULO })
            .ToListAsync(cancellationToken);
        var codigos = codigosDb.Select(x => new {
            barras = Normalizar(x.COD_BARRAS), articulo = Normalizar(x.COD_ARTICULO)
        }).Where(x => x.barras.Length > 0).ToList();

        var localizacionesDb = await _context.INV_LOCs.AsNoTracking()
            .Where(x => x.COD_CIA != null && x.COD_BODEGA != null &&
                x.COD_CIA.Trim() == cia && x.COD_BODEGA.Trim() == bodega)
            .Select(x => x.LOCALIZA).ToListAsync(cancellationToken);
        var localizaciones = localizacionesDb
            .Select(Normalizar).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var origenesDb = await _context.INV_ORIGENs.AsNoTracking()
            .Where(x => x.ORIGEN.HasValue)
            .Select(x => new { x.ORIGEN, x.DESCRIPCION }).ToListAsync(cancellationToken);
        var origenes = origenesDb.Select(x => new {
            codigo = x.ORIGEN!.Value, descripcion = (x.DESCRIPCION ?? "").Trim()
        }).GroupBy(x => x.codigo).Select(x => x.First()).OrderBy(x => x.codigo).ToList();

        var detalleDb = await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null &&
                (x.CONTEO1.HasValue || x.CONTEO2.HasValue || x.CONTEO3.HasValue ||
                    (x.LOCALIZA.Trim() != "001" && x.LOCALIZA.Trim() != "999")))
            .Select(x => new { x.LOCALIZA, x.COD_ARTICULO, x.CONTEO1, x.CONTEO2, x.CONTEO3,
                x.ORIGEN, x.BATCH, x.FECHALOTE }).ToListAsync(cancellationToken);
        var detalles = detalleDb.Select(x => new {
            localiza = Normalizar(x.LOCALIZA),
            articulo = Normalizar(x.COD_ARTICULO),
            conteo1 = x.CONTEO1, conteo2 = x.CONTEO2, conteo3 = x.CONTEO3,
            origen = x.ORIGEN, batch = Normalizar(x.BATCH), fechaLote = x.FECHALOTE
        }).ToList();

        // PRDBATCH es el catálogo de batch/artículo y contiene la fecha.
        // Evita depender de PNORDENES, que no está disponible en esta instancia.
        var batches = new List<object>();
        // Descargar fechas conocidas también para artículos con batch opcional.
        if (articulos.Count > 0)
        {
            await _context.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                using var comando = (OracleCommand)_context.Database.GetDbConnection().CreateCommand();
                comando.CommandText = @"
SELECT TRIM(R.BATCH) AS BATCH, TRIM(R.ARTICULO) AS ARTICULO,
       MAX(R.FECHA) AS FECHA
FROM TOMAFIS.PRDBATCH R
WHERE R.BATCH IS NOT NULL AND R.ARTICULO IS NOT NULL
GROUP BY TRIM(R.BATCH), TRIM(R.ARTICULO)";
                await using var lector = await comando.ExecuteReaderAsync(cancellationToken);
                while (await lector.ReadAsync(cancellationToken))
                {
                    if (lector.IsDBNull(0) || lector.IsDBNull(1)) continue;
                    batches.Add(new {
                        batch = Normalizar(lector.GetString(0)),
                        articulo = Normalizar(lector.GetString(1)),
                        fecha = lector.IsDBNull(2) ? (string?)null :
                            lector.GetDateTime(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    });
                }
            }
            finally { await _context.Database.CloseConnectionAsync(); }
        }

        if (await _context.Set<INV_TOMA_DIF_ASIG>().AnyAsync(x => x.SECUENCIA == secuencia, cancellationToken))
            return await PrepararReconteoCiegoAsync(toma, validacion.Bodega!, usuario, cancellationToken);
        var delimitador = _configuration["TomaFisica:DELIMITADOR"]?.Trim();
        if (string.IsNullOrWhiteSpace(delimitador)) delimitador = "%";
        return Json(new
        {
            ok = true,
            version = 1,
            preparadoEn = DateTime.UtcNow,
            usuario,
            cia,
            sucursal = ObtenerCodSucursal(),
            secuencia,
            modo = validacion.Modo,
            tipoToma = Normalizar(toma.TIPO),
            bodega,
            descripcionBodega = (validacion.Bodega?.DES_BODEGA ?? "").Trim(),
            delimitador,
            articulos, codigos, localizaciones, origenes, detalles, batches
        });
    }

    public sealed class OperacionConteoOffline
    {
        public string? IdOperacion { get; set; }
        public int Secuencia { get; set; }
        public string? Modo { get; set; }
        public string? Localiza { get; set; }
        public string? CodigoArticulo { get; set; }
        public string? Cantidad { get; set; }
        public string? Origen { get; set; }
        public string? Batch { get; set; }
        public string? TipoOperacion { get; set; }
        public string? CantidadAnterior { get; set; }
        public string? IdAsignacion { get; set; }
        public string? CodigoBarras { get; set; }
    }

    // Cada envío es una operación única, no un UPDATE ciego. Si la etapa ya tiene
    // conteo, responde 409 y conserva el pendiente local para revisión.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OfflineSincronizar(
        [FromBody] OperacionConteoOffline? operacion,
        [FromServices] ILogger<ConteoTomaFisicaController> logger,
        CancellationToken cancellationToken)
    {
        var usuario = User.FindFirst(ClaimTypes.NameIdentifier)?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(usuario) || usuario.Length > 30)
            return Unauthorized(new { ok = false, mensaje = "Inicie sesión de nuevo para sincronizar." });
        if (operacion != null && Normalizar(operacion.TipoOperacion) == "RECONTEO")
            return await SincronizarReconteoCiegoAsync(operacion, usuario, logger, cancellationToken);
        if (operacion != null && Normalizar(operacion.TipoOperacion) == "CODBAR")
            return await RegistrarCodigoBarrasAsync(operacion.Secuencia, operacion.Modo, operacion.CodigoArticulo, operacion.CodigoBarras, cancellationToken);
        if (operacion == null ||
            !Guid.TryParse(operacion.IdOperacion, out var guid) ||
            operacion.Secuencia <= 0 || NormalizarModo(operacion.Modo) == null)
            return BadRequest(new { ok = false, mensaje = "Operación de conteo inválida." });

        var tipoOperacion = Normalizar(operacion.TipoOperacion);
        var correccion = tipoOperacion == "CORRECCION";
        if (tipoOperacion.Length > 0 && tipoOperacion != "CONTEO" && !correccion)
            return BadRequest(new { ok = false, mensaje = "Tipo de operación inválido." });
        decimal? cantidadAnterior = null;
        if (correccion)
        {
            if (!TryParseCantidad(operacion.CantidadAnterior, out var anteriorCantidad) ||
                anteriorCantidad < 0 || anteriorCantidad >= 10000000000m ||
                decimal.Round(anteriorCantidad, 4) != anteriorCantidad)
                return BadRequest(new { ok = false, mensaje = "Cantidad anterior inválida. Descargue nuevamente la toma." });
            cantidadAnterior = anteriorCantidad;
        }
        var id = guid.ToString("D");
        var modo = NormalizarModo(operacion.Modo)!;
        var localiza = Normalizar(operacion.Localiza);
        var codigo = Normalizar(operacion.CodigoArticulo);
        var batch = Normalizar(operacion.Batch);
        var origenTexto = (operacion.Origen ?? "").Trim();
        if (correccion) { origenTexto = ""; batch = ""; }
        if (localiza.Length == 0 || localiza.Length > 15 ||
            codigo.Length == 0 || codigo.Length > 25 || batch.Length > 30)
            return BadRequest(new { ok = false, mensaje = "Localización, artículo o batch inválidos." });
        if (!TryParseCantidad(operacion.Cantidad, out var cantidad) || cantidad < 0 ||
            cantidad >= 10000000000m || decimal.Round(cantidad, 4) != cantidad)
            return BadRequest(new { ok = false, mensaje = "Cantidad inválida (máximo 4 decimales)." });

        var cia = ObtenerCodCia();
        var sucursal = ObtenerCodSucursal();
        if (cia.Length == 0 || sucursal.Length == 0)
            return Unauthorized(new { ok = false, mensaje = "No se conoce la compañía o sucursal." });

        try
        {
            await using var transaccion = await _context.Database.BeginTransactionAsync(cancellationToken);

            // Serializar operaciones de la misma toma, incluidos dos dispositivos.
            // Comprobar la toma bajo el bloqueo evita sincronizar una toma ya cerrada.
            string estadoToma, tipoToma;
            await using (var bloqueo = (OracleCommand)_context.Database.GetDbConnection().CreateCommand())
            {
                bloqueo.BindByName = true;
                bloqueo.Transaction = (OracleTransaction)transaccion.GetDbTransaction();
                bloqueo.CommandText = @"SELECT ESTADO, TIPO FROM TOMAFIS.INV_TOMAFIS
WHERE SECUENCIA = :secuencia AND TRIM(COD_CIA) = :cia FOR UPDATE WAIT 20";
                bloqueo.Parameters.Add("secuencia", OracleDbType.Int32).Value = operacion.Secuencia;
                bloqueo.Parameters.Add("cia", OracleDbType.Varchar2).Value = cia;
                await using var lector = await bloqueo.ExecuteReaderAsync(cancellationToken);
                if (!await lector.ReadAsync(cancellationToken))
                    return NotFound(new { ok = false, mensaje = "La toma ya no existe." });
                estadoToma = Normalizar(lector.IsDBNull(0) ? "" : lector.GetString(0));
                tipoToma = Normalizar(lector.IsDBNull(1) ? "" : lector.GetString(1));
            }

            // Confirmación idempotente: si se recibió el envío pero se perdió
            // la respuesta de red, el mismo ID se reconoce sin volver a guardar.
            await using (var anterior = (OracleCommand)_context.Database.GetDbConnection().CreateCommand())
            {
                anterior.BindByName = true;
                anterior.Transaction = (OracleTransaction)transaccion.GetDbTransaction();
                anterior.CommandText = @"SELECT USUARIO, COD_CIA, COD_SUCURSAL, SECUENCIA,
    MODO, LOCALIZA, COD_ARTICULO, CANTIDAD, ORIGEN, BATCH, NVL(TIPO_OPERACION,'CONTEO'), CANTIDAD_ANTERIOR
FROM TOMAFIS.INV_OFFLINE_SYNC
WHERE ID_OPERACION = :id";
                anterior.Parameters.Add("id", OracleDbType.Varchar2).Value = id;
                await using var lector = await anterior.ExecuteReaderAsync(cancellationToken);
                if (await lector.ReadAsync(cancellationToken))
                {
                    var mismo =
                        Normalizar(lector.GetString(0)) == Normalizar(usuario) &&
                        Normalizar(lector.GetString(1)) == Normalizar(cia) &&
                        Normalizar(lector.GetString(2)) == Normalizar(sucursal) &&
                        lector.GetInt32(3) == operacion.Secuencia &&
                        Normalizar(lector.GetString(4)) == modo &&
                        Normalizar(lector.GetString(5)) == localiza &&
                        Normalizar(lector.GetString(6)) == codigo &&
                        lector.GetDecimal(7) == cantidad &&
                        (lector.IsDBNull(8) ? "" : Convert.ToString(lector.GetValue(8), CultureInfo.InvariantCulture)) == origenTexto &&
                        Normalizar(lector.IsDBNull(9) ? "" : lector.GetString(9)) == batch &&
                        Normalizar(lector.GetString(10)) == (correccion ? "CORRECCION" : "CONTEO") &&
                        (lector.IsDBNull(11) ? (decimal?)null : lector.GetDecimal(11)) == cantidadAnterior;
                    if (!mismo)
                        return Conflict(new { ok = false, mensaje = "El identificador de operación ya pertenece a otro conteo." });
                    return Json(new { ok = true, repetido = true, mensaje = "Conteo ya sincronizado anteriormente." });
                }
            }

            if (estadoToma != "L" || tipoToma == "D" ||
                (modo == "2" && tipoToma != "2" && tipoToma != "3") ||
                modo == "3")
                return Conflict(new { ok = false, mensaje = "La toma cambió de estado o ya no admite esta etapa. Revisión necesaria." });

            var validacion = await ObtenerTomaValidaAsync(operacion.Secuencia, modo, cancellationToken);
            if (!validacion.Ok)
                return Conflict(new { ok = false, mensaje = validacion.Mensaje });
            var localizacion = await ValidarLocalizacionAsync(validacion.Toma!, localiza, cancellationToken);
            if (!localizacion.Ok)
                return Conflict(new { ok = false, mensaje = localizacion.Mensaje });
            var articulo = await ResolverArticuloAsync(cia, codigo, cancellationToken);
            if (articulo == null || articulo.CodigoNormalizado != codigo)
                return Conflict(new { ok = false, mensaje = "El artículo dejó de existir o cambió. Revisión necesaria." });

            await BloquearDetalleAsync(operacion.Secuencia, localiza, codigo, cancellationToken);

            var detalle = await _context.INV_DETTOMAFIs.FirstOrDefaultAsync(x =>
                x.SECUENCIA == operacion.Secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null && x.COD_ARTICULO != null &&
                x.LOCALIZA.Trim().ToUpper() == localiza &&
                x.COD_ARTICULO.Trim().ToUpper() == codigo, cancellationToken);

            if (modo == "2" && !(detalle?.CONTEO1 >= 0))
                return Conflict(new { ok = false, mensaje = "El artículo no tiene Conteo 1 guardado en el servidor." });
            if (modo == "3" && !(detalle?.CONTEO2 >= 0))
                return Conflict(new { ok = false, mensaje = "El artículo no tiene Conteo 2 guardado en el servidor." });
            var actual = modo switch {
                "1" => detalle?.CONTEO1, "2" => detalle?.CONTEO2, _ => detalle?.CONTEO3
            };
            if (correccion)
            {
                var modoEditable = tipoToma is "2" or "3" ? "2" :
                    tipoToma is "P" or "1" or "4" ? "1" : "";
                if (modo != modoEditable || detalle == null || !actual.HasValue)
                    return Conflict(new { ok = false, mensaje = "Solo se puede corregir el último conteo físico existente de esta toma." });
                if (actual != cantidadAnterior)
                    return Conflict(new { ok = false, mensaje = "Otro usuario modificó la cantidad. Descargue nuevamente la toma.", cantidadRegistrada = actual });
                if (actual == cantidad)
                    return BadRequest(new { ok = false, mensaje = "La cantidad no cambió." });
                if (!await ArticuloConDiferenciaAsync(operacion.Secuencia, tipoToma, codigo, cancellationToken))
                    return Conflict(new { ok = false, mensaje = "El artículo ya no presenta diferencias. Descargue nuevamente la toma." });
                // Modificar exclusivamente la cantidad. No tocar autor, Excel, origen, batch ni existencia.
                if (modo == "1") detalle.CONTEO1 = cantidad;
                else detalle.CONTEO2 = cantidad;
            }
            else
            {
                if (actual.HasValue)
                    return Conflict(new { ok = false, codigo = "CONTEO_EXISTENTE", cantidadRegistrada = actual,
                        mensaje = $"Ya existe un conteo confirmado ({actual.Value.ToString(CultureInfo.InvariantCulture)}) para esta toma, localización, artículo y etapa. Se conserva el primero." });

                const string origenKey = "18";
                var origen = await ResolverOrigenAsync(origenKey, cancellationToken);
                if (!origen.Ok)
                    return Conflict(new { ok = false, mensaje = origen.Mensaje });

                var batchKey = batch;
                if (modo != "1" && batchKey.Length == 0) batchKey = Normalizar(detalle?.BATCH);
                var batchRes = await ResolverOCrearBatchAsync(batchKey, articulo.Codigo,
                    articulo.Descripcion, cancellationToken);
                if (!batchRes.Ok)
                    return Conflict(new { ok = false, mensaje = batchRes.Mensaje });

                if (detalle == null)
                {
                    detalle = new INV_DETTOMAFI {
                        SECUENCIA = operacion.Secuencia, COD_LOTE = LotePredeterminado,
                        LOCALIZA = localiza, COD_ARTICULO = articulo.Codigo,
                        CAN_EXISTE = 0, COSTO = 0, LOCAL1 = "S", REPLICA1 = "S",
                        RESERVA = "N"
                    };
                    _context.INV_DETTOMAFIs.Add(detalle);
                }
                // El autor proviene de la sesión autenticada, no del payload offline.
                RegistrarPrimerUsuarioConteo(detalle, usuario, modo);
                if (modo == "1") detalle.CONTEO1 = cantidad;
                else if (modo == "2") detalle.CONTEO2 = cantidad;
                else detalle.CONTEO3 = cantidad;
                detalle.ORIGEN = origen.Origen;
                detalle.BATCH = batchRes.Batch;
                detalle.FECHALOTE = batchRes.Fecha;
                await AsegurarLocalizacionAsync(validacion.Toma!, localiza, cancellationToken);
            }
            await _context.SaveChangesAsync(cancellationToken);

            await using (var auditoria = (OracleCommand)_context.Database.GetDbConnection().CreateCommand())
            {
                auditoria.BindByName = true;
                auditoria.Transaction = (OracleTransaction)transaccion.GetDbTransaction();
                auditoria.CommandText = @"INSERT INTO TOMAFIS.INV_OFFLINE_SYNC
(ID_OPERACION, USUARIO, COD_CIA, COD_SUCURSAL, SECUENCIA, MODO,
 LOCALIZA, COD_ARTICULO, CANTIDAD, ORIGEN, BATCH, FECHA_ENVIO, TIPO_OPERACION, CANTIDAD_ANTERIOR)
VALUES (:id, :usuario, :cia, :sucursal, :secuencia, :modo,
 :localiza, :articulo, :cantidad, :origen, :batch, SYSDATE, :tipoOperacion, :cantidadAnterior)";
                auditoria.Parameters.Add("id", OracleDbType.Varchar2).Value = id;
                auditoria.Parameters.Add("usuario", OracleDbType.Varchar2).Value = usuario;
                auditoria.Parameters.Add("cia", OracleDbType.Varchar2).Value = cia;
                auditoria.Parameters.Add("sucursal", OracleDbType.Varchar2).Value = sucursal;
                auditoria.Parameters.Add("secuencia", OracleDbType.Int32).Value = operacion.Secuencia;
                auditoria.Parameters.Add("modo", OracleDbType.Varchar2).Value = modo;
                auditoria.Parameters.Add("localiza", OracleDbType.Varchar2).Value = localiza;
                auditoria.Parameters.Add("articulo", OracleDbType.Varchar2).Value = articulo.CodigoNormalizado;
                auditoria.Parameters.Add("cantidad", OracleDbType.Decimal).Value = cantidad;
                // Guardar el payload ORIGINAL para que un reintento identifique el mismo
                // envío, incluso si en Conteo 2/3 se heredó origen o batch del servidor.
                auditoria.Parameters.Add("origen", OracleDbType.Int32).Value =
                    origenTexto.Length > 0 ? (object)byte.Parse(origenTexto, CultureInfo.InvariantCulture) : DBNull.Value;
                auditoria.Parameters.Add("batch", OracleDbType.Varchar2).Value =
                    batch.Length > 0 ? (object)batch : DBNull.Value;
                auditoria.Parameters.Add("tipoOperacion", OracleDbType.Varchar2).Value = correccion ? "CORRECCION" : "CONTEO";
                auditoria.Parameters.Add("cantidadAnterior", OracleDbType.Decimal).Value = cantidadAnterior.HasValue ? (object)cantidadAnterior.Value : DBNull.Value;
                await auditoria.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaccion.CommitAsync(cancellationToken);
            return Json(new { ok = true, repetido = false, mensaje = correccion ? "Corrección sincronizada correctamente." : "Conteo sincronizado correctamente.",
                secuencia = operacion.Secuencia, modo, localiza, codigoArticulo = codigo, cantidad,
                batch = detalle.BATCH, fechaLote = detalle.FECHALOTE });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (EsBloqueoTemporal(ex))
        {
            _context.ChangeTracker.Clear();
            logger.LogWarning(ex, "Bloqueo temporal al sincronizar {IdOperacion} toma {Secuencia}", id, operacion.Secuencia);
            return StatusCode(503, new { ok = false, codigo = "BLOQUEO_TEMPORAL",
                mensaje = "Otra solicitud está guardando datos. Reintente con el mismo ID; el conteo no se confirmó." });
        }
        catch (DbUpdateException ex) when (
            ex.GetBaseException() is OracleException oracle && oracle.Number == 1)
        {
            _context.ChangeTracker.Clear();
            return Conflict(new { ok = false,
                mensaje = "Un registro fue agregado simultáneamente en Oracle. No se sobrescribió; revise el conteo." });
        }
        catch (OracleException ex) when (ex.Number == 1)
        {
            _context.ChangeTracker.Clear();
            return Conflict(new { ok = false,
                mensaje = "Un registro fue agregado simultáneamente en Oracle. No se sobrescribió; revise el conteo." });
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            _context.ChangeTracker.Clear();
            // ORA-00942 puede proceder de cualquier tabla del flujo.
            // Registrar excepción en IIS para localizar el objeto sin exponer SQL al cliente.
            logger.LogError(ex,
                "ORA-00942 durante sincronización offline {IdOperacion} toma {Secuencia}. " +
                "Verificar existencia y permisos de TOMAFIS.INV_OFFLINE_SYNC y demás tablas utilizadas.",
                id, operacion.Secuencia);
            return StatusCode(503, new { ok = false,
                codigo = "ORA-00942",
                mensaje = "El servidor Oracle no encuentra o no tiene permisos para una tabla requerida. " +
                          "Compruebe TOMAFIS.INV_OFFLINE_SYNC y los permisos de la cuenta de IIS. " +
                          "El conteo no se confirmó y permanece en el dispositivo." });
        }
        catch (Exception ex)
        {
            _context.ChangeTracker.Clear();
            logger.LogError(ex, "Error al sincronizar operación offline {IdOperacion} de toma {Secuencia}",
                id, operacion.Secuencia);
            return StatusCode(500, new { ok = false,
                mensaje = "Error al sincronizar. El conteo permanece pendiente; puede reintentarlo." });
        }
    }
}
