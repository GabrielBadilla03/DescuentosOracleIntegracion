using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    private sealed record LineaDiferencia(string CodigoArticulo, string Localiza, decimal? Conteo1,
        decimal? Conteo2, decimal? Verificacion, string? Usuario, string? Batch, string Firma);

    // La firma incluye la fila completa para no borrar una captura que cambió
    // desde que el administrador consultó las diferencias.
    private static string FirmaLinea(INV_DETTOMAFI d) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            d.SECUENCIA, d.COD_LOTE, d.COD_ARTICULO, d.LOCALIZA, d.CONTEO1, d.CONTEO2,
            d.CONTEO3, d.COD_USUARIO, d.BATCH, d.ORIGEN, d.FECHALOTE, d.CAN_EXISTE,
            d.COSTO, d.LOCAL1, d.REPLICA1, d.RESERVA
        })));

    private static LineaDiferencia CrearLineaDiferencia(INV_DETTOMAFI d) => new(
        d.COD_ARTICULO, d.LOCALIZA, d.CONTEO1, d.CONTEO2, d.CONTEO3,
        d.COD_USUARIO, d.BATCH, FirmaLinea(d));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EliminarLineaDiferencia(int secuencia, string? codigoArticulo,
        string? localiza, string? firma, [FromServices] ILogger<CrearTomaFisicaController> logger,
        CancellationToken ct)
    {
        if (secuencia <= 0 || string.IsNullOrWhiteSpace(codigoArticulo) ||
            codigoArticulo.Length > 25 || string.IsNullOrWhiteSpace(localiza) ||
            localiza.Length > 15 || firma == null || firma.Length != 64)
            return BadRequest(new { ok = false, mensaje = "Detalle inválido. Actualice las diferencias." });

        await using var tx = await _context.Database.BeginTransactionAsync(ct);
        try
        {
            // Mismo bloqueo que captura, sincronización, Excel y aplicación.
            if (!await BloquearEncabezadoExcelAsync(secuencia, ct))
                return NotFound(new { ok = false, mensaje = "La toma no existe." });
            var acceso = await ObtenerTomaAccesibleAsync(secuencia, false, ct);
            if (!acceso.Ok)
                return BadRequest(new { ok = false, mensaje = acceso.Mensaje });
            var toma = acceso.Toma!;
            if (Normalizar(toma.ESTADO) != "L")
                return Conflict(new { ok = false, mensaje = "Solo se pueden eliminar líneas de una toma en estado L." });

            var codigo = Normalizar(codigoArticulo);
            var diferencias = await CompararExcelAsync(toma, ct);
            if (!diferencias.Any(x => x.Codigo == codigo && x.Diferente))
                return Conflict(new { ok = false, mensaje = "El artículo ya no tiene diferencias. Actualice la consulta." });
            var filas = await _context.INV_DETTOMAFIs.Where(x =>
                x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                x.COD_ARTICULO.Trim().ToUpper() == codigo).ToListAsync(ct);
            // Usar exactamente las claves devueltas por Oracle; no elegir una
            // ubicación distinta aunque coincida tras normalización.
            var linea = filas.SingleOrDefault(x => x.COD_ARTICULO == codigoArticulo && x.LOCALIZA == localiza);
            if (linea == null || !EsFilaFisica(linea.LOCALIZA, linea.CONTEO1, linea.CONTEO2) ||
                FirmaLinea(linea) != firma)
                return Conflict(new { ok = false, mensaje = "La línea cambió o ya no existe. Actualice las diferencias." });

            // CONTEO3 es una cantidad global de Excel y no pertenece físicamente
            // a esa ubicación. Si la línea lo contiene, conservarlo íntegro.
            var restantes = filas.Where(x => !ReferenceEquals(x, linea)).ToList();
            string? destinoExcel = null;
            bool conservarSoloExcel = false;
            if (linea.CONTEO3.HasValue)
            {
                if (restantes.Count > 0)
                {
                    var destino = ElegirDetalleExistente(restantes);
                    var total = (destino.CONTEO3 ?? 0m) + linea.CONTEO3.Value;
                    if (total < 0 || total >= 10000000000m)
                        return Conflict(new { ok = false, mensaje = "La verificación supera la capacidad del campo. No se eliminó la línea." });
                    destino.CONTEO3 = total;
                    destinoExcel = destino.LOCALIZA;
                }
                else if (linea.LOCALIZA == LocalizacionSinRegistroExcel)
                {
                    // La clave 999 ya existe: conservar solo la fila auxiliar
                    // Excel, sin autor ni datos del conteo físico eliminado.
                    conservarSoloExcel = true;
                    linea.CONTEO1 = null; linea.CONTEO2 = null;
                    linea.COD_USUARIO = null; linea.ORIGEN = null;
                    linea.BATCH = null; linea.FECHALOTE = null;
                    linea.CAN_EXISTE = 0; linea.COSTO = 0; linea.RESERVA = "N";
                    destinoExcel = LocalizacionSinRegistroExcel;
                }
                else
                {
                    _context.INV_DETTOMAFIs.Add(new INV_DETTOMAFI
                    {
                        SECUENCIA = secuencia, COD_LOTE = LotePredeterminado,
                        COD_ARTICULO = linea.COD_ARTICULO, LOCALIZA = LocalizacionSinRegistroExcel,
                        CONTEO3 = linea.CONTEO3, CONTEO1 = null, CONTEO2 = null,
                        COD_USUARIO = null, CAN_EXISTE = 0, COSTO = 0,
                        LOCAL1 = "S", REPLICA1 = "S", RESERVA = "N"
                    });
                    destinoExcel = LocalizacionSinRegistroExcel;
                }
            }
            // Invalidar solo tareas pendientes de las filas que cambiaron:
            // la ubicación eliminada y, si corresponde, la receptora del Excel.
            // Las restantes asignaciones y los reconteos completados se conservan.
            var ubicacionesAfectadas = new HashSet<string>(StringComparer.Ordinal)
            {
                Normalizar(linea.LOCALIZA)
            };
            if (destinoExcel != null) ubicacionesAfectadas.Add(Normalizar(destinoExcel));

            var pendientesArticulo = await _context.Set<INV_TOMA_DIF_ASIG>()
                .Where(x => x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado &&
                    x.COD_ARTICULO.Trim().ToUpper() == codigo && !x.FECHA_CONTEO.HasValue)
                .ToListAsync(ct);
            var canceladas = pendientesArticulo.Where(x => ubicacionesAfectadas.Contains(Normalizar(x.LOCALIZA))).ToList();
            _context.Set<INV_TOMA_DIF_ASIG>().RemoveRange(canceladas);

            if (!conservarSoloExcel) _context.INV_DETTOMAFIs.Remove(linea);
            await _context.SaveChangesAsync(ct);
            var resumen = await ObtenerResumenConteosAsync(toma, ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Administrador {Usuario} eliminó detalle físico toma {Secuencia}, artículo {Articulo}, localización {Localiza}. Destino Excel: {Destino}. Asignaciones pendientes canceladas: {Canceladas}",
                User.Identity?.Name, secuencia, codigoArticulo, localiza, destinoExcel, canceladas.Count);
            return Json(new { ok = true,
                mensaje = $"Línea física {codigoArticulo} / {localiza} eliminada." +
                    (destinoExcel == null ? "" : $" Verificación Excel conservada en {destinoExcel}.") +
                    (canceladas.Count == 0 ? "" : $" Se cancelaron {canceladas.Count} asignaciones pendientes de las ubicaciones afectadas."),
                canceladas = canceladas.Count,
                toma = CrearRespuestaConsulta(toma, acceso.Bodega!, resumen) });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            logger.LogError(ex, "Error eliminando detalle de diferencias de toma {Secuencia}", secuencia);
            return StatusCode(500, new { ok = false, mensaje = "No fue posible eliminar la línea. Actualice las diferencias y reintente." });
        }
    }
}
