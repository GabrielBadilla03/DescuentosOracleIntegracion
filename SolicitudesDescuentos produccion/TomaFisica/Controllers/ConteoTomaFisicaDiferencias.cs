using Microsoft.EntityFrameworkCore;

namespace TomaFisica.Controllers;

public partial class ConteoTomaFisicaController
{
    // Misma comparación por artículo que CrearTomaFisicaExcel: los valores
    // físicos se suman por ubicación y la verificación se suma una sola vez.
    private async Task<bool> ArticuloConDiferenciaAsync(int secuencia, string tipo, string codigo, CancellationToken ct)
    {
        var usa2 = tipo is "2" or "3";
        var usa3 = tipo is "3" or "4";
        var query = _context.INV_DETTOMAFIs.AsNoTracking().Where(x =>
            x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado);
        var cargada = usa3 && await query.AnyAsync(x => x.CONTEO3 >= 0, ct);
        var filas = await query.Where(x => x.COD_ARTICULO.Trim().ToUpper() == codigo)
            .Select(x => new { x.LOCALIZA, x.CONTEO1, x.CONTEO2, x.CONTEO3 }).ToListAsync(ct);
        var fisicas = filas.Where(x => x.CONTEO1.HasValue || x.CONTEO2.HasValue ||
            (Normalizar(x.LOCALIZA) != "001" && Normalizar(x.LOCALIZA) != "999")).ToList();
        static decimal? Total(IEnumerable<decimal?> valores)
        {
            var lista = valores.ToList();
            return lista.Count > 0 && lista.All(x => x >= 0) ? lista.Sum(x => x!.Value) : null;
        }
        var c1 = Total(fisicas.Select(x => x.CONTEO1));
        var c2 = usa2 ? Total(fisicas.Select(x => x.CONTEO2)) : null;
        var c3 = usa3 ? Total(filas.Where(x => x.CONTEO3.HasValue).Select(x => x.CONTEO3)) : null;
        return (usa2 && (!c1.HasValue || !c2.HasValue || c1 != c2)) ||
            (cargada && (!c1.HasValue || !c3.HasValue || c1 != c3 ||
                (usa2 && (!c2.HasValue || c2 != c3))));
    }
}
