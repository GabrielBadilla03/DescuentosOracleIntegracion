using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.Data;
using TomaFisica.ModelsTomaFis;
using TomaFisica.Security;
using TomaFisica.Services;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    private sealed record UsuarioReparto(string Codigo, string Descripcion);

    private async Task<List<UsuarioReparto>> UsuariosRepartoAsync(SeguridadDbContext db, CancellationToken ct)
    {
        var suc = ObtenerCodSucursal();
        var usuarios = await db.SEG_USUARIOs.AsNoTracking()
            .Where(u => u.COD_CIA != null && u.COD_CIA.Trim() == CodCiaFijo &&
                u.SUCURSAL != null && u.SUCURSAL.Trim() == suc)
            .Select(u => new { u.COD_USUARIO, u.DES_USUARIO }).ToListAsync(ct);
        var grupos = await (from gu in db.SEG_GRPUSUARIOs.AsNoTracking()
            join g in db.SEG_GRUPOs.AsNoTracking() on gu.COD_GRUPO equals g.COD_GRUPO
            where g.COD_GRUPO.Trim() == "AM" || g.COD_GRUPO.Trim() == "EMP"
            select gu.COD_USUARIO).ToListAsync(ct);
        var permitidos = grupos.Select(Normalizar).ToHashSet(StringComparer.Ordinal);
        return usuarios.Where(u => permitidos.Contains(Normalizar(u.COD_USUARIO)))
            .GroupBy(u => Normalizar(u.COD_USUARIO)).Where(g => g.Count() == 1)
            .Select(g => new UsuarioReparto(g.First().COD_USUARIO, g.First().DES_USUARIO?.Trim() ?? ""))
            .OrderBy(u => u.Codigo).ToList();
    }

    private async Task<PlanReconteo> PlanReconteoAsync(INV_TOMAFI toma, List<INV_TOMA_DIF_ASIG> tareas,
        IEnumerable<string> usuarios, CancellationToken ct)
    {
        var diferencias = (await CompararExcelAsync(toma, ct)).Where(x => x.Diferente).ToList();
        var codigos = diferencias.Select(x => x.Codigo).ToHashSet(StringComparer.Ordinal);
        var filas = (await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.COD_LOTE == LotePredeterminado).ToListAsync(ct))
            .Where(x => codigos.Contains(Normalizar(x.COD_ARTICULO))).ToList();
        var auditados = await _context.Set<AutorConteoAuditado>().AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && (x.MODO == "1" || x.MODO == "2")).ToListAsync(ct);
        return RepartoPorArticulo.Preparar(filas, auditados, tareas, usuarios, Normalizar(toma.TIPO) is "2" or "3");
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ConsultarReparto(int secuencia,
        [FromServices] SeguridadDbContext seguridad, CancellationToken ct)
    {
        var acceso = await ObtenerTomaAccesibleAsync(secuencia,false,ct);
        if (!acceso.Ok) return BadRequest(new { ok=false,mensaje=acceso.Mensaje });
        var toma=acceso.Toma!;
        var usuarios=await UsuariosRepartoAsync(seguridad,ct);
        var participantes=await _context.Set<INV_TOMA_USUARIO>().AsNoTracking()
            .Where(x=>x.SECUENCIA==secuencia && x.ACTIVO=="S").Select(x=>x.COD_USUARIO).ToListAsync(ct);
        var tareas=await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x=>x.SECUENCIA==secuencia).ToListAsync(ct);
        var seleccion=participantes.Select(Normalizar).ToHashSet();
        var elegidos=usuarios.Where(u=>seleccion.Contains(Normalizar(u.Codigo))).Select(u=>u.Codigo);
        var plan=await PlanReconteoAsync(toma,tareas,elegidos,ct);
        var total=plan.Candidatos.Count;
        var conteo=plan.Candidatos.GroupBy(x=>Normalizar(x.Detalle.COD_USUARIO))
            .ToDictionary(g=>g.Key,g=>g.Count());
        var estadisticas=conteo.Where(x=>x.Key.Length>0).OrderByDescending(x=>x.Value)
            .Select(x=>new { usuario=x.Key, cantidad=x.Value, porcentaje=total==0?0m:Math.Round(100m*x.Value/total,1),
                alerta=total>0 && 100m*x.Value/total>=30m }).ToList();
        var clavesTareas=tareas.Select(x=>(Normalizar(x.COD_ARTICULO),Normalizar(x.LOCALIZA_RESULTADO??x.LOCALIZA),x.MODO)).ToHashSet();
        var sinHistorial = plan.Articulos.Where(a => a.Lineas.Any(l => !l.AutorCompleto))
            .Select(a => a.Codigo).ToHashSet(StringComparer.Ordinal);
        var sinAsignar = plan.Articulos.SelectMany(a => a.Lineas
            .Where(x => !clavesTareas.Contains((a.Codigo,Normalizar(x.Detalle.LOCALIZA),x.Modo)))
            .Select(x => new {
                articulo=x.Detalle.COD_ARTICULO, localiza=x.SinLocalizacion?"Sin localizar":x.Detalle.LOCALIZA,
                motivo=!x.AutorCompleto ? "Autor original no comprobable" :
                    sinHistorial.Contains(a.Codigo) ? "Falta comprobar el autor en otra ubicación del artículo" :
                    a.Elegibles.Length==0 ? "Agregue participantes al reparto" :
                    a.TodosContaron ? "Todos contaron el artículo. Se asignará a un solo participante." : "Pendiente de reparto"
            })).ToList();
        var resumen=await ObtenerResumenConteosAsync(toma,ct);
        return Json(new {ok=true, estado=Normalizar(toma.ESTADO), total, plan.SinUbicacion, plan.SinAutor, sinAsignar,
            listo=Normalizar(toma.ESTADO)=="L" &&
                (!RequiereVerificacionExcel(Normalizar(toma.TIPO)) || resumen.VerificacionCargada),
            usuarios=usuarios.Select(x=>new {codigo=x.Codigo,descripcion=x.Descripcion,
                seleccionado=seleccion.Contains(Normalizar(x.Codigo)),
                articulosPendientes=tareas.Where(t=>!t.FECHA_CONTEO.HasValue && Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo))
                    .Select(t=>Normalizar(t.COD_ARTICULO)).Distinct().Count(),
                asignadas=tareas.Count(t=>Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo)),
                completas=tareas.Count(t=>Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo)&&t.FECHA_CONTEO.HasValue)}),
            estadisticas, pendientes=tareas.Count(x=>!x.FECHA_CONTEO.HasValue), completas=tareas.Count(x=>x.FECHA_CONTEO.HasValue),
            tareas=tareas.OrderBy(x=>x.COD_USUARIO).ThenBy(x=>Normalizar(x.COD_ARTICULO)).ThenBy(x=>x.LOCALIZA)
                .Select(x=>new {usuario=x.COD_USUARIO,articulo=x.COD_ARTICULO,localiza=x.LOCALIZA_RESULTADO??
                    (!x.T1_ORIGINAL.HasValue&&!x.T2_ORIGINAL.HasValue&&(x.LOCALIZA=="001"||x.LOCALIZA=="999")?"Sin localizar":x.LOCALIZA),modo=x.MODO,
                    completa=x.FECHA_CONTEO.HasValue,cantidad=x.CANTIDAD})});
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GuardarReparto(int secuencia, string? usuariosJson, bool generar,
        [FromServices] SeguridadDbContext seguridad, [FromServices] ILogger<CrearTomaFisicaController> logger, CancellationToken ct)
    {
        List<string>? seleccion;
        try { seleccion=JsonSerializer.Deserialize<List<string>>(usuariosJson??"[]"); }
        catch(JsonException) { return BadRequest(new {ok=false,mensaje="Usuarios inválidos."}); }
        if(seleccion==null || seleccion.Count>1000) return BadRequest(new {ok=false,mensaje="Usuarios inválidos."});
        var claves=seleccion.Select(Normalizar).Where(x=>x.Length>0).Distinct().ToHashSet();
        await using var tx=await _context.Database.BeginTransactionAsync(ct);
        try
        {
            if(!await BloquearEncabezadoExcelAsync(secuencia,ct)) return NotFound(new {ok=false,mensaje="La toma no existe."});
            var acceso=await ObtenerTomaAccesibleAsync(secuencia,false,ct);
            if(!acceso.Ok) return BadRequest(new {ok=false,mensaje=acceso.Mensaje});
            var toma=acceso.Toma!;
            if(Normalizar(toma.ESTADO)!="L") return Conflict(new {ok=false,mensaje="La toma debe estar en estado L."});
            var disponibles=await UsuariosRepartoAsync(seguridad,ct);
            var elegidos=disponibles.Where(x=>claves.Contains(Normalizar(x.Codigo))).ToList();
            if(elegidos.Count!=claves.Count || (generar && elegidos.Count==0))
                return BadRequest(new {ok=false,mensaje="Seleccione usuarios vigentes para esta toma."});
            var participantes=await _context.Set<INV_TOMA_USUARIO>().Where(x=>x.SECUENCIA==secuencia).ToListAsync(ct);
            var tareas=await _context.Set<INV_TOMA_DIF_ASIG>().Where(x=>x.SECUENCIA==secuencia).ToListAsync(ct);
            if(!generar && tareas.Any(x=>!x.FECHA_CONTEO.HasValue && !claves.Contains(Normalizar(x.COD_USUARIO))))
                return Conflict(new {ok=false,mensaje="Ese usuario tiene reconteos pendientes. Use Generar reparto para reasignarlos."});
            PlanReconteo? plan=null;
            var nuevas=new List<INV_TOMA_DIF_ASIG>();
            int sinAsignar=0;
            if(generar)
            {
                var resumen=await ObtenerResumenConteosAsync(toma,ct);
                var tipo=Normalizar(toma.TIPO);
                if(RequiereVerificacionExcel(tipo)&&!resumen.VerificacionCargada)
                    return BadRequest(new {ok=false,mensaje="Cargue la verificación requerida antes de repartir."});
                var codigos = elegidos.Select(u => u.Codigo).ToArray();
                plan = await PlanReconteoAsync(toma,tareas,codigos,ct);
                var bloqueados = plan.Articulos.Where(a => a.Elegibles.Length == 0).ToList();
                sinAsignar = bloqueados.Sum(a => a.Lineas.Count);
                if (bloqueados.Count > 0)
                {
                    var detalle = string.Join(", ", bloqueados.Take(10).Select(a => a.Codigo));
                    return Conflict(new { ok=false, sinAsignar,
                        mensaje=$"Hay artículos con autor no comprobable ({bloqueados.Count}). Revise el historial de {detalle}. Se conservó el reparto anterior." });
                }

                var destinos = RepartoPorArticulo.Distribuir(plan.Articulos,codigos,tareas,ct);
                foreach (var articulo in plan.Articulos)
                {
                    var responsable = destinos[articulo.Codigo];
                    foreach (var linea in articulo.Lineas)
                    {
                        var d = linea.Detalle;
                        nuevas.Add(new INV_TOMA_DIF_ASIG {
                            ID_ASIGNACION=Guid.NewGuid().ToString("D"), SECUENCIA=secuencia, COD_LOTE=LotePredeterminado,
                            COD_ARTICULO=d.COD_ARTICULO, LOCALIZA=d.LOCALIZA, COD_USUARIO=responsable,
                            USUARIO_ORIGINAL=d.COD_USUARIO, MODO=linea.Modo, FECHA_ASIG=DateTime.Now,
                            T1_ORIGINAL=d.CONTEO1, T2_ORIGINAL=d.CONTEO2, T3_ORIGINAL=d.CONTEO3 });
                    }
                }
                // No destruir reparto previo si no se pudo generar ningún trabajo nuevo.
                if(nuevas.Count==0 && (plan.SinUbicacion>0 || tareas.Any(x=>!x.FECHA_CONTEO.HasValue)))
                    return Conflict(new {ok=false,mensaje="No se pudo asignar ninguna línea pendiente: revise autores, localizaciones y usuarios elegibles. Se conservó el reparto anterior."});
            }
            foreach(var x in participantes) x.ACTIVO=claves.Contains(Normalizar(x.COD_USUARIO))?"S":"N";
            foreach(var u in elegidos.Where(u=>!participantes.Any(p=>Normalizar(p.COD_USUARIO)==Normalizar(u.Codigo))))
                _context.Set<INV_TOMA_USUARIO>().Add(new INV_TOMA_USUARIO { SECUENCIA=secuencia,COD_USUARIO=u.Codigo,ACTIVO="S" });
            await _context.SaveChangesAsync(ct);
            if(generar)
            {
                _context.Set<INV_TOMA_DIF_ASIG>().RemoveRange(tareas.Where(x=>!x.FECHA_CONTEO.HasValue));
                await _context.SaveChangesAsync(ct);
                _context.Set<INV_TOMA_DIF_ASIG>().AddRange(nuevas);
                await _context.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            var excepciones = plan?.Articulos.Where(a => a.TodosContaron).Select(a => a.Codigo)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();
            var aviso = excepciones.Length == 0 ? "" :
                $" Artículos contados por todos los participantes ({excepciones.Length}): " +
                string.Join(", ", excepciones.Take(10)) + (excepciones.Length > 10 ? "…" : ".");
            return Json(new { ok=true, asignadas=nuevas.Count, sinAsignar, excepciones=excepciones.Length,
                mensaje=plan == null ? "Usuarios de la toma guardados." :
                    $"Se asignaron {nuevas.Count} líneas de {plan.Articulos.Count} artículos. Cada artículo tiene un único responsable para sus líneas pendientes." + aviso });
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();logger.LogError(ex,"Error en reparto de toma {Secuencia}",secuencia);
            return StatusCode(500,new {ok=false,mensaje="No se guardó el reparto. Revise la instalación de las tablas de reconteo."});
        }
    }
    // Cancelar solamente el trabajo que aún no se sincronizó. Se conservan
    // las cantidades y la auditoría de las asignaciones ya completadas.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeshacerReparto(int secuencia,
        [FromServices] ILogger<CrearTomaFisicaController> logger, CancellationToken ct)
    {
        await using var tx = await _context.Database.BeginTransactionAsync(ct);
        try
        {
            // El mismo bloqueo usado al generar, sincronizar y aplicar la toma.
            if (!await BloquearEncabezadoExcelAsync(secuencia, ct))
                return NotFound(new { ok = false, mensaje = "La toma no existe." });
            var acceso = await ObtenerTomaAccesibleAsync(secuencia, false, ct);
            if (!acceso.Ok)
                return BadRequest(new { ok = false, mensaje = acceso.Mensaje });
            if (Normalizar(acceso.Toma!.ESTADO) != "L")
                return Conflict(new { ok = false, mensaje = "Solo se puede deshacer el reparto de una toma en estado L." });

            var pendientes = await _context.Set<INV_TOMA_DIF_ASIG>()
                .Where(x => x.SECUENCIA == secuencia && !x.FECHA_CONTEO.HasValue).ToListAsync(ct);
            _context.Set<INV_TOMA_DIF_ASIG>().RemoveRange(pendientes);
            await _context.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Json(new { ok = true, canceladas = pendientes.Count,
                mensaje = $"Reparto pendiente deshecho: {pendientes.Count} asignaciones canceladas. Se conservaron los reconteos completados. Revise las diferencias antes de aplicar." });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None);
            _context.ChangeTracker.Clear();
            logger.LogError(ex, "Error deshaciendo reparto de toma {Secuencia}", secuencia);
            return StatusCode(500, new { ok = false, mensaje = "No se pudo deshacer el reparto. Actualice la consulta y vuelva a intentar." });
        }
    }
}
