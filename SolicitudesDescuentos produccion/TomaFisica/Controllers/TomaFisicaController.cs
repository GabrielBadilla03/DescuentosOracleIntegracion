using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.ModelsTomaFis;
using TomaFisica.Data;

namespace TomaFisica.Controllers
{
    [Authorize]
    public class TomaFisicaController : Controller
    {
        private readonly TomaFisDbContext _context;
        private readonly IConfiguration _configuration;

        public TomaFisicaController(
            TomaFisDbContext context,
            IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        private string ObtenerCodCia()
        {
            var claim =
                User.FindFirst("CodCia")?.Value?.Trim();

            if (!string.IsNullOrWhiteSpace(claim))
                return claim;

            return _configuration[
                "TomaFisica:COD_CIA"]?.Trim() ?? "";
        }

        [HttpGet]
        public IActionResult Menu()
        {
            return View();
        }

        // Descarga autenticada de un ZIP preparado por el administrador.
        // No se reciben nombres ni rutas desde la solicitud HTTP.
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DescargarAppLocal(
            [FromServices] IWebHostEnvironment ambiente,
            [FromServices] ILogger<TomaFisicaController> logger)
        {
            return DescargarDistribucion("DescargaLocal", ".zip", "application/zip", ambiente, logger);
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DescargarAppAndroid(
            [FromServices] IWebHostEnvironment ambiente,
            [FromServices] ILogger<TomaFisicaController> logger)
        {
            return DescargarDistribucion("DescargaAndroid", ".apk",
                "application/vnd.android.package-archive", ambiente, logger);
        }

        private IActionResult DescargarDistribucion(string seccion, string extension, string mime,
            IWebHostEnvironment ambiente, ILogger<TomaFisicaController> logger)
        {
            var carpeta = _configuration[$"TomaFisica:{seccion}:Carpeta"]?.Trim();
            var nombre = _configuration[$"TomaFisica:{seccion}:NombreArchivo"]?.Trim();

            IActionResult Avisar(string mensaje)
            {
                TempData["MensajeDescargaLocal"] = mensaje;
                return RedirectToAction(nameof(Menu));
            }

            if (string.IsNullOrWhiteSpace(carpeta) ||
                string.IsNullOrWhiteSpace(nombre) ||
                nombre.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                nombre.Contains('/') || nombre.Contains('\\') ||
                !string.Equals(Path.GetExtension(nombre), extension, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning("Configuración inválida de TomaFisica:{Seccion}.", seccion);
                return Avisar("La descarga de la aplicación local no está configurada. Consulte al administrador.");
            }

            try
            {
                // Las rutas relativas se resuelven respecto a la carpeta del sitio IIS.
                var directorio = Path.GetFullPath(carpeta, ambiente.ContentRootPath);
                var ruta = Path.Combine(directorio, nombre);

                // Transmitir el archivo sin cargar todo el ZIP en memoria.
                // Se permite reemplazarlo mediante renombrado mientras hay descargas abiertas.
                var archivo = new FileStream(ruta, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, 64 * 1024, useAsync: true);

                return File(archivo, mime, nombre, enableRangeProcessing: true);
            }
            catch (FileNotFoundException)
            {
                return Avisar("La aplicación local todavía no está disponible para descargar. Consulte al administrador.");
            }
            catch (DirectoryNotFoundException)
            {
                return Avisar("La aplicación local todavía no está disponible para descargar. Consulte al administrador.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                logger.LogError(ex, "No se pudo abrir el archivo configurado para {Seccion}.", seccion);
                return Avisar("No se pudo descargar la aplicación local. Inténtelo nuevamente o consulte al administrador.");
            }
        }

        [Authorize(Policy = "SoloAdministrador")]
        [HttpGet]
        public IActionResult Index()
        {
            return View();
        }

        [Authorize(Policy = "SoloAdministrador")]
        [HttpGet]
        public async Task<IActionResult> ValidarArticulo(
            string? codigo)
        {
            var codigoNormalizado =
                Normalizar(codigo);

            if (string.IsNullOrWhiteSpace(
                codigoNormalizado))
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "Digite el código del artículo."
                });
            }

            if (codigoNormalizado.Length > 20)
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El código del artículo no puede superar 20 caracteres."
                });
            }

            var articulo =
                await _context.INV_ARTICULOs
                    .AsNoTracking()
                    .Where(x =>
                        x.COD_ARTICULO != null &&
                        x.COD_ARTICULO
                            .Trim()
                            .ToUpper() ==
                        codigoNormalizado)
                    .Select(x => new
                    {
                        x.COD_ARTICULO,
                        x.DESCRIPCION
                    })
                    .FirstOrDefaultAsync();

            if (articulo == null)
            {
                return NotFound(new
                {
                    ok = false,
                    mensaje =
                        $"No existe el artículo {codigoNormalizado}."
                });
            }

            return Json(new
            {
                ok = true,
                codigo =
                    (articulo.COD_ARTICULO ?? "")
                        .Trim(),
                descripcion =
                    (articulo.DESCRIPCION ?? "")
                        .Trim()
            });
        }

        [Authorize(Policy = "SoloAdministrador")]
        [HttpGet]
        public async Task<IActionResult> Consultar(
            string? codigoArticulo,
            string? codigoBarras)
        {
            var codCia =
                ObtenerCodCia();

            if (string.IsNullOrWhiteSpace(codCia))
            {
                return StatusCode(500, new
                {
                    ok = false,
                    mensaje =
                        "No se encuentra configurado COD_CIA."
                });
            }

            var articuloBuscado =
                Normalizar(codigoArticulo);

            var barrasBuscado =
                (codigoBarras ?? "")
                    .Trim();

            if (string.IsNullOrWhiteSpace(
                    articuloBuscado) &&
                string.IsNullOrWhiteSpace(
                    barrasBuscado))
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "Digite un código de artículo o un código de barras."
                });
            }

            string codigoArticuloReal;

            if (!string.IsNullOrWhiteSpace(
                barrasBuscado))
            {
                if (barrasBuscado.Length > 25)
                {
                    return BadRequest(new
                    {
                        ok = false,
                        mensaje =
                            "El código de barras no puede superar 25 caracteres."
                    });
                }

                var registroBarras =
                    await _context
                        .INV_ARTIC_CODBARs
                        .AsNoTracking()
                        .Where(x =>
                            x.COD_CIA == codCia &&
                            x.COD_BARRAS ==
                            barrasBuscado)
                        .Select(x => new
                        {
                            x.COD_ARTICULO
                        })
                        .FirstOrDefaultAsync();

                if (registroBarras == null)
                {
                    return NotFound(new
                    {
                        ok = false,
                        mensaje =
                            $"No existe el código de barras {barrasBuscado}."
                    });
                }

                codigoArticuloReal =
                    (registroBarras.COD_ARTICULO ?? "")
                        .Trim();
            }
            else
            {
                if (articuloBuscado.Length > 20)
                {
                    return BadRequest(new
                    {
                        ok = false,
                        mensaje =
                            "El código del artículo no puede superar 20 caracteres."
                    });
                }

                codigoArticuloReal =
                    articuloBuscado;
            }

            var codigoArticuloNormalizado =
                Normalizar(
                    codigoArticuloReal);

            var articulo =
                await _context.INV_ARTICULOs
                    .AsNoTracking()
                    .Where(x =>
                        x.COD_ARTICULO != null &&
                        x.COD_ARTICULO
                            .Trim()
                            .ToUpper() ==
                        codigoArticuloNormalizado)
                    .Select(x => new
                    {
                        x.COD_ARTICULO,
                        x.DESCRIPCION
                    })
                    .FirstOrDefaultAsync();

            if (articulo == null)
            {
                return NotFound(new
                {
                    ok = false,
                    mensaje =
                        $"No existe el artículo {codigoArticuloReal}."
                });
            }

            codigoArticuloReal =
                (articulo.COD_ARTICULO ?? "")
                    .Trim();

            var codigos =
                await _context
                    .INV_ARTIC_CODBARs
                    .AsNoTracking()
                    .Where(x =>
                        x.COD_CIA == codCia &&
                        x.COD_ARTICULO ==
                        codigoArticuloReal)
                    .OrderBy(x =>
                        x.COD_BARRAS)
                    .Select(x => new
                    {
                        codigoBarras =
                            x.COD_BARRAS
                    })
                    .ToListAsync();

            return Json(new
            {
                ok = true,
                codigoArticulo =
                    codigoArticuloReal,
                descripcion =
                    (articulo.DESCRIPCION ?? "")
                        .Trim(),
                codigosBarras =
                    codigos.Select(x => new
                    {
                        codigoBarras =
                            (x.codigoBarras ?? "")
                                .Trim()
                    })
            });
        }

        [Authorize(Policy = "SoloAdministrador")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult>
            EliminarCodigoBarras(
                string? codigoArticulo,
                string? codigoBarras)
        {
            var codCia =
                ObtenerCodCia();

            if (string.IsNullOrWhiteSpace(codCia))
            {
                return StatusCode(500, new
                {
                    ok = false,
                    mensaje =
                        "No se encuentra configurado COD_CIA."
                });
            }

            var articuloKey =
                Normalizar(
                    codigoArticulo);

            var barras =
                (codigoBarras ?? "")
                    .Trim();

            if (string.IsNullOrWhiteSpace(
                    articuloKey) ||
                string.IsNullOrWhiteSpace(
                    barras))
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El artículo y el código de barras son obligatorios."
                });
            }

            var registro =
                await _context
                    .INV_ARTIC_CODBARs
                    .Where(x =>
                        x.COD_CIA == codCia &&
                        x.COD_ARTICULO != null &&
                        x.COD_ARTICULO
                            .Trim()
                            .ToUpper() ==
                        articuloKey &&
                        x.COD_BARRAS ==
                        barras)
                    .FirstOrDefaultAsync();

            if (registro == null)
            {
                return NotFound(new
                {
                    ok = false,
                    mensaje =
                        "El código de barras ya no existe para ese artículo."
                });
            }

            _context
                .INV_ARTIC_CODBARs
                .Remove(registro);

            try
            {
                await _context
                    .SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                return StatusCode(500, new
                {
                    ok = false,
                    mensaje =
                        "No se pudo eliminar el código de barras.",
                    detalle =
                        ex.GetBaseException().Message
                });
            }

            return Json(new
            {
                ok = true,
                mensaje =
                    $"Se eliminó el código de barras {barras}."
            });
        }

        [Authorize(Policy = "SoloAdministrador")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult>
            GuardarCodigoBarras(
                string? codigoArticulo,
                string? codigoBarras)
        {
            var codCia =
                ObtenerCodCia();

            if (string.IsNullOrWhiteSpace(codCia))
            {
                return StatusCode(500, new
                {
                    ok = false,
                    mensaje =
                        "No se encuentra configurado COD_CIA."
                });
            }

            var articuloKey =
                Normalizar(
                    codigoArticulo);

            var barras =
                (codigoBarras ?? "")
                    .Trim();

            if (string.IsNullOrWhiteSpace(
                articuloKey))
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El código del artículo es obligatorio."
                });
            }

            if (string.IsNullOrWhiteSpace(
                barras))
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El código de barras es obligatorio."
                });
            }

            if (articuloKey.Length > 20)
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El código del artículo no puede superar 20 caracteres."
                });
            }

            if (barras.Length > 25)
            {
                return BadRequest(new
                {
                    ok = false,
                    mensaje =
                        "El código de barras no puede superar 25 caracteres."
                });
            }

            var articulo =
                await _context.INV_ARTICULOs
                    .AsNoTracking()
                    .Where(x =>
                        x.COD_ARTICULO != null &&
                        x.COD_ARTICULO
                            .Trim()
                            .ToUpper() ==
                        articuloKey)
                    .Select(x => new
                    {
                        x.COD_ARTICULO,
                        x.DESCRIPCION
                    })
                    .FirstOrDefaultAsync();

            if (articulo == null)
            {
                return NotFound(new
                {
                    ok = false,
                    mensaje =
                        $"El artículo {articuloKey} ya no existe."
                });
            }

            var codigoArticuloReal =
                (articulo.COD_ARTICULO ?? "")
                    .Trim();

            var existente =
                await _context
                    .INV_ARTIC_CODBARs
                    .AsNoTracking()
                    .Where(x =>
                        x.COD_CIA == codCia &&
                        x.COD_BARRAS ==
                        barras)
                    .Select(x => new
                    {
                        x.COD_ARTICULO,
                        x.COD_BARRAS
                    })
                    .FirstOrDefaultAsync();

            if (existente != null)
            {
                return Conflict(new
                {
                    ok = false,
                    mensaje =
                        $"El código de barras {barras} ya está registrado " +
                        $"para el artículo {(existente.COD_ARTICULO ?? "").Trim()}."
                });
            }

            var nuevo =
                new INV_ARTIC_CODBAR
                {
                    COD_CIA =
                        codCia,
                    COD_ARTICULO =
                        codigoArticuloReal,
                    COD_BARRAS =
                        barras,
                    LOCAL1 = "S",
                    REPLICA1 = "S",
                    TITULAR = null,
                    CLASE = null
                };

            _context
                .INV_ARTIC_CODBARs
                .Add(nuevo);

            try
            {
                await _context
                    .SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                return Conflict(new
                {
                    ok = false,
                    mensaje =
                        "No se pudo guardar el código de barras. " +
                        "Puede que ya haya sido registrado por otro usuario.",
                    detalle =
                        ex.GetBaseException().Message
                });
            }

            return Json(new
            {
                ok = true,
                codigoArticulo =
                    codigoArticuloReal,
                descripcion =
                    (articulo.DESCRIPCION ?? "")
                        .Trim(),
                codigoBarras =
                    barras,
                mensaje =
                    "Código de barras guardado."
            });
        }

        private static string Normalizar(
            string? valor)
        {
            return (valor ?? "")
                .Trim()
                .ToUpperInvariant();
        }
    }
}
