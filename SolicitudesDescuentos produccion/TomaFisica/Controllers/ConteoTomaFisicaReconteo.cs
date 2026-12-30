using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.ModelsTomaFis;
using TomaFisica.Services;

namespace TomaFisica.Controllers;

public partial class ConteoTomaFisicaController
{
    private static bool RequiereLocalizar(INV_TOMA_DIF_ASIG tarea) =>
        !tarea.T1_ORIGINAL.HasValue && !tarea.T2_ORIGINAL.HasValue &&
        (Normalizar(tarea.LOCALIZA) is "001" or "999");

    private async Task<IActionResult> PrepararReconteoCiegoAsync(INV_TOMAFI toma, INV_BODEGA bodega,
        string usuario, CancellationToken ct)
    {
        var user=Normalizar(usuario);
        var asignadas=await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x=>x.SECUENCIA==toma.SECUENCIA && x.COD_USUARIO.Trim().ToUpper()==user)
            .OrderBy(x=>x.LOCALIZA).ThenBy(x=>x.COD_ARTICULO).ToListAsync(ct);
        if(!await _context.Set<INV_TOMA_USUARIO>().AsNoTracking().AnyAsync(x=>
            x.SECUENCIA==toma.SECUENCIA&&x.COD_USUARIO.Trim().ToUpper()==user&&x.ACTIVO=="S",ct))
            return StatusCode(403,new {ok=false,mensaje="Esta toma ya tiene reparto y usted no participa."});
        var modo=Normalizar(toma.TIPO) is "2" or "3"?"2":"1";
        var codigos=asignadas.Select(x=>Normalizar(x.COD_ARTICULO)).ToHashSet();
        var master=await _context.INV_ARTICULOs.AsNoTracking()
            .Select(x=>new {x.COD_ARTICULO,x.DESCRIPCION,x.MEDIDA,x.MULTIPLOCAJA}).ToListAsync(ct);
        var articulos=master.Where(x=>codigos.Contains(Normalizar(x.COD_ARTICULO)))
            .Select(x=>new {codigo=Normalizar(x.COD_ARTICULO),descripcion=x.DESCRIPCION?.Trim()??"",medida=x.MEDIDA?.Trim()??"",multiploCaja=x.MULTIPLOCAJA}).ToList();
        var cia=Normalizar(toma.COD_CIA);
        var barras=await _context.INV_ARTIC_CODBARs.AsNoTracking().Where(x=>x.COD_CIA.Trim()==cia)
            .Select(x=>new {x.COD_ARTICULO,x.COD_BARRAS}).ToListAsync(ct);
        // Nunca enviar las cantidades originales, ni siquiera como campos ocultos.
        return Json(new {ok=true,version=1,preparadoEn=DateTime.UtcNow,usuario,cia,sucursal=ObtenerCodSucursal(),
            secuencia=toma.SECUENCIA,modo,tipoToma=Normalizar(toma.TIPO),reconteoCiego=true,
            bodega=Normalizar(toma.COD_BODEGA),descripcionBodega=bodega.DES_BODEGA?.Trim()??"",
            articulos,codigos=barras.Where(x=>codigos.Contains(Normalizar(x.COD_ARTICULO)))
                .Select(x=>new {articulo=Normalizar(x.COD_ARTICULO),barras=Normalizar(x.COD_BARRAS)}).ToList(),
            localizaciones=asignadas.Where(x=>!RequiereLocalizar(x)||x.FECHA_CONTEO.HasValue)
                .Select(x=>Normalizar(x.LOCALIZA_RESULTADO??x.LOCALIZA)).Distinct().ToList(),
            detalles=Array.Empty<object>(),origenes=Array.Empty<object>(),batches=Array.Empty<object>(),
            asignaciones=asignadas.Select(x=>new {idAsignacion=x.ID_ASIGNACION,articulo=Normalizar(x.COD_ARTICULO),
                localiza=RequiereLocalizar(x)&&!x.FECHA_CONTEO.HasValue?"":Normalizar(x.LOCALIZA_RESULTADO??x.LOCALIZA),
                requiereLocalizacion=RequiereLocalizar(x)&&!x.FECHA_CONTEO.HasValue,
                modo=x.MODO,completa=x.FECHA_CONTEO.HasValue}).ToList()});
    }

    // Solo se consulta el artículo completo si el asignado ya intervino en esta línea.
    // Nunca aceptar una excepción declarada por el dispositivo.
    private async Task<bool> TodosContaronAsync(INV_TOMA_DIF_ASIG tarea, string tipo, CancellationToken ct)
    {
        var codigo = Normalizar(tarea.COD_ARTICULO);
        var activos = await _context.Set<INV_TOMA_USUARIO>().AsNoTracking()
            .Where(x => x.SECUENCIA == tarea.SECUENCIA && x.ACTIVO == "S").Select(x => x.COD_USUARIO).ToListAsync(ct);
        var filas = await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == tarea.SECUENCIA && x.COD_LOTE == tarea.COD_LOTE &&
                x.COD_ARTICULO.Trim().ToUpper() == codigo).ToListAsync(ct);
        var auditoria = await _context.Set<AutorConteoAuditado>().AsNoTracking()
            .Where(x => x.SECUENCIA == tarea.SECUENCIA && x.COD_ARTICULO.Trim().ToUpper() == codigo &&
                (x.MODO == "1" || x.MODO == "2")).ToListAsync(ct);
        var completas = await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x => x.SECUENCIA == tarea.SECUENCIA && x.COD_LOTE == tarea.COD_LOTE &&
                x.COD_ARTICULO.Trim().ToUpper() == codigo && x.FECHA_CONTEO.HasValue).ToListAsync(ct);
        var plan = RepartoPorArticulo.Preparar(filas, auditoria, completas, activos, Normalizar(tipo) is "2" or "3");
        return plan.Articulos.Any(a => a.TodosContaron && a.Lineas.Any(l =>
            l.Modo == tarea.MODO && Normalizar(l.Detalle.LOCALIZA) == Normalizar(tarea.LOCALIZA)));
    }

    private async Task<IActionResult> SincronizarReconteoCiegoAsync(OperacionConteoOffline op, string usuario,
        ILogger<ConteoTomaFisicaController> logger,CancellationToken ct)
    {
        if(!Guid.TryParse(op.IdAsignacion,out var asignacion)||!Guid.TryParse(op.IdOperacion,out var operacion)||
            op.Secuencia<=0||!TryParseCantidad(op.Cantidad,out var cantidad)||cantidad<0||
            cantidad>=10000000000m||decimal.Round(cantidad,4)!=cantidad)
            return BadRequest(new {ok=false,mensaje="Reconteo inválido."});
        var id=asignacion.ToString("D");var envio=operacion.ToString("D");
        try
        {
            await using var tx=await _context.Database.BeginTransactionAsync(ct);
            if(!await BloquearTomaAsync(op.Secuencia,ct))return NotFound(new {ok=false,mensaje="La toma no existe."});
            var tarea=await _context.Set<INV_TOMA_DIF_ASIG>().SingleOrDefaultAsync(x=>
                x.ID_ASIGNACION==id&&x.SECUENCIA==op.Secuencia,ct);
            if(tarea==null||Normalizar(tarea.COD_USUARIO)!=Normalizar(usuario))
                return Conflict(new {ok=false,mensaje="La asignación no está disponible para este usuario. Descargue la toma nuevamente."});
            var localizar=RequiereLocalizar(tarea);
            var destino=Normalizar(op.Localiza);
            if(Normalizar(op.Modo)!=tarea.MODO || Normalizar(op.CodigoArticulo)!=Normalizar(tarea.COD_ARTICULO) ||
                (!localizar && destino!=Normalizar(tarea.LOCALIZA)))
                return Conflict(new {ok=false,mensaje="La operación no coincide con la asignación."});
            if(tarea.FECHA_CONTEO.HasValue)
                return tarea.ID_OPERACION==envio&&tarea.CANTIDAD==cantidad&&destino==Normalizar(tarea.LOCALIZA_RESULTADO??tarea.LOCALIZA)
                    ? Json(new {ok=true,repetido=true,mensaje="Reconteo ya confirmado."})
                    : Conflict(new {ok=false,mensaje="La asignación ya fue completada."});
            var validacion=await ObtenerTomaValidaAsync(op.Secuencia,tarea.MODO,ct,permitirReconteo:true);
            if(!validacion.Ok)return Conflict(new {ok=false,mensaje=validacion.Mensaje});
            var activos=await _context.Set<INV_TOMA_USUARIO>().AnyAsync(x=>x.SECUENCIA==op.Secuencia&&
                x.COD_USUARIO==tarea.COD_USUARIO&&x.ACTIVO=="S",ct);
            if(!activos)return Conflict(new {ok=false,mensaje="El usuario ya no participa en esta toma."});
            var codigo=Normalizar(tarea.COD_ARTICULO);var loc=Normalizar(tarea.LOCALIZA);
            if(localizar)
            {
                if(destino.Length==0||destino=="999")
                    return BadRequest(new {ok=false,mensaje="Indique una localización física válida, distinta de 999."});
                var validaLoc=await ValidarLocalizacionAsync(validacion.Toma!,destino,ct);
                if(!validaLoc.Ok)return BadRequest(new {ok=false,mensaje=validaLoc.Mensaje});
            }
            await BloquearDetalleAsync(op.Secuencia,loc,codigo,ct);
            var detalle=await _context.INV_DETTOMAFIs.SingleOrDefaultAsync(x=>x.SECUENCIA==op.Secuencia&&
                x.COD_LOTE==tarea.COD_LOTE&&x.COD_ARTICULO==tarea.COD_ARTICULO&&x.LOCALIZA==tarea.LOCALIZA,ct);
            if(detalle==null||detalle.CONTEO1!=tarea.T1_ORIGINAL||detalle.CONTEO2!=tarea.T2_ORIGINAL||
                detalle.CONTEO3!=tarea.T3_ORIGINAL||Normalizar(detalle.COD_USUARIO)!=Normalizar(tarea.USUARIO_ORIGINAL))
                return Conflict(new {ok=false,mensaje="La línea original cambió. Consulte al administrador."});
            var user=Normalizar(usuario);
            var esAutor = Normalizar(detalle.COD_USUARIO) == user ||
                await _context.Set<AutorConteoAuditado>().AnyAsync(x=>x.SECUENCIA==op.Secuencia&&
                    x.COD_ARTICULO.Trim().ToUpper()==codigo&&x.LOCALIZA.Trim().ToUpper()==loc&&
                    x.USUARIO.Trim().ToUpper()==user&&(x.MODO=="1"||x.MODO=="2"),ct) ||
                await _context.Set<INV_TOMA_DIF_ASIG>().AnyAsync(x=>x.SECUENCIA==op.Secuencia&&
                    x.COD_LOTE==tarea.COD_LOTE&&x.COD_ARTICULO.Trim().ToUpper()==codigo&&x.FECHA_CONTEO.HasValue&&
                    x.COD_USUARIO.Trim().ToUpper()==user&&(x.LOCALIZA_RESULTADO??x.LOCALIZA).Trim().ToUpper()==loc,ct);
            // Temporal para recuperar los reconteos de la toma 2. El servidor ya comprobó
            // la asignación pendiente, el participante activo y los datos originales.
            var excepcionTemporal = false;
            if (esAutor && !await TodosContaronAsync(tarea, validacion.Toma!.TIPO, ct))
            {
                excepcionTemporal = tarea.SECUENCIA == 2 && Normalizar(tarea.USUARIO_ORIGINAL) == user;
                if (!excepcionTemporal)
                    return Conflict(new {ok=false,mensaje="La línea es propia y hay participantes sin conteo del artículo o falta verificar el historial. Revise el reparto."});
            }
            if(tarea.MODO=="2"&&!detalle.CONTEO1.HasValue)
                return Conflict(new {ok=false,mensaje="Primero debe completarse Conteo 1."});
            var anterior=tarea.MODO=="1"?detalle.CONTEO1:detalle.CONTEO2;
            if(localizar && destino!=loc)
            {
                // No cambiar una clave rastreada por EF: mover los datos a una
                // nueva fila sin duplicar CONTEO3 ni sobrescribir otra captura.
                await BloquearDetalleAsync(op.Secuencia,destino,codigo,ct);
                if(await _context.INV_DETTOMAFIs.AnyAsync(x=>x.SECUENCIA==op.Secuencia&&x.COD_LOTE==tarea.COD_LOTE&&
                    x.COD_ARTICULO.Trim().ToUpper()==codigo&&x.LOCALIZA.Trim().ToUpper()==destino,ct))
                    return Conflict(new {ok=false,mensaje="Ya existe un detalle de este artículo en la ubicación encontrada. Consulte al administrador."});
                var nueva=new INV_DETTOMAFI{
                    SECUENCIA=detalle.SECUENCIA,COD_LOTE=detalle.COD_LOTE,COD_ARTICULO=detalle.COD_ARTICULO,LOCALIZA=destino,
                    CONTEO1=detalle.CONTEO1,CONTEO2=detalle.CONTEO2,CONTEO3=detalle.CONTEO3,COD_USUARIO=detalle.COD_USUARIO,
                    CAN_EXISTE=detalle.CAN_EXISTE,COSTO=detalle.COSTO,LOCAL1=detalle.LOCAL1,REPLICA1=detalle.REPLICA1,
                    ORIGEN=detalle.ORIGEN,BATCH=detalle.BATCH,FECHALOTE=detalle.FECHALOTE,RESERVA=detalle.RESERVA};
                _context.INV_DETTOMAFIs.Remove(detalle);
                _context.INV_DETTOMAFIs.Add(nueva);detalle=nueva;
            }
            RegistrarPrimerUsuarioConteo(detalle,usuario,tarea.MODO);
            if(tarea.MODO=="1")detalle.CONTEO1=cantidad;
            else if(tarea.MODO=="2")detalle.CONTEO2=cantidad;
            else return Conflict(new {ok=false,mensaje="Etapa inválida."});
            if(localizar)
            {
                await AsegurarLocalizacionAsync(validacion.Toma!,destino,ct);
                tarea.LOCALIZA_RESULTADO=destino;
            }
            // Registrar la primera captura de una etapa faltante, para que la
            // siguiente ronda pueda excluir a quien realmente la realizó.
            if(!anterior.HasValue)
                await AuditarConteoWebAsync(op.Secuencia,tarea.MODO,destino,codigo,usuario,cantidad,ct);
            // Conservar el usuario previo y el Excel; el nuevo autor queda en la asignación.
            tarea.CANTIDAD=cantidad;tarea.ID_OPERACION=envio;tarea.FECHA_CONTEO=DateTime.Now;
            await _context.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            if (excepcionTemporal)
                logger.LogWarning("Excepción temporal de reconteo propio confirmada en toma {Secuencia}, asignación {Asignacion}, operación {Operacion}, usuario {Usuario}, artículo {Articulo}, localización {Localiza}",
                    tarea.SECUENCIA, id, envio, user, codigo, destino);
            return Json(new {ok=true,mensaje="Reconteo sincronizado correctamente."});
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex) when(EsBloqueoTemporal(ex)){
            _context.ChangeTracker.Clear();return StatusCode(503,new {ok=false,codigo="BLOQUEO_TEMPORAL",mensaje="Toma ocupada. Reintente con el mismo identificador."});
        }
        catch(Exception ex){
            _context.ChangeTracker.Clear();logger.LogError(ex,"Error sincronizando reconteo {Asignacion}",id);
            return StatusCode(503,new {ok=false,mensaje="No se confirmó el reconteo. Reintente."});
        }
    }

    private async Task AuditarConteoWebAsync(int secuencia,string modo,string localiza,string codigo,
        string usuario,decimal cantidad,CancellationToken ct, decimal? cantidadAnterior = null)
    {
        var tx=_context.Database.CurrentTransaction??throw new InvalidOperationException("Falta transacción.");
        await using var cmd=(OracleCommand)_context.Database.GetDbConnection().CreateCommand();
        cmd.BindByName=true;cmd.Transaction=(OracleTransaction)tx.GetDbTransaction();
        cmd.CommandText=@"INSERT INTO TOMAFIS.INV_OFFLINE_SYNC
(ID_OPERACION,USUARIO,COD_CIA,COD_SUCURSAL,SECUENCIA,MODO,LOCALIZA,COD_ARTICULO,CANTIDAD,FECHA_ENVIO,TIPO_OPERACION,CANTIDAD_ANTERIOR)
VALUES (:id,:usuario,:cia,:sucursal,:secuencia,:modo,:localiza,:articulo,:cantidad,SYSDATE,:tipo,:anterior)";
        cmd.Parameters.Add("id",OracleDbType.Varchar2).Value=Guid.NewGuid().ToString("D");
        cmd.Parameters.Add("usuario",OracleDbType.Varchar2).Value=usuario;
        cmd.Parameters.Add("cia",OracleDbType.Varchar2).Value=ObtenerCodCia();
        cmd.Parameters.Add("sucursal",OracleDbType.Varchar2).Value=ObtenerCodSucursal();
        cmd.Parameters.Add("secuencia",OracleDbType.Int32).Value=secuencia;
        cmd.Parameters.Add("modo",OracleDbType.Varchar2).Value=modo;
        cmd.Parameters.Add("localiza",OracleDbType.Varchar2).Value=localiza;
        cmd.Parameters.Add("articulo",OracleDbType.Varchar2).Value=codigo;
        cmd.Parameters.Add("cantidad",OracleDbType.Decimal).Value=cantidad;
        cmd.Parameters.Add("tipo",OracleDbType.Varchar2).Value=cantidadAnterior.HasValue?"CORRECCION":"CONTEO";
        cmd.Parameters.Add("anterior",OracleDbType.Decimal).Value=cantidadAnterior.HasValue?(object)cantidadAnterior.Value:DBNull.Value;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
