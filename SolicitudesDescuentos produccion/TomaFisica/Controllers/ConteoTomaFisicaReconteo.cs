using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class ConteoTomaFisicaController
{
    private async Task<IActionResult> PrepararReconteoCiegoAsync(INV_TOMAFI toma, INV_BODEGA bodega,
        string usuario, CancellationToken ct)
    {
        var user=Normalizar(usuario);
        var asignadas=await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x=>x.SECUENCIA==toma.SECUENCIA && x.COD_USUARIO.Trim().ToUpper()==user)
            .OrderBy(x=>x.LOCALIZA).ThenBy(x=>x.COD_ARTICULO).ToListAsync(ct);
        if(!await _context.Set<INV_TOMA_USUARIO>().AsNoTracking().AnyAsync(x=>
            x.SECUENCIA==toma.SECUENCIA&&x.COD_USUARIO.Trim().ToUpper()==user&&x.ACTIVO=="S",ct))
            return Forbid();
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
            localizaciones=asignadas.Select(x=>Normalizar(x.LOCALIZA)).Distinct().ToList(),
            detalles=Array.Empty<object>(),origenes=Array.Empty<object>(),batches=Array.Empty<object>(),
            asignaciones=asignadas.Select(x=>new {idAsignacion=x.ID_ASIGNACION,articulo=Normalizar(x.COD_ARTICULO),
                localiza=Normalizar(x.LOCALIZA),completa=x.FECHA_CONTEO.HasValue}).ToList()});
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
            if(Normalizar(op.Modo)!=tarea.MODO || Normalizar(op.Localiza)!=Normalizar(tarea.LOCALIZA)||
                Normalizar(op.CodigoArticulo)!=Normalizar(tarea.COD_ARTICULO))
                return Conflict(new {ok=false,mensaje="La operación no coincide con la asignación."});
            if(tarea.FECHA_CONTEO.HasValue)
                return tarea.ID_OPERACION==envio&&tarea.CANTIDAD==cantidad
                    ? Json(new {ok=true,repetido=true,mensaje="Reconteo ya confirmado."})
                    : Conflict(new {ok=false,mensaje="La asignación ya fue completada."});
            var validacion=await ObtenerTomaValidaAsync(op.Secuencia,tarea.MODO,ct,permitirReconteo:true);
            if(!validacion.Ok)return Conflict(new {ok=false,mensaje=validacion.Mensaje});
            var activos=await _context.Set<INV_TOMA_USUARIO>().AnyAsync(x=>x.SECUENCIA==op.Secuencia&&
                x.COD_USUARIO==tarea.COD_USUARIO&&x.ACTIVO=="S",ct);
            if(!activos)return Conflict(new {ok=false,mensaje="El usuario ya no participa en esta toma."});
            var codigo=Normalizar(tarea.COD_ARTICULO);var loc=Normalizar(tarea.LOCALIZA);
            await BloquearDetalleAsync(op.Secuencia,loc,codigo,ct);
            var detalle=await _context.INV_DETTOMAFIs.SingleOrDefaultAsync(x=>x.SECUENCIA==op.Secuencia&&
                x.COD_LOTE==tarea.COD_LOTE&&x.COD_ARTICULO==tarea.COD_ARTICULO&&x.LOCALIZA==tarea.LOCALIZA,ct);
            if(detalle==null||detalle.CONTEO1!=tarea.T1_ORIGINAL||detalle.CONTEO2!=tarea.T2_ORIGINAL||
                detalle.CONTEO3!=tarea.T3_ORIGINAL||Normalizar(detalle.COD_USUARIO)!=Normalizar(tarea.USUARIO_ORIGINAL)||
                Normalizar(detalle.COD_USUARIO)==Normalizar(usuario))
                return Conflict(new {ok=false,mensaje="La línea original cambió o ya no es elegible. Consulte al administrador."});
            var user=Normalizar(usuario);
            if(await _context.Set<AutorConteoAuditado>().AnyAsync(x=>x.SECUENCIA==op.Secuencia&&
                x.COD_ARTICULO.Trim().ToUpper()==codigo&&x.LOCALIZA.Trim().ToUpper()==loc&&
                x.USUARIO.Trim().ToUpper()==user&&(x.MODO=="1"||x.MODO=="2"),ct))
                return Conflict(new {ok=false,mensaje="No puede recontar una línea que ya registró."});
            if(tarea.MODO=="1")detalle.CONTEO1=cantidad;
            else if(tarea.MODO=="2")detalle.CONTEO2=cantidad;
            else return Conflict(new {ok=false,mensaje="Etapa inválida."});
            // Conservar COD_USUARIO, CONTEO3, CAN_EXISTE, origen, batch.
            tarea.CANTIDAD=cantidad;tarea.ID_OPERACION=envio;tarea.FECHA_CONTEO=DateTime.Now;
            await _context.SaveChangesAsync(ct);await tx.CommitAsync(ct);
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
