using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.Data;
using TomaFisica.ModelsTomaFis;
using TomaFisica.Security;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    private sealed record UsuarioReparto(string Codigo, string Descripcion);
    private sealed record CandidatoReconteo(INV_DETTOMAFI Detalle, HashSet<string> Autores, bool AutorCompleto, string Modo, bool SinLocalizacion);
    private sealed record PlanReconteo(List<CandidatoReconteo> Candidatos, int SinUbicacion, int SinAutor);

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

    private async Task<PlanReconteo> PlanReconteoAsync(INV_TOMAFI toma, CancellationToken ct)
    {
        var diferencias = (await CompararExcelAsync(toma, ct)).Where(x => x.Diferente).ToList();
        var codigos = diferencias.Select(x => x.Codigo).ToHashSet(StringComparer.Ordinal);
        var filas = (await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.COD_LOTE == LotePredeterminado).ToListAsync(ct))
            .Where(x => codigos.Contains(Normalizar(x.COD_ARTICULO))).ToList();
        var auditados = await _context.Set<AutorConteoAuditado>().AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && (x.MODO == "1" || x.MODO == "2")).ToListAsync(ct);
        var audit = auditados.GroupBy(x => (Normalizar(x.COD_ARTICULO), Normalizar(x.LOCALIZA)))
            .ToDictionary(g => g.Key, g => g.ToList());
        var usa2 = Normalizar(toma.TIPO) is "2" or "3";
        var reconteos = await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x=>x.SECUENCIA==toma.SECUENCIA && x.FECHA_CONTEO.HasValue).ToListAsync(ct);
        var autoresReconteo = reconteos.GroupBy(x=>(Normalizar(x.COD_ARTICULO),Normalizar(x.LOCALIZA_RESULTADO ?? x.LOCALIZA)))
            .ToDictionary(g=>g.Key,g=>g.Select(x=>Normalizar(x.COD_USUARIO)).ToHashSet());
        var candidatos = new List<CandidatoReconteo>();
        var articulosFisicos=filas.Where(x=>EsFilaFisica(x.LOCALIZA,x.CONTEO1,x.CONTEO2))
            .Select(x=>Normalizar(x.COD_ARTICULO)).ToHashSet();
        var auxiliaresPorArticulo=filas.Where(x=>!EsFilaFisica(x.LOCALIZA,x.CONTEO1,x.CONTEO2)&&x.CONTEO3.HasValue)
            .GroupBy(x=>Normalizar(x.COD_ARTICULO))
            .ToDictionary(g=>g.Key,g=>g.OrderBy(x=>x.LOCALIZA,StringComparer.Ordinal).First());
        int sinUbicacion = 0, sinAutor = 0;
        foreach (var d in filas)
        {
            var fisica = EsFilaFisica(d.LOCALIZA,d.CONTEO1,d.CONTEO2);
            // Solo un encargo de búsqueda por artículo sin detalle físico.
            if (!fisica && (articulosFisicos.Contains(Normalizar(d.COD_ARTICULO)) ||
                !auxiliaresPorArticulo.TryGetValue(Normalizar(d.COD_ARTICULO),out var auxiliar) ||
                !ReferenceEquals(d,auxiliar))) continue;
            var sinLocalizacion = !fisica;
            if(sinLocalizacion) sinUbicacion++;
            // No simular T2 con la misma lectura: T1 pendiente tiene prioridad.
            var modo = !d.CONTEO1.HasValue ? "1" : usa2 ? "2" : "1";
            audit.TryGetValue((Normalizar(d.COD_ARTICULO),Normalizar(d.LOCALIZA)),out var historial);
            historial ??= new List<AutorConteoAuditado>();
            var autores = historial.Select(x => Normalizar(x.USUARIO)).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
            var original = Normalizar(d.COD_USUARIO);
            if (original.Length > 0) autores.Add(original);
            if(autoresReconteo.TryGetValue((Normalizar(d.COD_ARTICULO),Normalizar(d.LOCALIZA)),out var otros))
                autores.UnionWith(otros);
            var t1Conocido = !d.CONTEO1.HasValue || original.Length > 0 || historial.Any(x => x.MODO == "1" &&
                Normalizar(x.USUARIO).Length > 0 && (Normalizar(x.TIPO_OPERACION) is "" or "CONTEO"));
            // Para T2 histórico solo la auditoría permite conocer el segundo autor.
            var t2Conocido = !d.CONTEO2.HasValue || historial.Any(x => x.MODO == "2" &&
                Normalizar(x.USUARIO).Length > 0 && (Normalizar(x.TIPO_OPERACION) is "" or "CONTEO"));
            bool conocido = t1Conocido && t2Conocido;
            if (!conocido) sinAutor++;
            candidatos.Add(new CandidatoReconteo(d,autores,conocido,modo,sinLocalizacion));
        }
        return new PlanReconteo(candidatos,sinUbicacion,sinAutor);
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
        var plan=await PlanReconteoAsync(toma,ct);
        var seleccion=participantes.Select(Normalizar).ToHashSet();
        var total=plan.Candidatos.Count;
        var conteo=plan.Candidatos.GroupBy(x=>Normalizar(x.Detalle.COD_USUARIO))
            .ToDictionary(g=>g.Key,g=>g.Count());
        var estadisticas=conteo.Where(x=>x.Key.Length>0).OrderByDescending(x=>x.Value)
            .Select(x=>new { usuario=x.Key, cantidad=x.Value, porcentaje=total==0?0m:Math.Round(100m*x.Value/total,1),
                alerta=total>0 && 100m*x.Value/total>=30m }).ToList();
        var clavesTareas=tareas.Select(x=>(Normalizar(x.COD_ARTICULO),Normalizar(x.LOCALIZA_RESULTADO??x.LOCALIZA),x.MODO)).ToHashSet();
        var sinAsignar=plan.Candidatos.Where(x=>!clavesTareas.Contains((Normalizar(x.Detalle.COD_ARTICULO),Normalizar(x.Detalle.LOCALIZA),x.Modo)))
            .Select(x=>new {articulo=x.Detalle.COD_ARTICULO,localiza=x.SinLocalizacion?"Sin localizar":x.Detalle.LOCALIZA,
                motivo=!x.AutorCompleto?"Autor original no comprobable":
                    !usuarios.Any(u=>seleccion.Contains(Normalizar(u.Codigo))&&!x.Autores.Contains(Normalizar(u.Codigo)))?
                    "No hay participante distinto de los autores":"Pendiente de reparto"}).ToList();
        var resumen=await ObtenerResumenConteosAsync(toma,ct);
        return Json(new {ok=true, estado=Normalizar(toma.ESTADO), total, plan.SinUbicacion, plan.SinAutor, sinAsignar,
            listo=Normalizar(toma.ESTADO)=="L" &&
                (!RequiereVerificacionExcel(Normalizar(toma.TIPO)) || resumen.VerificacionCargada),
            usuarios=usuarios.Select(x=>new {codigo=x.Codigo,descripcion=x.Descripcion,
                seleccionado=seleccion.Contains(Normalizar(x.Codigo)),
                asignadas=tareas.Count(t=>Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo)),
                completas=tareas.Count(t=>Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo)&&t.FECHA_CONTEO.HasValue)}),
            estadisticas, pendientes=tareas.Count(x=>!x.FECHA_CONTEO.HasValue), completas=tareas.Count(x=>x.FECHA_CONTEO.HasValue),
            tareas=tareas.OrderBy(x=>x.COD_USUARIO).ThenBy(x=>x.LOCALIZA).ThenBy(x=>x.COD_ARTICULO)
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
                plan=await PlanReconteoAsync(toma,ct);
                var completas=tareas.Where(x=>x.FECHA_CONTEO.HasValue).ToList();
                var terminadas=completas.Select(x=>(Normalizar(x.COD_ARTICULO),Normalizar(x.LOCALIZA_RESULTADO??x.LOCALIZA),x.MODO)).ToHashSet();
                var carga=elegidos.ToDictionary(x=>x.Codigo,x=>completas.Count(t=>Normalizar(t.COD_USUARIO)==Normalizar(x.Codigo)));
                var candidatos=plan.Candidatos.Where(x=>!terminadas.Contains((Normalizar(x.Detalle.COD_ARTICULO),Normalizar(x.Detalle.LOCALIZA),x.Modo)))
                    .Select(x=>new { Candidato=x, Elegibles=elegidos.Where(u=>x.AutorCompleto && !x.Autores.Contains(Normalizar(u.Codigo))).Select(u=>u.Codigo).ToList() })
                    .OrderBy(x=>x.Elegibles.Count).ThenBy(x=>x.Candidato.Detalle.LOCALIZA).ThenBy(x=>x.Candidato.Detalle.COD_ARTICULO).ToList();
                sinAsignar=candidatos.Count(x=>x.Elegibles.Count==0);
                // No publicar un reparto parcial ni incorporar usuarios que el administrador no eligió.
                if(sinAsignar>0)
                    return Conflict(new {ok=false,mensaje=$"Hay {sinAsignar} líneas sin participante elegible. Agregue usuarios distintos de sus autores o revise el historial. No se modificó el reparto anterior.",sinAsignar});
                var asignaciones=EquilibrarReparto(candidatos.Select(x=>x.Elegibles).ToList(),carga);
                for(int i=0;i<candidatos.Count;i++)
                {
                    var d=candidatos[i].Candidato.Detalle;
                    nuevas.Add(new INV_TOMA_DIF_ASIG {
                        ID_ASIGNACION=Guid.NewGuid().ToString("D"),SECUENCIA=secuencia,COD_LOTE=LotePredeterminado,
                        COD_ARTICULO=d.COD_ARTICULO,LOCALIZA=d.LOCALIZA,COD_USUARIO=asignaciones[i],
                        USUARIO_ORIGINAL=d.COD_USUARIO,MODO=candidatos[i].Candidato.Modo,
                        T1_ORIGINAL=d.CONTEO1,T2_ORIGINAL=d.CONTEO2,T3_ORIGINAL=d.CONTEO3,FECHA_ASIG=DateTime.Now});
                }
                // No destruir reparto previo si no se pudo generar ningún trabajo nuevo.
                if(nuevas.Count==0 && (sinAsignar>0 || plan.SinUbicacion>0 || tareas.Any(x=>!x.FECHA_CONTEO.HasValue)))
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
            return Json(new {ok=true,asignadas=nuevas.Count,sinAsignar,
                mensaje=generar?$"Reparto generado: {nuevas.Count} líneas nuevas; {sinAsignar} sin usuario elegible; {plan!.SinUbicacion} artículos para localizar (incluidos en el reparto).": "Usuarios de la toma guardados."});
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

    // Asignación inicial de menor carga. Luego buscar caminos de reasignación
    // para reducir desequilibrios sin violar ninguna restricción de autor.
    // Cada camino reduce estrictamente la suma de cuadrados de cargas.
    private static string[] EquilibrarReparto(List<List<string>> elegibles, Dictionary<string,int> carga)
    {
        var asignadas=new string[elegibles.Count];
        var porUsuario=carga.Keys.ToDictionary(u=>u,u=>new HashSet<int>());
        for(int i=0;i<elegibles.Count;i++)
        {
            var u=elegibles[i].OrderBy(x=>carga[x]).ThenBy(x=>x,StringComparer.Ordinal).First();
            asignadas[i]=u;porUsuario[u].Add(i);carga[u]++;
        }
        bool movido;
        do
        {
            movido=false;
            foreach(var origen in carga.Keys.OrderByDescending(x=>carga[x]).ThenBy(x=>x,StringComparer.Ordinal).ToList())
            {
                var cola=new Queue<string>();
                var visitados=new HashSet<string>(StringComparer.Ordinal){origen};
                var previo=new Dictionary<string,(string Usuario,int Linea)>(StringComparer.Ordinal);
                cola.Enqueue(origen);
                string? destino=null;
                while(cola.Count>0 && destino==null)
                {
                    var u=cola.Dequeue();
                    foreach(var linea in porUsuario[u].OrderBy(x=>x))
                    {
                        foreach(var v in elegibles[linea].OrderBy(x=>carga[x]).ThenBy(x=>x,StringComparer.Ordinal))
                        {
                            if(!visitados.Add(v))continue;
                            previo[v]=(u,linea);
                            if(carga[origen]-carga[v]>=2){destino=v;break;}
                            cola.Enqueue(v);
                        }
                        if(destino!=null)break;
                    }
                }
                if(destino==null)continue;
                var actual=destino;
                while(actual!=origen)
                {
                    var paso=previo[actual];
                    porUsuario[paso.Usuario].Remove(paso.Linea);
                    porUsuario[actual].Add(paso.Linea);
                    asignadas[paso.Linea]=actual;
                    actual=paso.Usuario;
                }
                carga[origen]--;carga[destino]++;
                movido=true;break;
            }
        }while(movido);
        return asignadas;
    }

}

