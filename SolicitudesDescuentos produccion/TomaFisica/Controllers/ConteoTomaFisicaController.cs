using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.Data;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

[Authorize]
public partial class ConteoTomaFisicaController : Controller
{
    private const string LotePredeterminado = "001";
    private bool EsAdministradorConteoWeb => User.HasClaim("TomaFisicaGrupo", "AM");

    private IQueryable<INV_TOMA_DIF_ASIG> ReconteoPendienteLinea(int secuencia, string localiza, string articulo) =>
        _context.Set<INV_TOMA_DIF_ASIG>().Where(x =>
            x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
            x.COD_ARTICULO.Trim().ToUpper() == articulo &&
            x.LOCALIZA.Trim().ToUpper() == localiza && !x.FECHA_CONTEO.HasValue);

    private Task<bool> TieneRepartoAsync(int secuencia, CancellationToken ct) =>
        _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking().AnyAsync(x => x.SECUENCIA == secuencia, ct);

    private const string MensajeReconteoPendiente = "Este artículo en esta localización tiene un reconteo pendiente de sincronizar. No se puede ajustar hasta que se complete.";
    private readonly TomaFisDbContext _context;
    private readonly IConfiguration _configuration;

    public ConteoTomaFisicaController(TomaFisDbContext context, IConfiguration configuration)
    {
        _context = context;
        _configuration = configuration;
    }

    [HttpGet]
    public IActionResult Index() => View();

    [HttpGet]
    public async Task<IActionResult> ListarTomas(string? modo, CancellationToken cancellationToken, bool capturaWeb = false)
    {
        var modoKey = NormalizarModo(modo);
        if (modoKey == null)
            return BadRequest(new { ok = false, mensaje = "Modo de conteo inválido." });

        var codCia = ObtenerCodCia();
        var codSucursal = ObtenerCodSucursal();
        if (string.IsNullOrWhiteSpace(codCia) || string.IsNullOrWhiteSpace(codSucursal))
            return StatusCode(500, new { ok = false, mensaje = "No está configurada la compañía o la sucursal." });

        var bodegasSucursal = await _context.INV_BODEGAs.AsNoTracking()
            .Where(x => x.COD_CIA != null && x.COD_BODEGA != null && x.SUCURSAL != null &&
                x.COD_CIA.Trim() == codCia && x.SUCURSAL.Trim() == codSucursal)
            .Select(x => new { x.COD_BODEGA, x.DES_BODEGA })
            .ToListAsync(cancellationToken);

        var codigosBodega = bodegasSucursal
            .Select(x => (x.COD_BODEGA ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (codigosBodega.Count == 0)
            return Json(new { ok = true, tomas = Array.Empty<object>(),
                mensaje = $"No existen bodegas para CIA {codCia}, sucursal {codSucursal}." });

        var query = _context.INV_TOMAFIs.AsNoTracking().Where(x =>
            x.COD_CIA != null && x.COD_BODEGA != null && x.ESTADO != null && x.TIPO != null &&
            x.COD_CIA.Trim() == codCia && codigosBodega.Contains(x.COD_BODEGA.Trim()) &&
            x.ESTADO.Trim().ToUpper() == "L" && x.TIPO.Trim().ToUpper() != "D");

        if (modoKey == "2")
            query = query.Where(x => x.TIPO.Trim().ToUpper() == "2" || x.TIPO.Trim().ToUpper() == "3");
        if (modoKey == "3")
            return Json(new { ok = true, tomas = Array.Empty<object>(), mensaje = "La verificación se carga por Excel en Crear / Aplicar toma física." });

        // En las descargas, un reparto generado restringe la visibilidad
        // a sus participantes activos, incluso si el usuario es AM.
        // Solo la pantalla de captura administrativa solicita el bypass.
        if (!(capturaWeb && EsAdministradorConteoWeb))
        {
            var usuario=Normalizar(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);
            var repartos=_context.Set<INV_TOMA_DIF_ASIG>();
            var participantes=_context.Set<INV_TOMA_USUARIO>();
            query=query.Where(t=>!repartos.Any(r=>r.SECUENCIA==t.SECUENCIA) ||
                participantes.Any(u=>u.SECUENCIA==t.SECUENCIA&&u.ACTIVO=="S"&&u.COD_USUARIO.Trim().ToUpper()==usuario));
        }

        var tomasDb = await query.OrderByDescending(x => x.SECUENCIA)
            .Select(x => new { x.SECUENCIA, x.COD_BODEGA, x.FEC_MOVTO, x.ESTADO, x.TIPO, x.OBSERVACION })
            .ToListAsync(cancellationToken);

        var nombres = bodegasSucursal.GroupBy(x => Normalizar(x.COD_BODEGA), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => (x.First().DES_BODEGA ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

        var tomas = tomasDb.Select(t =>
        {
            var bodega = (t.COD_BODEGA ?? "").Trim();
            nombres.TryGetValue(bodega, out var nombre);
            return new { secuencia = t.SECUENCIA, codBodega = bodega, desBodega = nombre ?? "",
                fecha = t.FEC_MOVTO, estado = Normalizar(t.ESTADO), tipo = Normalizar(t.TIPO),
                observacion = (t.OBSERVACION ?? "").Trim() };
        }).ToList();
        return Json(new { ok = true, tomas });
    }

    [HttpGet]
    public async Task<IActionResult> CargarToma(int secuencia, string? modo, CancellationToken cancellationToken)
    {

        var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo: EsAdministradorConteoWeb);
        if (!validacion.Ok)
            return BadRequest(new { ok = false, mensaje = validacion.Mensaje });

        var toma = validacion.Toma!;
        var bodega = validacion.Bodega!;
        var modoKey = validacion.Modo!;
        var detalles = _context.INV_DETTOMAFIs.AsNoTracking().Where(x =>
            x.SECUENCIA == secuencia && x.LOCALIZA != null);
        detalles = modoKey switch
        {
            "1" => detalles.Where(x => x.CONTEO1.HasValue && x.CONTEO1.Value >= 0),
            "2" => detalles.Where(x => x.CONTEO1.HasValue && x.CONTEO1.Value >= 0),
            _ => detalles.Where(x => x.CONTEO2.HasValue && x.CONTEO2.Value >= 0)
        };
        var cantidad = await detalles.CountAsync(cancellationToken);
        var origenes = await _context.INV_ORIGENs.AsNoTracking()
            .Where(x => x.ORIGEN.HasValue)
            .OrderBy(x => x.ORIGEN)
            .Select(x => new { origen = x.ORIGEN, descripcion = x.DESCRIPCION == null ? "" : x.DESCRIPCION.Trim() })
            .ToListAsync(cancellationToken);
        return Json(new
        {
            ok = true,
            toma = new { secuencia = toma.SECUENCIA, codCia = Normalizar(toma.COD_CIA),
                codBodega = Normalizar(toma.COD_BODEGA), desBodega = (bodega.DES_BODEGA ?? "").Trim(),
                fecha = toma.FEC_MOVTO, estado = Normalizar(toma.ESTADO), tipo = Normalizar(toma.TIPO),
                observacion = (toma.OBSERVACION ?? "").Trim(), detallesVisibles = cantidad },
            origenes
        });
    }

    // Independiente de la búsqueda de artículo: se invoca al presionar Enter o salir de Localización.
    [HttpGet]
    public async Task<IActionResult> ValidarLocalizacion(int secuencia, string? modo,
        string? localiza, CancellationToken cancellationToken)
    {

        var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo: EsAdministradorConteoWeb);
        if (!validacion.Ok)
            return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
        var localizaKey = Normalizar(localiza);
        var resultado = await ValidarLocalizacionAsync(validacion.Toma!, localizaKey, cancellationToken);
        if (!resultado.Ok)
            return BadRequest(new { ok = false, mensaje = resultado.Mensaje });
        return Json(new { ok = true, localiza = localizaKey, mensaje = $"Localización {localizaKey} válida." });
    }

    [HttpGet]
    public async Task<IActionResult> ResolverArticulo(int secuencia, string? modo,
        string? localiza, string? codigo, CancellationToken cancellationToken)
    {

        var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo: EsAdministradorConteoWeb);
        if (!validacion.Ok)
            return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
        var toma = validacion.Toma!;
        var localizaKey = Normalizar(localiza);
        var validacionLocaliza = await ValidarLocalizacionAsync(toma, localizaKey, cancellationToken);
        if (!validacionLocaliza.Ok)
            return BadRequest(new { ok = false, mensaje = validacionLocaliza.Mensaje });

        var interpretacion = InterpretarCodigoEscaneado(codigo);
        if (!interpretacion.Ok)
            return BadRequest(new { ok = false, mensaje = interpretacion.Mensaje });
        var articulo = await ResolverArticuloAsync(Normalizar(toma.COD_CIA), interpretacion.Codigo!, cancellationToken);
        if (articulo == null)
            return NotFound(new { ok = false, mensaje = $"El código {interpretacion.Codigo} no corresponde a un artículo existente." });

        var detalle = await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null && x.COD_ARTICULO != null &&
                x.LOCALIZA.Trim().ToUpper() == localizaKey &&
                x.COD_ARTICULO.Trim().ToUpper() == articulo.CodigoNormalizado)
            .Select(x => new { x.CONTEO1, x.CONTEO2, x.CONTEO3, x.ORIGEN, x.BATCH, x.FECHALOTE })
            .FirstOrDefaultAsync(cancellationToken);

        // Conteo 2 y verificacion solo admiten articulos registrados en la etapa anterior.
        if (validacion.Modo == "2" && !(detalle?.CONTEO1 >= 0))
            return BadRequest(new { ok = false,
                mensaje = $"El articulo {articulo.Codigo} debe estar registrado en Conteo 1, en esta misma localizacion, antes de Conteo 2." });
        if (validacion.Modo == "3" && !(detalle?.CONTEO2 >= 0))
            return BadRequest(new { ok = false,
                mensaje = $"El articulo {articulo.Codigo} debe estar registrado en Conteo 2, en esta misma localizacion, antes de Verificacion." });

        const string desOrigen = "";
        decimal? conteoActual = validacion.Modo switch
        {
            "1" => detalle?.CONTEO1, "2" => detalle?.CONTEO2,
            "3" => detalle?.CONTEO3, _ => null
        };
        if (conteoActual.HasValue && !EsAdministradorConteoWeb)
            return Conflict(new { ok = false, codigo = "CONTEO_EXISTENTE",
                mensaje = "Ya existe un conteo de este artículo en esta localización y etapa. No se puede guardar nuevamente." });
        var pendiente = EsAdministradorConteoWeb
            ? await ReconteoPendienteLinea(secuencia, localizaKey, articulo.CodigoNormalizado)
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            : null;
        // Un AM puede completar una etapa faltante incluso si ya fue repartida.
        // No se permite reemplazar una cantidad que otro usuario está recontando.
        if (pendiente != null && (conteoActual.HasValue || pendiente.MODO != validacion.Modo ||
            (RequiereLocalizar(pendiente) && localizaKey == "999")))
            return Conflict(new { ok = false, codigo = "RECONTEO_PENDIENTE", mensaje = MensajeReconteoPendiente });

        var puedeReemplazar = conteoActual.HasValue && EsAdministradorConteoWeb &&
            (validacion.Modo is "1" or "2");
        return Json(new { ok = true, codigoArticulo = articulo.Codigo, descripcion = articulo.Descripcion,
            medida = articulo.Medida, multiploCaja = articulo.MultiploCaja, requiereBatch = false,
             cantidadEscaneada = interpretacion.Cantidad,
            existeDetalle = detalle != null, conteoActual, puedeReemplazar, asignacionPendiente = pendiente != null,
            cantidadAnterior = puedeReemplazar ? conteoActual!.Value.ToString(CultureInfo.InvariantCulture) : null,
            conteo1 = detalle?.CONTEO1, conteo2 = detalle?.CONTEO2, conteo3 = detalle?.CONTEO3,
            origen = detalle?.ORIGEN, desOrigen, batch = (detalle?.BATCH ?? "").Trim(),
            fechaLote = detalle?.FECHALOTE });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GuardarConteo(int secuencia, string? modo, string? localiza,
        string? codigo, string? cantidad, string? origen, string? batch, CancellationToken cancellationToken,
        bool confirmarReemplazo = false, string? cantidadAnterior = null,
        string? cajas = null, string? unidadesSueltas = null, bool confirmarAsignacion = false)
    {
        var usuario = User.FindFirst(ClaimTypes.NameIdentifier)?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(usuario) || usuario.Length > 30)
            return Unauthorized(new { ok = false, mensaje = "Debe iniciar sesión con un usuario válido." });

        try
        {
            await using var transaccion = await _context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BloquearTomaAsync(secuencia, cancellationToken))
                return NotFound(new { ok = false, mensaje = "La toma ya no existe." });

            var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo: EsAdministradorConteoWeb);
            if (!validacion.Ok)
                return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
            var toma = validacion.Toma!;
            var modoKey = validacion.Modo!;
            var localizaKey = Normalizar(localiza);
            var localizacion = await ValidarLocalizacionAsync(toma, localizaKey, cancellationToken);
            if (!localizacion.Ok)
                return BadRequest(new { ok = false, mensaje = localizacion.Mensaje });
            var interpretacion = InterpretarCodigoEscaneado(codigo);
            if (!interpretacion.Ok)
                return BadRequest(new { ok = false, mensaje = interpretacion.Mensaje });

            var articulo = await ResolverArticuloAsync(Normalizar(toma.COD_CIA), interpretacion.Codigo!, cancellationToken);
            if (articulo == null)
                return NotFound(new { ok = false, mensaje = $"El código {interpretacion.Codigo} no corresponde a un artículo existente." });

            // El total mostrado en el navegador no es editable y se comprueba
            // contra el múltiplo vigente en Oracle antes de guardar.
            if (!TryCalcularCantidadWeb(cajas, unidadesSueltas, articulo.MultiploCaja, out var cantidadFinal))
                return BadRequest(new { ok = false, mensaje = "Digite cajas o unidades sueltas válidas. Revise el múltiplo de caja y el máximo de 4 decimales." });
            if (!TryParseCantidad(cantidad, out var totalMostrado) || totalMostrado != cantidadFinal)
                return Conflict(new { ok = false, codigo = "CONTEO_CAMBIO",
                    mensaje = "El total calculado no coincide con el múltiplo actual. Vuelva a validar el artículo." });

            await BloquearDetalleAsync(secuencia, localizaKey, articulo.CodigoNormalizado, cancellationToken);
            var detalle = await _context.INV_DETTOMAFIs.FirstOrDefaultAsync(x =>
                x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null && x.COD_ARTICULO != null &&
                x.LOCALIZA.Trim().ToUpper() == localizaKey &&
                x.COD_ARTICULO.Trim().ToUpper() == articulo.CodigoNormalizado,
                cancellationToken);

            if (modoKey == "2" && !(detalle?.CONTEO1 >= 0))
                return BadRequest(new { ok = false,
                    mensaje = "Solo puede registrar Conteo 2 para articulos que ya tengan Conteo 1 en esta toma y localizacion." });
            if (modoKey == "3" && !(detalle?.CONTEO2 >= 0))
                return BadRequest(new { ok = false,
                    mensaje = "Solo puede registrar Verificacion para articulos que ya tengan Conteo 2 en esta toma y localizacion." });

            var actual = modoKey switch
            {
                "1" => detalle?.CONTEO1, "2" => detalle?.CONTEO2, _ => detalle?.CONTEO3
            };
            // Comprobar de nuevo bajo el bloqueo de la toma, que también usa
            // la sincronización de reconteos. Una asignación completada no bloquea.
            var pendiente = EsAdministradorConteoWeb
                ? await ReconteoPendienteLinea(secuencia, localizaKey, articulo.CodigoNormalizado)
                    .SingleOrDefaultAsync(cancellationToken)
                : null;
            if (pendiente != null && (actual.HasValue || pendiente.MODO != modoKey ||
                (RequiereLocalizar(pendiente) && localizaKey == "999")))
                return Conflict(new { ok = false, codigo = "RECONTEO_PENDIENTE", mensaje = MensajeReconteoPendiente });
            if (pendiente != null && !confirmarAsignacion)
                return Conflict(new { ok = false, codigo = "CONFIRMAR_ASIGNACION",
                    mensaje = "El conteo faltante está asignado. Vuelva a validar el artículo y confirme la captura administrativa." });

            if (actual.HasValue)
            {
                if (!EsAdministradorConteoWeb || modoKey is not ("1" or "2"))
                    return Conflict(new { ok = false, codigo = "CONTEO_EXISTENTE",
                        mensaje = "Ya existe un conteo de este artículo en esta localización y etapa. No se puede guardar nuevamente." });
                if (!confirmarReemplazo)
                    return Conflict(new { ok = false, codigo = "CONFIRMAR_REEMPLAZO",
                        mensaje = "Ya existe un conteo. Confirme el reemplazo antes de guardar.",
                        cantidadAnterior = actual.Value.ToString(CultureInfo.InvariantCulture) });
                if (!TryParseCantidad(cantidadAnterior, out var anterior) || anterior != actual.Value)
                    return Conflict(new { ok = false, codigo = "CONTEO_CAMBIO",
                        mensaje = "La cantidad registrada cambió. Vuelva a consultar el artículo y confirme nuevamente." });

                // Reemplazar solo la etapa elegida: conservar autor original,
                // verificación, batch, origen, costo y existencia definitiva.
                if (modoKey == "1") detalle!.CONTEO1 = cantidadFinal;
                else detalle!.CONTEO2 = cantidadFinal;
                await _context.SaveChangesAsync(cancellationToken);
                await AuditarConteoWebAsync(secuencia, modoKey, localizaKey, articulo.CodigoNormalizado,
                    usuario, cantidadFinal, cancellationToken, actual.Value);
                await transaccion.CommitAsync(cancellationToken);
                return Json(new { ok = true, mensaje = "Conteo reemplazado correctamente.",
                    codigoArticulo = articulo.Codigo, descripcion = articulo.Descripcion, medida = articulo.Medida,
                    localiza = localizaKey, lote = LotePredeterminado, origen = detalle.ORIGEN,
                    batch = detalle.BATCH, fechaLote = detalle.FECHALOTE, cantidad = cantidadFinal,
                    conteo1 = detalle.CONTEO1, conteo2 = detalle.CONTEO2, conteo3 = detalle.CONTEO3,
                    esNuevo = false, reemplazado = true });
            }
            if (confirmarReemplazo)
                return Conflict(new { ok = false, codigo = "CONTEO_CAMBIO",
                    mensaje = "El conteo que iba a reemplazar ya no existe. Vuelva a consultar el artículo." });
            if (confirmarAsignacion && pendiente == null)
                return Conflict(new { ok = false, codigo = "CONTEO_CAMBIO",
                    mensaje = "La asignación cambió. Vuelva a consultar el artículo antes de guardar." });

            // En etapas posteriores se conservan los datos registrados en Conteo 1
            // cuando no se envia un nuevo origen o batch.
            const string origenKey = "18";
            var origenResult = await ResolverOrigenAsync(origenKey, cancellationToken);
            if (!origenResult.Ok)
                return BadRequest(new { ok = false, mensaje = origenResult.Mensaje });

            var batchKey = Normalizar(batch);
            if (modoKey != "1" && batchKey.Length == 0)
                batchKey = Normalizar(detalle?.BATCH);
            var batchResult = await ResolverOCrearBatchAsync(batchKey, articulo.Codigo,
                articulo.Descripcion, cancellationToken);
            if (!batchResult.Ok)
                return BadRequest(new { ok = false, mensaje = batchResult.Mensaje });

            var esNuevo = detalle == null;
            if (detalle == null)
            {
                detalle = new INV_DETTOMAFI
                {
                    SECUENCIA = secuencia, COD_LOTE = LotePredeterminado,
                    COD_ARTICULO = articulo.Codigo, LOCALIZA = localizaKey,
                    CAN_EXISTE = 0, COSTO = 0, CONTEO1 = null, CONTEO2 = null,
                    CONTEO3 = null, LOCAL1 = "S", REPLICA1 = "S",
                    ORIGEN = null, BATCH = null, FECHALOTE = null, RESERVA = "N"
                };
                _context.INV_DETTOMAFIs.Add(detalle);
            }

            RegistrarPrimerUsuarioConteo(detalle, usuario, modoKey);

            // Cada conteo se guarda en su propio campo; el conteo 2 nunca
            // sobrescribe el conteo 1, ni la verificacion modifica los anteriores.
            if (modoKey == "1") detalle.CONTEO1 = cantidadFinal;
            else if (modoKey == "2") detalle.CONTEO2 = cantidadFinal;
            else detalle.CONTEO3 = cantidadFinal;

            detalle.ORIGEN = origenResult.Origen;
            detalle.BATCH = batchResult.Batch;
            detalle.FECHALOTE = batchResult.Fecha;
            await AsegurarLocalizacionAsync(toma, localizaKey, cancellationToken);
            if (pendiente != null)
            {
                // La asignación queda completada por el autor real, no por el
                // empleado que la tenía descargada. Su UUID previo ya no podrá
                // sincronizar ni sobrescribir el conteo administrativo.
                var usuarioKey = Normalizar(usuario);
                var participante = await _context.Set<INV_TOMA_USUARIO>().SingleOrDefaultAsync(x =>
                    x.SECUENCIA == secuencia && x.COD_USUARIO.Trim().ToUpper() == usuarioKey, cancellationToken);
                if (participante == null)
                {
                    participante = new INV_TOMA_USUARIO { SECUENCIA = secuencia, COD_USUARIO = usuario, ACTIVO = "N" };
                    _context.Set<INV_TOMA_USUARIO>().Add(participante);
                    await _context.SaveChangesAsync(cancellationToken);
                }
                pendiente.COD_USUARIO = participante.COD_USUARIO;
                pendiente.CANTIDAD = cantidadFinal;
                pendiente.ID_OPERACION = Guid.NewGuid().ToString("D");
                pendiente.FECHA_CONTEO = DateTime.Now;
                if (RequiereLocalizar(pendiente)) pendiente.LOCALIZA_RESULTADO = localizaKey;
            }
            await _context.SaveChangesAsync(cancellationToken);
            await AuditarConteoWebAsync(secuencia, modoKey, localizaKey, articulo.CodigoNormalizado, usuario, cantidadFinal, cancellationToken);
            await transaccion.CommitAsync(cancellationToken);

            decimal? conteoGuardado = modoKey switch
            {
                "1" => detalle.CONTEO1, "2" => detalle.CONTEO2, _ => detalle.CONTEO3
            };
            return Json(new { ok = true, mensaje = pendiente != null ? "Conteo registrado y asignación completada por el administrador." :
                esNuevo ? "Conteo registrado." : "Conteo actualizado.",
                codigoArticulo = articulo.Codigo, descripcion = articulo.Descripcion, medida = articulo.Medida,
                localiza = localizaKey, lote = LotePredeterminado, origen = detalle.ORIGEN,
                desOrigen = origenResult.Descripcion,
                batch = detalle.BATCH, fechaLote = detalle.FECHALOTE,
                cantidad = conteoGuardado, conteo1 = detalle.CONTEO1, conteo2 = detalle.CONTEO2,
                conteo3 = detalle.CONTEO3, esNuevo });
        }
        catch (Exception ex) when (EsBloqueoTemporal(ex))
        {
            _context.ChangeTracker.Clear();
            return StatusCode(503, new { ok = false, mensaje = "La toma o el artículo están ocupados. Reintente; no se confirmó el cambio." });
        }
        catch (Exception ex) when (ex is DbUpdateException or OracleException)
        {
            _context.ChangeTracker.Clear();
            return StatusCode(500, new { ok = false, mensaje = "No fue posible guardar el cambio.", detalle = ex.GetBaseException().Message });
        }

    }

    [HttpGet]
    public async Task<IActionResult> ConsultarConteos(int secuencia, string? modo, string? localiza,
        string? codigo, CancellationToken cancellationToken)
    {

        var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken, permitirReconteo: EsAdministradorConteoWeb);
        if (!validacion.Ok)
            return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
        var toma = validacion.Toma!;
        var tieneReparto = await TieneRepartoAsync(secuencia, cancellationToken);
        var localizaKey = Normalizar(localiza);
        var codigoEntrada = (codigo ?? "").Trim();
         if (localizaKey.Length > 0)
        {
            var valido = await ValidarLocalizacionAsync(toma, localizaKey, cancellationToken);
            if (!valido.Ok)
                return BadRequest(new { ok = false, mensaje = valido.Mensaje });
        }
        string? articuloKey = null;
        if (codigoEntrada.Length > 0)
        {
            var articulo = await ResolverArticuloAsync(Normalizar(toma.COD_CIA), codigoEntrada, cancellationToken);
            if (articulo == null)
                return NotFound(new { ok = false, mensaje = $"El código {codigoEntrada} no corresponde a un artículo existente." });
            articuloKey = articulo.CodigoNormalizado;
        }

        var query = _context.INV_DETTOMAFIs.AsNoTracking().Where(x =>
            x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
            x.LOCALIZA != null &&
            (x.CONTEO1.HasValue || x.CONTEO2.HasValue ||
                (x.LOCALIZA.Trim() != "001" && x.LOCALIZA.Trim() != "999")));
        if (localizaKey.Length > 0)
            query = query.Where(x => x.LOCALIZA != null && x.LOCALIZA.Trim().ToUpper() == localizaKey);
        if (articuloKey != null)
            query = query.Where(x => x.COD_ARTICULO != null && x.COD_ARTICULO.Trim().ToUpper() == articuloKey);
        if (validacion.Modo == "2")
            query = query.Where(x => x.CONTEO1.HasValue && x.CONTEO1.Value >= 0);
        else if (validacion.Modo == "3")
            query = query.Where(x => x.CONTEO2.HasValue && x.CONTEO2.Value >= 0);

        var detallesDb = await query.OrderBy(x => x.LOCALIZA).ThenBy(x => x.COD_ARTICULO)
            .Take(201)
            .Select(x => new { x.LOCALIZA, x.COD_ARTICULO, x.CONTEO1, x.CONTEO2, x.CONTEO3,
                x.ORIGEN, x.BATCH, x.FECHALOTE })
            .ToListAsync(cancellationToken);
        var limitado = detallesDb.Count > 200;
        var detalles = detallesDb.Take(200).ToList();

        var articulos = detalles.Select(x => Normalizar(x.COD_ARTICULO))
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var descripciones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (articulos.Count > 0)
        {
            var db = await _context.INV_ARTICULOs.AsNoTracking()
                .Where(x => x.COD_ARTICULO != null && articulos.Contains(x.COD_ARTICULO.Trim().ToUpper()))
                .Select(x => new { x.COD_ARTICULO, x.DESCRIPCION }).ToListAsync(cancellationToken);
            descripciones = db.GroupBy(x => Normalizar(x.COD_ARTICULO), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => (x.First().DESCRIPCION ?? "").Trim(),
                    StringComparer.OrdinalIgnoreCase);
        }
        var codigosOrigen = detalles.Where(x => x.ORIGEN.HasValue)
            .Select(x => x.ORIGEN!.Value).Distinct().ToList();
        var descripcionesOrigen = new Dictionary<byte, string>();
        if (codigosOrigen.Count > 0)
        {
            var db = await _context.INV_ORIGENs.AsNoTracking()
                .Where(x => x.ORIGEN.HasValue && codigosOrigen.Contains(x.ORIGEN.Value))
                .Select(x => new { x.ORIGEN, x.DESCRIPCION }).ToListAsync(cancellationToken);
            descripcionesOrigen = db.Where(x => x.ORIGEN.HasValue).GroupBy(x => x.ORIGEN!.Value)
                .ToDictionary(x => x.Key, x => (x.First().DESCRIPCION ?? "").Trim());
        }
        var filas = detalles.Select(x =>
        {
            var articulo = (x.COD_ARTICULO ?? "").Trim();
            descripciones.TryGetValue(Normalizar(articulo), out var descripcion);
            var desOrigen = "";
            if (x.ORIGEN.HasValue)
                descripcionesOrigen.TryGetValue(x.ORIGEN.Value, out desOrigen);
            decimal? actual = validacion.Modo switch
            {
                "1" => x.CONTEO1, "2" => x.CONTEO2, "3" => x.CONTEO3, _ => null
            };
            return new { localiza = (x.LOCALIZA ?? "").Trim(), codigoArticulo = articulo,
                descripcion = descripcion ?? "", conteo1 = x.CONTEO1, conteo2 = x.CONTEO2,
                conteo3 = x.CONTEO3, conteoActual = actual, origen = x.ORIGEN,
                desOrigen = desOrigen ?? "", batch = (x.BATCH ?? "").Trim(),
                fechaLote = x.FECHALOTE, puedeEditar = !tieneReparto,
                puedeEliminar = EsAdministradorConteoWeb && !tieneReparto && actual.HasValue };
        }).ToList();
        return Json(new { ok = true, modo = validacion.Modo, cantidad = filas.Count, limitado, filas });
    }

    // Desde la consulta solo modifica ORIGEN/BATCH/FECHALOTE; nunca toca las cantidades.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ActualizarOrigenBatch(int secuencia, string? modo,
        string? localiza, string? codigoArticulo, string? origen, string? batch,
        CancellationToken cancellationToken)
    {

        try
        {
            await using var transaccion = await _context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BloquearTomaAsync(secuencia, cancellationToken))
                return NotFound(new { ok = false, mensaje = "La toma ya no existe." });

            var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken);
            if (!validacion.Ok)
                return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
            var localizaKey = Normalizar(localiza);
            var articuloKey = Normalizar(codigoArticulo);
            var validaLoc = await ValidarLocalizacionAsync(validacion.Toma!, localizaKey, cancellationToken);
            if (!validaLoc.Ok)
                return BadRequest(new { ok = false, mensaje = validaLoc.Mensaje });
            if (articuloKey.Length == 0)
                return BadRequest(new { ok = false, mensaje = "Debe indicar el artículo." });

            await BloquearDetalleAsync(secuencia, localizaKey, articuloKey, cancellationToken);
            var detalle = await _context.INV_DETTOMAFIs.FirstOrDefaultAsync(x =>
                x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null && x.COD_ARTICULO != null &&
                x.LOCALIZA.Trim().ToUpper() == localizaKey &&
                x.COD_ARTICULO.Trim().ToUpper() == articuloKey,
                cancellationToken);
            if (detalle == null)
                return NotFound(new { ok = false, mensaje = "El detalle de la toma ya no existe." });

            const string origenKey = "18";
            var origenResult = await ResolverOrigenAsync(origenKey, cancellationToken);
            if (!origenResult.Ok)
                return BadRequest(new { ok = false, mensaje = origenResult.Mensaje });
            var articuloMaster = await _context.INV_ARTICULOs.AsNoTracking()
                .Where(x => x.COD_ARTICULO != null &&
                    x.COD_ARTICULO.Trim().ToUpper() == articuloKey)
                .Select(x => new { x.COD_ARTICULO, x.DESCRIPCION })
                .FirstOrDefaultAsync(cancellationToken);
            if (articuloMaster == null)
                return NotFound(new { ok = false, mensaje = $"El articulo {articuloKey} no existe en INV_ARTICULO." });

            var batchKey = Normalizar(batch);
            var batchResult = await ResolverOCrearBatchAsync(batchKey, articuloMaster.COD_ARTICULO,
                articuloMaster.DESCRIPCION ?? "", cancellationToken);
            if (!batchResult.Ok)
                return BadRequest(new { ok = false, mensaje = batchResult.Mensaje });

            detalle.ORIGEN = origenResult.Origen;
            detalle.BATCH = batchResult.Batch;
            detalle.FECHALOTE = batchResult.Fecha;
            await _context.SaveChangesAsync(cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
            return Json(new { ok = true, mensaje = "Origen y batch actualizados correctamente.",
                origen = detalle.ORIGEN, desOrigen = origenResult.Descripcion,
                batch = detalle.BATCH, fechaLote = detalle.FECHALOTE });
        }
        catch (Exception ex) when (EsBloqueoTemporal(ex))
        {
            _context.ChangeTracker.Clear();
            return StatusCode(503, new { ok = false, mensaje = "La toma o el artículo están ocupados. Reintente; no se confirmó el cambio." });
        }
        catch (Exception ex) when (ex is DbUpdateException or OracleException)
        {
            _context.ChangeTracker.Clear();
            return StatusCode(500, new { ok = false, mensaje = "No fue posible guardar el cambio.", detalle = ex.GetBaseException().Message });
        }

    }

    [HttpPost]
    [Authorize(Policy = "SoloAdministrador")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EliminarConteo(int secuencia, string? modo,
        string? localiza, string? codigoArticulo, CancellationToken cancellationToken)
    {

        try
        {
            await using var transaccion = await _context.Database.BeginTransactionAsync(cancellationToken);
            if (!await BloquearTomaAsync(secuencia, cancellationToken))
                return NotFound(new { ok = false, mensaje = "La toma ya no existe." });

            var validacion = await ObtenerTomaValidaAsync(secuencia, modo, cancellationToken);
            if (!validacion.Ok)
                return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
            var localizaKey = Normalizar(localiza);
            var articuloKey = Normalizar(codigoArticulo);
            if (localizaKey.Length == 0 || articuloKey.Length == 0)
                return BadRequest(new { ok = false, mensaje = "La localización y el artículo son obligatorios." });
            var validaLoc = await ValidarLocalizacionAsync(validacion.Toma!, localizaKey, cancellationToken);
            if (!validaLoc.Ok)
                return BadRequest(new { ok = false, mensaje = validaLoc.Mensaje });

            await BloquearDetalleAsync(secuencia, localizaKey, articuloKey, cancellationToken);
            var detalle = await _context.INV_DETTOMAFIs.FirstOrDefaultAsync(x =>
                x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.LOCALIZA != null && x.COD_ARTICULO != null &&
                x.LOCALIZA.Trim().ToUpper() == localizaKey &&
                x.COD_ARTICULO.Trim().ToUpper() == articuloKey,
                cancellationToken);
            if (detalle == null)
                return NotFound(new { ok = false, mensaje = "El registro de conteo ya no existe." });
            var modoKey = validacion.Modo!;
            decimal? anterior = modoKey switch
            {
                "1" => detalle.CONTEO1, "2" => detalle.CONTEO2, _ => detalle.CONTEO3
            };
            if (!anterior.HasValue)
                return BadRequest(new { ok = false, mensaje = "El conteo seleccionado ya está vacío." });
            if (modoKey == "1" && (detalle.CONTEO2.HasValue || detalle.CONTEO3.HasValue))
                return BadRequest(new { ok = false, mensaje = "No se puede eliminar Conteo 1 porque el articulo ya tiene Conteo 2 o Verificacion." });
            if (modoKey == "2" && detalle.CONTEO3.HasValue)
                return BadRequest(new { ok = false, mensaje = "No se puede eliminar Conteo 2 porque el articulo ya tiene Verificacion." });
            if (modoKey == "1") detalle.CONTEO1 = null;
            else if (modoKey == "2") detalle.CONTEO2 = null;
            else detalle.CONTEO3 = null;
            await _context.SaveChangesAsync(cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
            return Json(new { ok = true, mensaje = $"Se eliminó el conteo {modoKey} del artículo {articuloKey}.",
                localiza = localizaKey, codigoArticulo = articuloKey, valorAnterior = anterior,
                conteo1 = detalle.CONTEO1, conteo2 = detalle.CONTEO2, conteo3 = detalle.CONTEO3 });
        }
        catch (Exception ex) when (EsBloqueoTemporal(ex))
        {
            _context.ChangeTracker.Clear();
            return StatusCode(503, new { ok = false, mensaje = "La toma o el artículo están ocupados. Reintente; no se confirmó el cambio." });
        }
        catch (Exception ex) when (ex is DbUpdateException or OracleException)
        {
            _context.ChangeTracker.Clear();
            return StatusCode(500, new { ok = false, mensaje = "No fue posible guardar el cambio.", detalle = ex.GetBaseException().Message });
        }

    }

    private async Task<TomaValidacionResult> ObtenerTomaValidaAsync(
        int secuencia, string? modo, CancellationToken ct, bool permitirReconteo = false)
    {
        var modoKey = NormalizarModo(modo);
        if (modoKey == null)
            return TomaValidacionResult.Fallo("Modo de conteo inválido.");
        if (secuencia <= 0)
            return TomaValidacionResult.Fallo("La secuencia no es válida.");
        var codCia = ObtenerCodCia();
        var codSucursal = ObtenerCodSucursal();
        if (codCia.Length == 0 || codSucursal.Length == 0)
            return TomaValidacionResult.Fallo("No se encuentra configurada la compañía o sucursal del usuario.");
        var toma = await _context.INV_TOMAFIs.AsNoTracking().FirstOrDefaultAsync(x =>
            x.SECUENCIA == secuencia && x.COD_CIA != null && x.COD_CIA.Trim() == codCia, ct);
        if (toma == null)
            return TomaValidacionResult.Fallo($"No existe la toma física {secuencia} para la compañía {codCia}.");
        var codBodega = Normalizar(toma.COD_BODEGA);
        if (codBodega.Length == 0)
            return TomaValidacionResult.Fallo("La toma no tiene bodega definida.");
        var bodega = await _context.INV_BODEGAs.AsNoTracking().FirstOrDefaultAsync(x =>
            x.COD_CIA != null && x.COD_BODEGA != null && x.SUCURSAL != null &&
            x.COD_CIA.Trim() == codCia && x.COD_BODEGA.Trim() == codBodega &&
            x.SUCURSAL.Trim() == codSucursal, ct);
        if (bodega == null)
            return TomaValidacionResult.Fallo($"La bodega {codBodega} no pertenece a la sucursal {codSucursal}.");
        var estado = Normalizar(toma.ESTADO);
        var tipo = Normalizar(toma.TIPO);
        if (estado != "L")
            return TomaValidacionResult.Fallo($"La toma {secuencia} no está lista para conteo. Estado actual: {estado}.");
        if (tipo == "D")
            return TomaValidacionResult.Fallo("La toma tipo D (conteo dinámico) no puede modificarse desde esta pantalla.");
        if (modoKey == "2" && tipo != "2" && tipo != "3")
            return TomaValidacionResult.Fallo("Esta toma no admite Conteo 2.");
        if (modoKey == "3")
            return TomaValidacionResult.Fallo("La verificación se carga por Excel en Crear / Aplicar toma física.");
        if (!permitirReconteo && await TieneRepartoAsync(secuencia, ct))
            return TomaValidacionResult.Fallo("Esta toma tiene un reparto de reconteos. Descargue sus diferencias asignadas en la aplicación.");
        return TomaValidacionResult.Exito(toma, bodega, modoKey);
    }

    // Validar solamente el formato: la localización puede no existir todavía.
    private Task<ValidacionSimpleResult> ValidarLocalizacionAsync(
        INV_TOMAFI toma, string localizaKey, CancellationToken ct)
    {
        if (localizaKey.Length == 0)
            return Task.FromResult(ValidacionSimpleResult.Fallo("Debe indicar la localización."));
        if (localizaKey.Length > 15)
            return Task.FromResult(ValidacionSimpleResult.Fallo("La localización no puede superar 15 caracteres."));
        return Task.FromResult(ValidacionSimpleResult.Exito());
    }

    // Se ejecuta únicamente al guardar un conteo válido y dentro de su transacción.
    // Oracle puede detectar una inserción concurrente desde otra toma de la misma bodega.
    // Se acepta el duplicado solamente si la clave solicitada ya existe; nunca se modifica.
    private async Task AsegurarLocalizacionAsync(INV_TOMAFI toma, string localiza, CancellationToken ct)
    {
        var transaccion = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La creación de localización requiere una transacción.");
        await using var comando = (OracleCommand)_context.Database.GetDbConnection().CreateCommand();
        comando.Transaction = (OracleTransaction)transaccion.GetDbTransaction();
        comando.BindByName = true;
        comando.CommandText = @"DECLARE
    v_existe NUMBER;
BEGIN
    INSERT INTO TOMAFIS.INV_LOC
        (COD_CIA, COD_BODEGA, LOCALIZA, DES_LOCALIZA, LOCAL1, REPLICA1)
    SELECT :cia, :bodega, :localiza, :localiza, 'S', 'S'
    FROM DUAL
    WHERE NOT EXISTS (
        SELECT 1 FROM TOMAFIS.INV_LOC
        WHERE TRIM(COD_CIA) = :cia AND TRIM(COD_BODEGA) = :bodega
          AND UPPER(TRIM(LOCALIZA)) = :localiza
    );
EXCEPTION
    WHEN DUP_VAL_ON_INDEX THEN
        SELECT COUNT(*) INTO v_existe FROM TOMAFIS.INV_LOC
        WHERE TRIM(COD_CIA) = :cia AND TRIM(COD_BODEGA) = :bodega
          AND UPPER(TRIM(LOCALIZA)) = :localiza;
        IF v_existe = 0 THEN RAISE; END IF;
END;";
        comando.Parameters.Add("cia", OracleDbType.Varchar2).Value = "001";
        comando.Parameters.Add("bodega", OracleDbType.Varchar2).Value = Normalizar(toma.COD_BODEGA);
        comando.Parameters.Add("localiza", OracleDbType.Varchar2).Value = localiza;
        await comando.ExecuteNonQueryAsync(ct);
    }

    private async Task<ArticuloResuelto?> ResolverArticuloAsync(
        string codCia, string codigoEntrada, CancellationToken ct)
    {
        var key = Normalizar(codigoEntrada);
        if (key.Length == 0) return null;
        var codigoPorBarra = await _context.INV_ARTIC_CODBARs.AsNoTracking()
            .Where(x => x.COD_CIA != null && x.COD_BARRAS != null &&
                x.COD_CIA.Trim() == codCia && x.COD_BARRAS.Trim().ToUpper() == key)
            .Select(x => x.COD_ARTICULO).FirstOrDefaultAsync(ct);
        var articuloKey = string.IsNullOrWhiteSpace(codigoPorBarra) ? key : Normalizar(codigoPorBarra);
        var articulo = await _context.INV_ARTICULOs.AsNoTracking()
            .Where(x => x.COD_ARTICULO != null && x.COD_ARTICULO.Trim().ToUpper() == articuloKey)
            .Select(x => new { x.COD_ARTICULO, x.DESCRIPCION, x.MEDIDA,
                x.REQUIEREBATCH, x.TIPOINVENTARIO, x.MULTIPLOCAJA }).FirstOrDefaultAsync(ct);
        if (articulo == null) return null;
        var codigo = (articulo.COD_ARTICULO ?? "").Trim();
        return new ArticuloResuelto { Codigo = codigo, CodigoNormalizado = Normalizar(codigo),
            Descripcion = (articulo.DESCRIPCION ?? "").Trim(),
            Medida = (articulo.MEDIDA ?? "").Trim(), MultiploCaja = articulo.MULTIPLOCAJA };
    }

    private async Task<OrigenResult> ResolverOrigenAsync(string? origen, CancellationToken ct)
    {
        var key = (origen ?? "").Trim();
        if (key.Length == 0) return new OrigenResult(true, "", null, "");
        if (!byte.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numero))
            return new OrigenResult(false, "El origen no es válido.", null, "");
        var registro = await _context.INV_ORIGENs.AsNoTracking()
            .Where(x => x.ORIGEN.HasValue && x.ORIGEN.Value == numero)
            .Select(x => new { x.ORIGEN, x.DESCRIPCION }).FirstOrDefaultAsync(ct);
        if (registro == null)
            return new OrigenResult(false, $"El origen {key} no existe.", null, "");
        return new OrigenResult(true, "", registro.ORIGEN, (registro.DESCRIPCION ?? "").Trim());
    }

    // PRDBATCH no tiene una clave única en el modelo y puede contener varias
    // filas históricas. La fila del maestro serializa el alta por artículo
    // entre todas las instancias IIS y todas las tomas, sin cambiar históricos.
    // El alta y el detalle se confirman o revierten en la misma transacción.
    private async Task<BatchResult> ResolverOCrearBatchAsync(
        string batch, string codigoArticulo, string descripcion, CancellationToken ct)
    {
        if (batch.Length == 0)
            return new BatchResult(true, "", null, null);
        if (batch.Length > 30)
            return new BatchResult(false, "El batch no puede superar 30 caracteres.", null, null);
        var tx = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("El registro de batch requiere una transacción.");
        var conexion = _context.Database.GetDbConnection();
        async Task<BatchResult?> BuscarAsync()
        {
            await using var consulta = (OracleCommand)conexion.CreateCommand();
            consulta.BindByName = true;
            consulta.Transaction = (OracleTransaction)tx.GetDbTransaction();
            consulta.CommandText = @"SELECT BATCH, FECHA FROM (
    SELECT TRIM(BATCH) BATCH, FECHA FROM TOMAFIS.PRDBATCH
    WHERE UPPER(TRIM(BATCH)) = :batch AND UPPER(TRIM(ARTICULO)) = :articulo
    ORDER BY FECHA DESC NULLS LAST, BATCH
) WHERE ROWNUM = 1";
            consulta.Parameters.Add("batch", OracleDbType.Varchar2).Value = batch;
            consulta.Parameters.Add("articulo", OracleDbType.Varchar2).Value = Normalizar(codigoArticulo);
            await using var lector = await consulta.ExecuteReaderAsync(ct);
            return await lector.ReadAsync(ct)
                ? new BatchResult(true, "", lector.GetString(0).Trim(),
                    lector.IsDBNull(1) ? null : lector.GetDateTime(1))
                : null;
        }

        var existente = await BuscarAsync();
        if (existente != null) return existente;

        // Un segundo dispositivo puede haber creado el mismo batch mientras
        // esperábamos. Releer DESPUÉS de obtener el bloqueo.
        await using (var bloqueo = (OracleCommand)conexion.CreateCommand())
        {
            bloqueo.BindByName = true;
            bloqueo.Transaction = (OracleTransaction)tx.GetDbTransaction();
            bloqueo.CommandText = @"SELECT COD_ARTICULO FROM TOMAFIS.INV_ARTICULO
WHERE UPPER(TRIM(COD_ARTICULO)) = :articulo FOR UPDATE WAIT 20";
            bloqueo.Parameters.Add("articulo", OracleDbType.Varchar2).Value = Normalizar(codigoArticulo);
            if (await bloqueo.ExecuteScalarAsync(ct) is null or DBNull)
                return new BatchResult(false, "El artículo ya no existe.", null, null);
        }
        existente = await BuscarAsync();
        if (existente != null) return existente;

        // No inventar fecha de fabricación, peso, cantidad ni costos.
        // Los datos no conocidos se dejan con los valores por defecto de Oracle.
        await using (var alta = (OracleCommand)conexion.CreateCommand())
        {
            alta.BindByName = true;
            alta.Transaction = (OracleTransaction)tx.GetDbTransaction();
            alta.CommandText = @"INSERT INTO TOMAFIS.PRDBATCH (BATCH, ARTICULO, DESCRIPCION)
VALUES (:batch, :articulo, :descripcion)";
            alta.Parameters.Add("batch", OracleDbType.Varchar2).Value = batch;
            alta.Parameters.Add("articulo", OracleDbType.Varchar2).Value = codigoArticulo;
            alta.Parameters.Add("descripcion", OracleDbType.Varchar2).Value =
                string.IsNullOrWhiteSpace(descripcion) ? (object)DBNull.Value : descripcion;
            try { await alta.ExecuteNonQueryAsync(ct); }
            catch (OracleException ex) when (ex.Number == 1)
            {
                var concurrente = await BuscarAsync();
                if (concurrente != null) return concurrente;
                throw;
            }
        }
        return await BuscarAsync()
            ?? throw new InvalidOperationException("No se pudo confirmar el batch creado.");
    }

    // El encabezado también protege la creación de detalles inexistentes.
    // Todas las escrituras de conteo (web y sincronización) usan el mismo orden.
    private async Task<bool> BloquearTomaAsync(int secuencia, CancellationToken ct)
    {
        var tx = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Se requiere una transacción de conteo.");
        await using var cmd = (OracleCommand)_context.Database.GetDbConnection().CreateCommand();
        cmd.BindByName = true;
        cmd.Transaction = (OracleTransaction)tx.GetDbTransaction();
        cmd.CommandText = @"SELECT SECUENCIA FROM TOMAFIS.INV_TOMAFIS
WHERE SECUENCIA = :secuencia AND TRIM(COD_CIA) = :cia FOR UPDATE WAIT 20";
        cmd.Parameters.Add("secuencia", OracleDbType.Int32).Value = secuencia;
        cmd.Parameters.Add("cia", OracleDbType.Varchar2).Value = ObtenerCodCia();
        return await cmd.ExecuteScalarAsync(ct) is not (null or DBNull);
    }

    private async Task BloquearDetalleAsync(int secuencia, string localiza, string articulo, CancellationToken ct)
    {
        var tx = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Se requiere una transacción de conteo.");
        await using var cmd = (OracleCommand)_context.Database.GetDbConnection().CreateCommand();
        cmd.BindByName = true;
        cmd.Transaction = (OracleTransaction)tx.GetDbTransaction();
        cmd.CommandText = @"SELECT COD_ARTICULO FROM TOMAFIS.INV_DETTOMAFIS
WHERE SECUENCIA = :secuencia AND COD_LOTE = :lote
  AND UPPER(TRIM(LOCALIZA)) = :localiza
  AND UPPER(TRIM(COD_ARTICULO)) = :articulo FOR UPDATE WAIT 20";
        cmd.Parameters.Add("secuencia", OracleDbType.Int32).Value = secuencia;
        cmd.Parameters.Add("lote", OracleDbType.Varchar2).Value = LotePredeterminado;
        cmd.Parameters.Add("localiza", OracleDbType.Varchar2).Value = localiza;
        cmd.Parameters.Add("articulo", OracleDbType.Varchar2).Value = articulo;
        await cmd.ExecuteScalarAsync(ct);
    }

    private static bool EsBloqueoTemporal(Exception ex) =>
        ex.GetBaseException() is OracleException oracle && oracle.Number is 54 or 60 or 30006;

    private CodigoInterpretadoResult InterpretarCodigoEscaneado(string? codigo)
    {
        var entrada = (codigo ?? "").Trim();
        if (entrada.Length == 0)
            return CodigoInterpretadoResult.Fallo("Debe escanear o digitar el artículo.");
        var delimitador = _configuration["TomaFisica:DELIMITADOR"]?.Trim();
        if (string.IsNullOrWhiteSpace(delimitador)) delimitador = "%";
        var posicion = entrada.IndexOf(delimitador, StringComparison.Ordinal);
        if (posicion > 0)
        {
            var articulo = entrada[..posicion].Trim();
            var cantidadTexto = entrada[(posicion + delimitador.Length)..].Trim();
            if (!TryParseCantidad(cantidadTexto, out var cantidad))
                return CodigoInterpretadoResult.Fallo($"La cantidad incluida en el código ({cantidadTexto}) no es válida.");
            if (cantidad < 0)
                return CodigoInterpretadoResult.Fallo("La cantidad incluida en el código no puede ser negativa.");
            return CodigoInterpretadoResult.Exito(articulo, cantidad);
        }
        return CodigoInterpretadoResult.Exito(entrada, null);
    }

    // Se llama antes de asignar la cantidad, dentro de la transacción bloqueada.
    // Nunca atribuir un conteo histórico sin autor conocido a un usuario posterior.
    // Una fila creada por Excel puede recibir su primer autor al contarla físicamente.
    private static void RegistrarPrimerUsuarioConteo(INV_DETTOMAFI detalle, string usuario, string modo)
    {
        if (modo is not ("1" or "2")) return;
        if (string.IsNullOrWhiteSpace(detalle.COD_USUARIO) &&
            !detalle.CONTEO1.HasValue && !detalle.CONTEO2.HasValue)
            detalle.COD_USUARIO = usuario;
    }

    private string ObtenerCodCia() => "001";
    private string ObtenerCodSucursal() => User.FindFirst("CodSucursal")?.Value?.Trim()
        ?? _configuration["TomaFisica:COD_SUCURSAL"]?.Trim() ?? "";
    private static string? NormalizarModo(string? modo) => Normalizar(modo) is "1" or "2" or "3"
        ? Normalizar(modo) : null;
    private static string Normalizar(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private static bool TryCalcularCantidadWeb(string? cajas, string? sueltas, decimal multiplo, out decimal total)
    {
        total = 0;
        if (string.IsNullOrWhiteSpace(cajas) && string.IsNullOrWhiteSpace(sueltas)) return false;
        decimal c = 0, u = 0;
        if (!string.IsNullOrWhiteSpace(cajas) && !TryParseCantidad(cajas, out c)) return false;
        if (!string.IsNullOrWhiteSpace(sueltas) && !TryParseCantidad(sueltas, out u)) return false;
        if (c > 0 && multiplo <= 0) return false;
        try
        {
            total = decimal.Round(c * multiplo + u, 4, MidpointRounding.AwayFromZero);
            return total >= 0 && total < 10000000000m;
        }
        catch (OverflowException) { return false; }
    }

    private static bool TryParseCantidad(string? valor, out decimal cantidad)
    {
        cantidad = 0;
        var texto = (valor ?? "").Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(texto, @"^[0-9]{1,10}([.,][0-9]{1,4})?$"))
            return false;
        return decimal.TryParse(texto.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out cantidad);
    }

    private sealed class TomaValidacionResult
    {
        public bool Ok { get; private init; }
        public string Mensaje { get; private init; } = "";
        public INV_TOMAFI? Toma { get; private init; }
        public INV_BODEGA? Bodega { get; private init; }
        public string? Modo { get; private init; }
        public static TomaValidacionResult Fallo(string m) => new() { Ok = false, Mensaje = m };
        public static TomaValidacionResult Exito(INV_TOMAFI t, INV_BODEGA b, string m) =>
            new() { Ok = true, Toma = t, Bodega = b, Modo = m };
    }
    private sealed class ValidacionSimpleResult
    {
        public bool Ok { get; private init; }
        public string Mensaje { get; private init; } = "";
        public static ValidacionSimpleResult Fallo(string m) => new() { Mensaje = m };
        public static ValidacionSimpleResult Exito() => new() { Ok = true };
    }
    private sealed class CodigoInterpretadoResult
    {
        public bool Ok { get; private init; }
        public string Mensaje { get; private init; } = "";
        public string? Codigo { get; private init; }
        public decimal? Cantidad { get; private init; }
        public static CodigoInterpretadoResult Fallo(string m) => new() { Mensaje = m };
        public static CodigoInterpretadoResult Exito(string c, decimal? v) =>
            new() { Ok = true, Codigo = c, Cantidad = v };
    }
    private sealed class ArticuloResuelto
    {
        public string Codigo { get; init; } = "";
        public string CodigoNormalizado { get; init; } = "";
        public string Descripcion { get; init; } = "";
        public string Medida { get; init; } = "";
        public decimal MultiploCaja { get; init; }
    }
    private sealed record OrigenResult(bool Ok, string Mensaje, byte? Origen, string Descripcion);
    private sealed record BatchResult(bool Ok, string Mensaje, string? Batch, DateTime? Fecha);
}

