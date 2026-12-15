using Microsoft.EntityFrameworkCore;
using TomaFisica.Data;

namespace TomaFisica.Security;

public static class PermisosTomaFisica
{
    public const string ClaimGrupo = "TomaFisicaGrupo";
    public const string Admin = "AM";
    public const string Empleado = "EMP";
    public const string SoloAdmin = "SoloAdministrador";

    public static string Normalizar(string? valor) => (valor ?? "").Trim().ToUpperInvariant();

    public static async Task<List<string>> GruposVigentesAsync(SeguridadDbContext db, string? usuario,
        string? cia, string? sucursal, CancellationToken ct)
    {
        var u = Normalizar(usuario);
        var c = Normalizar(cia);
        var s = Normalizar(sucursal);
        if (u.Length == 0 || c.Length == 0 || s.Length == 0) return new List<string>();
        var existe = await db.SEG_USUARIOs.AsNoTracking().AnyAsync(x =>
            x.COD_USUARIO.Trim().ToUpper() == u && x.COD_CIA != null &&
            x.COD_CIA.Trim().ToUpper() == c && x.SUCURSAL != null &&
            x.SUCURSAL.Trim().ToUpper() == s, ct);
        if (!existe) return new List<string>();
        var grupos = await (from gu in db.SEG_GRPUSUARIOs.AsNoTracking()
            join g in db.SEG_GRUPOs.AsNoTracking() on gu.COD_GRUPO equals g.COD_GRUPO
            where gu.COD_USUARIO.Trim().ToUpper() == u
            select g.COD_GRUPO).ToListAsync(ct);
        return grupos.Select(Normalizar).Where(x => x == Admin || x == Empleado)
            .Distinct(StringComparer.Ordinal).ToList();
    }
}
