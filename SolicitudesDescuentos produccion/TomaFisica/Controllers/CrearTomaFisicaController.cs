using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.Data;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

[Authorize(Policy = "SoloAdministrador")]
public partial class CrearTomaFisicaController : Controller
{
    private const string CodCiaFijo = "001";
    private const string EstadoNuevaToma = "L";
    private const string LotePredeterminado = "001";

    private readonly TomaFisDbContext _context;
    private readonly IConfiguration _configuration;

    public CrearTomaFisicaController(
        TomaFisDbContext context,
        IConfiguration configuration)
    {
        _context = context;
        _configuration = configuration;
    }

    [HttpGet]
    public IActionResult Index()
    {
        return View();
    }

    private IQueryable<INV_TOMAFI> TomasActivasBodega() =>
        _context.INV_TOMAFIs.AsNoTracking().Where(x =>
            x.COD_CIA != null && x.COD_CIA.Trim() == CodCiaFijo &&
            x.COD_BODEGA != null && x.ESTADO != null &&
            (x.ESTADO.Trim().ToUpper() == "P" || x.ESTADO.Trim().ToUpper() == "L"));

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DatosIniciales(
        CancellationToken cancellationToken)
    {
        var codSucursal = ObtenerCodSucursal();

        if (string.IsNullOrWhiteSpace(codSucursal))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "No se encuentra configurada la sucursal del usuario."
            });
        }

        var bodegas = await ObtenerBodegasSucursalAsync(
            codSucursal,
            cancellationToken);

        var activas = await TomasActivasBodega()
            .Select(x => new { x.COD_BODEGA, x.SECUENCIA, x.ESTADO })
            .ToListAsync(cancellationToken);
        var porBodega = activas.GroupBy(x => Normalizar(x.COD_BODEGA))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.SECUENCIA).First());

        var siguienteSecuencia =
            await ObtenerSiguienteSecuenciaAsync(cancellationToken);

        return Json(new
        {
            ok = true,
            codCia = CodCiaFijo,
            codSucursal,
            usuario = ObtenerUsuario(),
            estado = EstadoNuevaToma,
            estadoDescripcion = "Listo para toma",
            siguienteSecuencia,
            bodegas = bodegas.Select(x =>
            {
                porBodega.TryGetValue(Normalizar(x.COD_BODEGA), out var activa);
                return new
                {
                    codigo = (x.COD_BODEGA ?? "").Trim(),
                    descripcion = (x.DES_BODEGA ?? "").Trim(),
                    tomaActiva = activa?.SECUENCIA,
                    estadoTomaActiva = activa?.ESTADO
                };
            })
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Crear(
        string? codBodega,
        string? tipo,
        string? observacion,
        CancellationToken cancellationToken)
    {
        var codSucursal = ObtenerCodSucursal();
        var bodegaKey = Normalizar(codBodega);
        var tipoKey = Normalizar(tipo);
        var observacionLimpia = (observacion ?? "").Trim();

        if (string.IsNullOrWhiteSpace(codSucursal))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "No se encuentra configurada la sucursal del usuario."
            });
        }

        if (string.IsNullOrWhiteSpace(bodegaKey))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "Seleccione una bodega."
            });
        }

        if (tipoKey is not ("1" or "2" or "3" or "4"))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "El tipo de toma debe ser 1, 2, 3 o 4."
            });
        }

        if (observacionLimpia.Length > 100)
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "La observación no puede superar 100 caracteres."
            });
        }

        var bodegaExiste = await _context.INV_BODEGAs
            .AsNoTracking()
            .AnyAsync(x =>
                x.COD_CIA != null &&
                x.COD_BODEGA != null &&
                x.SUCURSAL != null &&
                x.COD_CIA.Trim() == CodCiaFijo &&
                x.COD_BODEGA.Trim() == bodegaKey &&
                x.SUCURSAL.Trim() == codSucursal,
                cancellationToken);

        if (!bodegaExiste)
        {
            return BadRequest(new
            {
                ok = false,
                mensaje =
                    $"La bodega {bodegaKey} no pertenece a la compañía {CodCiaFijo} y sucursal {codSucursal}."
            });
        }

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        try
        {
            // Serializar las altas (incluida la asignación MAX+1) y evitar
            // carreras entre la comprobación y la inserción. NOWAIT evita
            // mantener una petición esperando si otra transacción usa la tabla.
            await _context.Database.ExecuteSqlRawAsync(
                "LOCK TABLE TOMAFIS.INV_TOMAFIS IN SHARE ROW EXCLUSIVE MODE NOWAIT", cancellationToken);

            var activa = await TomasActivasBodega()
                .Where(x => x.COD_BODEGA.Trim().ToUpper() == bodegaKey)
                .OrderByDescending(x => x.SECUENCIA)
                .Select(x => new { x.SECUENCIA, x.ESTADO })
                .FirstOrDefaultAsync(cancellationToken);
            if (activa != null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Conflict(new
                {
                    ok = false,
                    codigo = "BODEGA_TOMA_ACTIVA",
                    tomaActiva = activa.SECUENCIA,
                    estadoTomaActiva = activa.ESTADO,
                    mensaje = $"La bodega {bodegaKey} ya tiene la toma {activa.SECUENCIA} en estado {Normalizar(activa.ESTADO)}. Debe aplicarla antes de crear otra."
                });
            }

            var nuevaSecuencia =
                await ObtenerSiguienteSecuenciaAsync(cancellationToken);

            var usuario = ObtenerUsuario();

            if (usuario.Length > 30)
                usuario = usuario[..30];

            var nuevaToma = new INV_TOMAFI
            {
                SECUENCIA = nuevaSecuencia,
                COD_CIA = CodCiaFijo,
                COD_BODEGA = bodegaKey,
                OBSERVACION = string.IsNullOrWhiteSpace(observacionLimpia)
                    ? null
                    : observacionLimpia,
                FEC_MOVTO = DateTime.Now,
                FEC_APLICA = null,

                /*
                 * Esta pantalla web crea directamente en L porque el proceso
                 * de preparación original (P -> L) depende de tablas/procesos
                 * que no están incluidos en este proyecto.
                 */
                ESTADO = EstadoNuevaToma,

                // 1 = un conteo
                // 2 = dos conteos
                // 3 = dos conteos + verificación Excel
                // 4 = Conteo 1 + verificación Excel (sin Conteo 2)
                TIPO = tipoKey,

                USUARIO = usuario,
                LOCAL1 = "S",
                REPLICA1 = "S"
            };

            _context.INV_TOMAFIs.Add(nuevaToma);

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Json(new
            {
                ok = true,
                mensaje = $"Toma física {nuevaSecuencia} creada correctamente.",
                secuencia = nuevaSecuencia,
                codCia = CodCiaFijo,
                codBodega = bodegaKey,
                tipo = tipoKey,
                estado = EstadoNuevaToma,
                estadoDescripcion = "Listo para toma",
                usuario,
                fechaMovimiento = nuevaToma.FEC_MOVTO.ToString("dd/MM/yyyy HH:mm"),
                siguienteSecuencia = nuevaSecuencia + 1
            });
        }
        catch (OracleException ex) when (ex.Number == 54)
        {
            await transaction.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();
            return Conflict(new { ok = false, codigo = "TOMA_OCUPADA",
                mensaje = "Otra operación está modificando las tomas físicas. Actualice las bodegas y vuelva a intentar." });
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();

            return StatusCode(500, new
            {
                ok = false,
                mensaje = "No fue posible crear la toma física.",
                detalle = ex.GetBaseException().Message
            });
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();

            return StatusCode(500, new
            {
                ok = false,
                mensaje = "Ocurrió un error al crear la toma física.",
                detalle = ex.Message
            });
        }
    }

    /*
     * Consulta de encabezados de INV_TOMAFIS desde la misma pantalla de
     * creación. Solo muestra tomas pertenecientes a las bodegas de la
     * sucursal del usuario.
     */
    [HttpGet]
    public async Task<IActionResult> ListarTomasConsulta(
        string? secuencia,
        string? estado,
        string? codBodega,
        CancellationToken cancellationToken)
    {
        var codSucursal = ObtenerCodSucursal();

        if (string.IsNullOrWhiteSpace(codSucursal))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "No se encuentra configurada la sucursal del usuario."
            });
        }

        int? secuenciaFiltro = null;

        if (!string.IsNullOrWhiteSpace(secuencia))
        {
            if (!int.TryParse(secuencia.Trim(), out var secuenciaNumero) ||
                secuenciaNumero <= 0)
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje = "La secuencia indicada no es válida."
                });
            }

            secuenciaFiltro = secuenciaNumero;
        }

        var estadoKey = Normalizar(estado);

        if (!string.IsNullOrWhiteSpace(estadoKey) &&
            estadoKey is not ("P" or "L" or "A"))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = "El estado debe ser P, L, A o Todos."
            });
        }

        var bodegaKey = Normalizar(codBodega);
        var bodegas = await ObtenerBodegasSucursalAsync(
            codSucursal,
            cancellationToken);

        var codigosBodega = bodegas
            .Select(x => (x.COD_BODEGA ?? "").Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(bodegaKey) &&
            !codigosBodega.Contains(bodegaKey, StringComparer.OrdinalIgnoreCase))
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = $"La bodega {bodegaKey} no pertenece a la sucursal {codSucursal}."
            });
        }

        if (codigosBodega.Count == 0)
        {
            return Json(new
            {
                ok = true,
                tomas = Array.Empty<object>()
            });
        }

        var query = _context.INV_TOMAFIs
            .AsNoTracking()
            .Where(x =>
                x.COD_CIA != null &&
                x.COD_BODEGA != null &&
                x.COD_CIA.Trim() == CodCiaFijo &&
                codigosBodega.Contains(x.COD_BODEGA.Trim()));

        if (secuenciaFiltro.HasValue)
            query = query.Where(x => x.SECUENCIA == secuenciaFiltro.Value);

        if (!string.IsNullOrWhiteSpace(estadoKey))
        {
            query = query.Where(x =>
                x.ESTADO != null &&
                x.ESTADO.Trim().ToUpper() == estadoKey);
        }

        if (!string.IsNullOrWhiteSpace(bodegaKey))
        {
            query = query.Where(x =>
                x.COD_BODEGA != null &&
                x.COD_BODEGA.Trim().ToUpper() == bodegaKey);
        }

        var tomasDb = await query
            .OrderByDescending(x => x.SECUENCIA)
            .Take(100)
            .Select(x => new
            {
                x.SECUENCIA,
                x.COD_BODEGA,
                x.FEC_MOVTO,
                x.FEC_APLICA,
                x.ESTADO,
                x.TIPO,
                x.OBSERVACION,
                x.USUARIO
            })
            .ToListAsync(cancellationToken);

        var descripcionesBodega = bodegas
            .GroupBy(
                x => (x.COD_BODEGA ?? "").Trim(),
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                x => x.Key,
                x => (x.First().DES_BODEGA ?? "").Trim(),
                StringComparer.OrdinalIgnoreCase);

        var tomas = tomasDb.Select(x =>
        {
            var bodega = (x.COD_BODEGA ?? "").Trim();
            descripcionesBodega.TryGetValue(bodega, out var descripcionBodega);

            return new
            {
                secuencia = x.SECUENCIA,
                codBodega = bodega,
                desBodega = descripcionBodega ?? "",
                fechaMovimiento = x.FEC_MOVTO,
                fechaAplica = x.FEC_APLICA,
                estado = Normalizar(x.ESTADO),
                estadoDescripcion = DescribirEstado(x.ESTADO),
                tipo = Normalizar(x.TIPO),
                tipoDescripcion = DescribirTipo(x.TIPO),
                observacion = (x.OBSERVACION ?? "").Trim(),
                usuario = (x.USUARIO ?? "").Trim()
            };
        });

        return Json(new
        {
            ok = true,
            tomas
        });
    }

    [HttpGet]
    public async Task<IActionResult> CargarTomaConsulta(
        int secuencia,
        CancellationToken cancellationToken)
    {
        var validacion = await ObtenerTomaAccesibleAsync(
            secuencia,
            tracking: false,
            cancellationToken);

        if (!validacion.Ok)
        {
            return BadRequest(new
            {
                ok = false,
                mensaje = validacion.Mensaje
            });
        }

        var toma = validacion.Toma!;
        var bodega = validacion.Bodega!;
        var resumen = await ObtenerResumenConteosAsync(
            toma,
            cancellationToken);

        return Json(new
        {
            ok = true,
            toma = CrearRespuestaConsulta(toma, bodega, resumen)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AplicarToma(
        int secuencia,
        string? seleccionesExcel,
        CancellationToken cancellationToken)
    {
        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        try
        {
            if (!await BloquearEncabezadoExcelAsync(secuencia, cancellationToken))
                return BadRequest(new { ok = false, mensaje = "No existe la toma." });
            var validacion = await ObtenerTomaAccesibleAsync(
                secuencia,
                tracking: true,
                cancellationToken);

            if (!validacion.Ok)
            {
                await transaction.RollbackAsync(cancellationToken);

                return BadRequest(new
                {
                    ok = false,
                    mensaje = validacion.Mensaje
                });
            }

            var toma = validacion.Toma!;
            var bodega = validacion.Bodega!;
            var estado = Normalizar(toma.ESTADO);

            if (estado == "A")
            {
                await transaction.RollbackAsync(cancellationToken);

                return BadRequest(new
                {
                    ok = false,
                    mensaje = $"La toma {secuencia} ya se encuentra aplicada."
                });
            }

            if (estado != "L")
            {
                await transaction.RollbackAsync(cancellationToken);

                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        $"La toma {secuencia} no está lista para aplicar. Estado actual: {estado}."
                });
            }

            var resumen = await ObtenerResumenConteosAsync(
                toma,
                cancellationToken);

            if (!resumen.TipoSoportado)
            {
                await transaction.RollbackAsync(cancellationToken);

                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        $"El tipo de toma {Normalizar(toma.TIPO)} no se puede aplicar desde esta pantalla."
                });
            }

            if (resumen.TotalDetalles == 0)
            {
                await transaction.RollbackAsync(cancellationToken);

                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "La toma no tiene registros de conteo. Debe existir al menos un detalle antes de aplicarla."
                });
            }

            var tipo = Normalizar(toma.TIPO);
            if (!resumen.Conteo1Completo ||
                ((tipo is "2" or "3") && !resumen.Conteo2Completo) ||
                (RequiereVerificacionExcel(tipo) && !resumen.VerificacionCargada))
            {
                await transaction.RollbackAsync(cancellationToken);
                return BadRequest(new { ok = false, mensaje = "Complete los conteos físicos requeridos y, cuando corresponda, cargue el Excel antes de aplicar." });
            }

            if (await _context.Set<INV_TOMA_DIF_ASIG>().AnyAsync(x =>
                x.SECUENCIA == secuencia && x.FECHA_CONTEO == null, cancellationToken))
                return Conflict(new { ok = false, mensaje = "Todavía hay reconteos asignados pendientes de sincronizar." });

            var errorSeleccion = await ConfirmarSeleccionesExcelAsync(toma, seleccionesExcel, cancellationToken);
            if (errorSeleccion != null)
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return Conflict(new { ok = false, mensaje = errorSeleccion });
            }

            // CAN_EXISTE y el cambio de estado se guardan en la misma transacción.
            // CONTEO1/2/3 nunca se modifican en esta operación.
            toma.ESTADO = "A";
            toma.FEC_APLICA = DateTime.Now;

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Json(new
            {
                ok = true,
                mensaje =
                    $"Toma física {secuencia} aplicada correctamente. " +
                    $"{resumen.PasosCompletados}/{resumen.PasosRequeridos} conteos requeridos completados.",
                toma = CrearRespuestaConsulta(toma, bodega, resumen)
            });
        }
        catch (DbUpdateException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();

            return StatusCode(500, new
            {
                ok = false,
                mensaje = "No fue posible aplicar la toma física.",
                detalle = ex.GetBaseException().Message
            });
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();

            return StatusCode(500, new
            {
                ok = false,
                mensaje = "Ocurrió un error al aplicar la toma física.",
                detalle = ex.Message
            });
        }
    }

    private async Task<List<INV_BODEGA>> ObtenerBodegasSucursalAsync(
        string codSucursal,
        CancellationToken cancellationToken)
    {
        return await _context.INV_BODEGAs
            .AsNoTracking()
            .Where(x =>
                x.COD_CIA != null &&
                x.COD_BODEGA != null &&
                x.SUCURSAL != null &&
                x.COD_CIA.Trim() == CodCiaFijo &&
                x.SUCURSAL.Trim() == codSucursal)
            .OrderBy(x => x.COD_BODEGA)
            .ToListAsync(cancellationToken);
    }

    private async Task<TomaAccesibleResult> ObtenerTomaAccesibleAsync(
        int secuencia,
        bool tracking,
        CancellationToken cancellationToken)
    {
        if (secuencia <= 0)
        {
            return TomaAccesibleResult.Fallo(
                "La secuencia indicada no es válida.");
        }

        var codSucursal = ObtenerCodSucursal();

        if (string.IsNullOrWhiteSpace(codSucursal))
        {
            return TomaAccesibleResult.Fallo(
                "No se encuentra configurada la sucursal del usuario.");
        }

        IQueryable<INV_TOMAFI> query = _context.INV_TOMAFIs;

        if (!tracking)
            query = query.AsNoTracking();

        var toma = await query
            .FirstOrDefaultAsync(x =>
                x.SECUENCIA == secuencia &&
                x.COD_CIA != null &&
                x.COD_CIA.Trim() == CodCiaFijo,
                cancellationToken);

        if (toma == null)
        {
            return TomaAccesibleResult.Fallo(
                $"No existe la toma física {secuencia} para la compañía {CodCiaFijo}.");
        }

        var codBodega = (toma.COD_BODEGA ?? "").Trim();

        if (string.IsNullOrWhiteSpace(codBodega))
        {
            return TomaAccesibleResult.Fallo(
                "La toma física no tiene una bodega definida.");
        }

        var bodega = await _context.INV_BODEGAs
            .AsNoTracking()
            .FirstOrDefaultAsync(x =>
                x.COD_CIA != null &&
                x.COD_BODEGA != null &&
                x.SUCURSAL != null &&
                x.COD_CIA.Trim() == CodCiaFijo &&
                x.COD_BODEGA.Trim() == codBodega &&
                x.SUCURSAL.Trim() == codSucursal,
                cancellationToken);

        if (bodega == null)
        {
            return TomaAccesibleResult.Fallo(
                $"La bodega {codBodega} no pertenece a la sucursal {codSucursal}.");
        }

        return TomaAccesibleResult.Exito(toma, bodega);
    }

    private async Task<ResumenConteos> ObtenerResumenConteosAsync(
        INV_TOMAFI toma,
        CancellationToken cancellationToken)
    {
        var tipo = Normalizar(toma.TIPO);
        var usaExcel = RequiereVerificacionExcel(tipo);
        var todos = await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.COD_LOTE == LotePredeterminado)
            .Select(x => new { x.COD_ARTICULO, x.LOCALIZA, x.CONTEO1, x.CONTEO2, x.CONTEO3 })
            .ToListAsync(cancellationToken);
        var detalles = todos.Where(x => EsFilaFisica(x.LOCALIZA, x.CONTEO1, x.CONTEO2)).ToList();
        var total = detalles.Count;
        var completos1 = detalles.Count(x => x.CONTEO1 >= 0);
        var completos2 = detalles.Count(x => x.CONTEO2 >= 0);
        var articulos = detalles.Select(x => Normalizar(x.COD_ARTICULO)).Distinct().ToHashSet();
        var verificados = todos.Where(x => x.CONTEO3 >= 0)
            .Select(x => Normalizar(x.COD_ARTICULO)).ToHashSet();
        var completos3 = articulos.Count(x => verificados.Contains(x));
        var conteo1Completo = total > 0 && completos1 == total;
        var conteo2Completo = total > 0 && completos2 == total;
        // La etapa Excel está cargada aunque falten artículos: esas ausencias
        // se revisan explícitamente antes de aplicar, sin inventar CONTEO3.
        var conteo3Completo = usaExcel && verificados.Count > 0;
        var tipoSoportado = tipo is "P" or "1" or "2" or "3" or "4";
        var pasosRequeridos = tipo switch { "P" or "1" => 1, "2" or "4" => 2, "3" => 3, _ => 0 };
        var pasosCompletados = (conteo1Completo ? 1 : 0)
            + ((tipo is "2" or "3") && conteo2Completo ? 1 : 0)
            + (usaExcel && conteo3Completo ? 1 : 0);
        var conteoRequerido = tipo switch { "P" or "1" => "Conteo 1", "2" => "Conteo 2", "3" or "4" => "Verificación Excel", _ => "conteo requerido" };

        return new ResumenConteos
        {
            TotalDetalles = total,
            TotalArticulos = articulos.Count,
            VerificacionCargada = usaExcel && verificados.Count > 0,
            Conteo1Completos = completos1,
            Conteo2Completos = completos2,
            Conteo3Completos = completos3,
            Conteo1Completo = conteo1Completo,
            Conteo2Completo = conteo2Completo,
            Conteo3Completo = conteo3Completo,
            PasosRequeridos = pasosRequeridos,
            PasosCompletados = pasosCompletados,
            CompletosRequeridos = pasosCompletados,
            PendientesRequeridos =
                Math.Max(0, pasosRequeridos - pasosCompletados),
            ConteoRequerido = conteoRequerido,
            TipoSoportado = tipoSoportado
        };
    }

    private static object CrearRespuestaConsulta(
        INV_TOMAFI toma,
        INV_BODEGA bodega,
        ResumenConteos resumen)
    {
        var estado = Normalizar(toma.ESTADO);
        var puedeAplicar =
            estado == "L" &&
            resumen.TipoSoportado &&
            resumen.TotalDetalles > 0 &&
            resumen.PendientesRequeridos == 0;

        string motivoAplicacion;

        if (estado == "A")
            motivoAplicacion = "La toma ya fue aplicada.";
        else if (estado == "P")
            motivoAplicacion = "La toma está pendiente y todavía no está lista para conteo/aplicación.";
        else if (estado != "L")
            motivoAplicacion = $"El estado {estado} no permite aplicar la toma.";
        else if (!resumen.TipoSoportado)
            motivoAplicacion = $"El tipo {Normalizar(toma.TIPO)} no se puede aplicar desde esta pantalla.";
        else if (resumen.TotalDetalles == 0)
            motivoAplicacion = "La toma todavía no tiene detalles de conteo.";
        else if (resumen.PendientesRequeridos > 0)
            motivoAplicacion =
                $"Avance requerido: {resumen.PasosCompletados}/{resumen.PasosRequeridos} conteos completos. " +
                $"Faltan {resumen.PendientesRequeridos} etapa(s) antes de aplicar.";
        else
            motivoAplicacion =
                $"Requerido: {resumen.PasosCompletados}/{resumen.PasosRequeridos} completados. " +
                "Revise las diferencias y aplique la toma para guardar la cantidad final.";

        return new
        {
            secuencia = toma.SECUENCIA,
            codCia = (toma.COD_CIA ?? "").Trim(),
            codBodega = (toma.COD_BODEGA ?? "").Trim(),
            desBodega = (bodega.DES_BODEGA ?? "").Trim(),
            fechaMovimiento = toma.FEC_MOVTO,
            fechaAplica = toma.FEC_APLICA,
            estado,
            estadoDescripcion = DescribirEstado(estado),
            tipo = Normalizar(toma.TIPO),
            tipoDescripcion = DescribirTipo(toma.TIPO),
            observacion = (toma.OBSERVACION ?? "").Trim(),
            usuario = (toma.USUARIO ?? "").Trim(),
            totalDetalles = resumen.TotalDetalles,
            totalArticulos = resumen.TotalArticulos,
            requiereVerificacion = RequiereVerificacionExcel(Normalizar(toma.TIPO)),
            requiereConteo2 = Normalizar(toma.TIPO) is "2" or "3",
            verificacionCargada = resumen.VerificacionCargada,
            conteo1Completos = resumen.Conteo1Completos,
            conteo2Completos = resumen.Conteo2Completos,
            conteo3Completos = resumen.Conteo3Completos,
            conteo1Completo = resumen.Conteo1Completo,
            conteo2Completo = resumen.Conteo2Completo,
            conteo3Completo = resumen.Conteo3Completo,
            pasosRequeridos = resumen.PasosRequeridos,
            pasosCompletados = resumen.PasosCompletados,
            completosRequeridos = resumen.CompletosRequeridos,
            pendientesRequeridos = resumen.PendientesRequeridos,
            conteoRequerido = resumen.ConteoRequerido,
            puedeAplicar,
            motivoAplicacion
        };
    }

    private async Task<int> ObtenerSiguienteSecuenciaAsync(
        CancellationToken cancellationToken)
    {
        var ultimaSecuencia =
            await _context.INV_TOMAFIs
                .AsNoTracking()
                .MaxAsync(
                    x => (int?)x.SECUENCIA,
                    cancellationToken)
            ?? 0;

        return checked(ultimaSecuencia + 1);
    }

    private string ObtenerUsuario()
    {
        var usuario =
            User.FindFirst("Username")
                ?.Value
                ?.Trim();

        if (string.IsNullOrWhiteSpace(usuario))
        {
            usuario = User.Identity?.Name?.Trim();
        }

        return string.IsNullOrWhiteSpace(usuario)
            ? "WEB"
            : usuario.ToUpperInvariant();
    }

    private string ObtenerCodSucursal()
    {
        var claim =
            User.FindFirst("CodSucursal")
                ?.Value
                ?.Trim();

        if (!string.IsNullOrWhiteSpace(claim))
            return claim;

        return _configuration["TomaFisica:COD_SUCURSAL"]?.Trim() ?? "";
    }

    private static string DescribirEstado(string? estado)
    {
        return Normalizar(estado) switch
        {
            "P" => "Pendiente",
            "L" => "Listo para toma",
            "A" => "Aplicada",
            _ => "Desconocido"
        };
    }

    private static string DescribirTipo(string? tipo)
    {
        return Normalizar(tipo) switch
        {
            "P" => "Conteo 1",
            "1" => "Un conteo",
            "2" => "Dos conteos",
            "3" => "Dos conteos + verificación Excel",
            "4" => "Un conteo + verificación Excel",
            "D" => "Conteo dinámico",
            _ => "Tipo no identificado"
        };
    }

    private static string Normalizar(string? valor)
    {
        return (valor ?? "")
            .Trim()
            .ToUpperInvariant();
    }

    private sealed class ResumenConteos
    {
        public int TotalDetalles { get; init; }
        public int TotalArticulos { get; init; }
        public bool VerificacionCargada { get; init; }
        public int Conteo1Completos { get; init; }
        public int Conteo2Completos { get; init; }
        public int Conteo3Completos { get; init; }

        public bool Conteo1Completo { get; init; }
        public bool Conteo2Completo { get; init; }
        public bool Conteo3Completo { get; init; }

        public int PasosRequeridos { get; init; }
        public int PasosCompletados { get; init; }

        public int CompletosRequeridos { get; init; }
        public int PendientesRequeridos { get; init; }
        public string ConteoRequerido { get; init; } = "";
        public bool TipoSoportado { get; init; }
    }

    private sealed class TomaAccesibleResult
    {
        public bool Ok { get; init; }
        public string Mensaje { get; init; } = "";
        public INV_TOMAFI? Toma { get; init; }
        public INV_BODEGA? Bodega { get; init; }

        public static TomaAccesibleResult Exito(
            INV_TOMAFI toma,
            INV_BODEGA bodega)
        {
            return new TomaAccesibleResult
            {
                Ok = true,
                Toma = toma,
                Bodega = bodega
            };
        }

        public static TomaAccesibleResult Fallo(string mensaje)
        {
            return new TomaAccesibleResult
            {
                Ok = false,
                Mensaje = mensaje
            };
        }
    }
}
