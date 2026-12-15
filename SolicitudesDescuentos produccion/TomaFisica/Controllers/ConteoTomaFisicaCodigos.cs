using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class ConteoTomaFisicaController
{
    [Authorize(Policy = "SoloAdministrador")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RegistrarCodigoBarras(int secuencia,string? modo,string? codigoArticulo,
        string? codigoBarras,CancellationToken cancellationToken) =>
        RegistrarCodigoBarrasAsync(secuencia,modo,codigoArticulo,codigoBarras,cancellationToken);

    private async Task<IActionResult> RegistrarCodigoBarrasAsync(int secuencia,string? modo,string? codigoArticulo,
        string? codigoBarras,CancellationToken ct)
    {
        var articulo=Normalizar(codigoArticulo);
        var barras=Normalizar(codigoBarras);
        var cia=ObtenerCodCia();
        if(articulo.Length==0||articulo.Length>25||barras.Length==0||barras.Length>25||
            barras.Any(char.IsControl)||barras.Contains('%')||cia.Length==0)
            return BadRequest(new {ok=false,mensaje="Artículo o código de barras inválido (máximo 25 caracteres, sin delimitador %)."});
        var toma=await ObtenerTomaValidaAsync(secuencia,modo,ct);
        if(!toma.Ok) return BadRequest(new {ok=false,mensaje=toma.Mensaje});
        await using var tx=await _context.Database.BeginTransactionAsync(ct);
        try {
            if(!await BloquearTomaAsync(secuencia,ct)) return BadRequest(new {ok=false,mensaje="No existe la toma."});
            toma=await ObtenerTomaValidaAsync(secuencia,modo,ct);
            if(!toma.Ok) return BadRequest(new {ok=false,mensaje=toma.Mensaje});
            var master=await _context.INV_ARTICULOs.AsNoTracking()
                .Where(x=>x.COD_ARTICULO.Trim().ToUpper()==articulo)
                .Select(x=>x.COD_ARTICULO).ToListAsync(ct);
            if(master.Count!=1) return BadRequest(new {ok=false,mensaje="Seleccione un artículo existente y único."});
            var directo=await _context.INV_ARTICULOs.AsNoTracking()
                .AnyAsync(x=>x.COD_ARTICULO.Trim().ToUpper()==barras,ct);
            if(directo&&barras!=articulo) return Conflict(new {ok=false,mensaje="El código coincide con otro código de artículo."});
            var existentes=await _context.INV_ARTIC_CODBARs.AsNoTracking()
                .Where(x=>x.COD_CIA.Trim()==cia&&x.COD_BARRAS.Trim().ToUpper()==barras)
                .Select(x=>x.COD_ARTICULO).ToListAsync(ct);
            if(existentes.Count>0) {
                if(existentes.All(x=>Normalizar(x)==articulo))
                    return Json(new {ok=true,repetido=true,mensaje="Código de barras ya registrado para este artículo."});
                return Conflict(new {ok=false,mensaje="El código de barras pertenece a otro artículo. No se modificó."});
            }
            _context.INV_ARTIC_CODBARs.Add(new INV_ARTIC_CODBAR {
                COD_CIA=cia,COD_ARTICULO=master[0],COD_BARRAS=barras,LOCAL1="S",REPLICA1="S",TITULAR=null,CLASE=null
            });
            await _context.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Json(new {ok=true,mensaje="Código de barras registrado correctamente."});
        } catch(DbUpdateException e) when(e.GetBaseException() is OracleException oe && oe.Number==1) {
            await tx.RollbackAsync(ct);_context.ChangeTracker.Clear();
            var existentes=await _context.INV_ARTIC_CODBARs.AsNoTracking()
                .Where(x=>x.COD_CIA.Trim()==cia&&x.COD_BARRAS.Trim().ToUpper()==barras)
                .Select(x=>x.COD_ARTICULO).ToListAsync(ct);
            if(existentes.Count>0&&existentes.All(x=>Normalizar(x)==articulo))
                return Json(new {ok=true,repetido=true,mensaje="Código ya registrado para este artículo."});
            return Conflict(new {ok=false,mensaje="Código duplicado o asociado a otro artículo. No se sobrescribe."});
        } catch(OperationCanceledException){throw;}
        catch(Exception) {
            await tx.RollbackAsync(ct);_context.ChangeTracker.Clear();
            return StatusCode(503,new {ok=false,mensaje="No se confirmó el código de barras en Oracle. Reintente."});
        }
    }
}
