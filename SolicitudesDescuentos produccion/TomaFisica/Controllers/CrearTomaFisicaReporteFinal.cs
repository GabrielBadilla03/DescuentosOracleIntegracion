using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    // Excel muestra el separador de "0.####" incluso en algunos enteros.
    // Elegir el formato por valor, conservando las celdas numéricas y los signos.
    private static string FormatoCantidadDiferencias(decimal cantidad, bool diferencia = false)
    {
        var formato = cantidad == decimal.Truncate(cantidad) ? "0" : "0.####";
        return diferencia ? "+" + formato + ";-" + formato + ";0" : formato;
    }

    private async Task<IActionResult> ExportarDiferenciasFinalesAsync(INV_TOMAFI toma,
        List<ComparacionExcel> filas, CancellationToken ct)
    {
        var tipo = Normalizar(toma.TIPO);
        var usa2 = tipo is "2" or "3";
        var usa3 = tipo is "3" or "4";
        var tareas = await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.FECHA_CONTEO != null)
            .OrderBy(x => x.COD_ARTICULO).ThenBy(x => x.LOCALIZA).ToListAsync(ct);
        var revisados = tareas.Select(x=>Normalizar(x.COD_ARTICULO)).ToHashSet(StringComparer.Ordinal);
        using var libro = new XLWorkbook();
        var hoja = libro.Worksheets.Add("Diferencias finales");
        var columnas = new List<string> { "CODIGO", "DESCRIPCION", "CANT FINAL", "T1" };
        if (usa2) columnas.Add("T2");
        if (usa3) columnas.Add("VERIFICACION");
        columnas.Add(usa3 ? "DIF T1 - VERIFICACION" : "DIF T1 - T2");
        columnas.Add(usa3 ? "DIF FINAL - VERIFICACION" : usa2 ? "DIF FINAL - T2" : "DIF FINAL - T1");
        if (!usa2 && !usa3) columnas.RemoveAt(columnas.Count - 2);
        for (var c = 0; c < columnas.Count; c++) hoja.Cell(1,c+1).Value = columnas[c];
        var encabezado = hoja.Range(1,1,1,columnas.Count);
        encabezado.Style.Font.Bold = true;
        encabezado.Style.Font.FontColor = XLColor.White;
        encabezado.Style.Fill.BackgroundColor = XLColor.DarkRed;
        hoja.Column(1).Style.NumberFormat.Format = "@";
        hoja.Column(1).Width = 22; hoja.Column(2).Width = 58;
        for (var c = 3; c <= columnas.Count; c++) {
            hoja.Column(c).Width = c >= columnas.Count-1 ? 27 : 18;
            hoja.Column(c).Style.NumberFormat.Format = "0";
        }
        var i = 2;
        foreach (var fila in filas)
        {
            decimal? referencia = usa3 ? fila.Verificacion : usa2 ? fila.Conteo2 : fila.Conteo1;
            decimal? difT1 = fila.Conteo1 - referencia, difFinal = fila.CantidadFinal - referencia;
            if (!fila.Diferente && !revisados.Contains(fila.Codigo) && (!difT1.HasValue || difT1.Value == 0m) &&
                (!difFinal.HasValue || difFinal.Value == 0m)) continue;
            var c = 1;
            hoja.Cell(i,c++).Value = CodigoExportadoFinal(fila.Codigo, fila.TipoInventario);
            hoja.Cell(i,c++).Value = fila.Descripcion;
            void Cantidad(decimal? cantidad, bool diferencia = false)
            {
                var celda = hoja.Cell(i,c++);
                if (!cantidad.HasValue) return;
                celda.Value = (double)cantidad.Value;
                celda.Style.NumberFormat.Format = FormatoCantidadDiferencias(cantidad.Value, diferencia);
                if (diferencia)
                {
                    if(cantidad.Value!=0) celda.Style.Font.FontColor = cantidad.Value < 0 ? XLColor.DarkRed : XLColor.DarkGreen;
                }
            }
            Cantidad(fila.CantidadFinal); Cantidad(fila.Conteo1);
            if (usa2) Cantidad(fila.Conteo2);
            if (usa3) Cantidad(fila.Verificacion);
            if (usa2 || usa3) Cantidad(difT1,true);
            Cantidad(difFinal,true);
            i++;
        }
        hoja.SheetView.FreezeRows(1);
        if (i>2) hoja.Range(1,1,i-1,columnas.Count).SetAutoFilter();
        var notas = libro.Worksheets.Add("Criterios");
        notas.Cell(1,1).Value = "Toma " + toma.SECUENCIA + " aplicada";
        notas.Cell(2,1).Value = "CANT FINAL = suma de CAN_EXISTE. T1/T2/Excel = cantidades vigentes al aplicar.";
        notas.Cell(3,1).Value = "Diferencias con signo: cantidad menos referencia. Positivo = mayor, negativo = menor.";
        notas.Cell(4,1).Value = "Referencia: Excel si aplica; si no, T2 o T1. Sin referencia, celda vacía.";
        notas.Cell(5,1).Value = "Incluye diferencias vigentes y artículos con reconteos asignados completados.";
        notas.Cell(6,1).Value = "Código: PRODUCTO TERMINADO con guion tras los dos primeros caracteres; otros tipos con ceros iniciales hasta mínimo 9 caracteres.";
        notas.Column(1).Width = 110;
        if(tareas.Count>0)
        {
            var tiposArticulo = (await CatalogoExcelAsync(ct)).GroupBy(x=>x.Codigo)
                .ToDictionary(g=>g.Key,g=>g.First().TipoInventario);
            var auditoria=libro.Worksheets.Add("Reconteos");
            var titulos=new List<string>{"CODIGO","LOCALIZACION","USUARIO ORIGINAL","USUARIO RECONTEO","ETAPA","T1 ANTES"};
            if(usa2)titulos.Add("T2 ANTES");
            if(usa3)titulos.Add("VERIFICACION ANTES");
            titulos.Add("CANTIDAD RECONTADA");
            for(int c=0;c<titulos.Count;c++)auditoria.Cell(1,c+1).Value=titulos[c];
            auditoria.Range(1,1,1,titulos.Count).Style.Font.Bold=true;
            auditoria.Range(1,1,1,titulos.Count).Style.Fill.BackgroundColor=XLColor.LightGray;
            auditoria.Column(1).Style.NumberFormat.Format="@";
            int r=2;
            foreach(var t in tareas)
            {
                int c=1;
                tiposArticulo.TryGetValue(Normalizar(t.COD_ARTICULO),out var tipoArticulo);
                auditoria.Cell(r,c++).Value=CodigoExportadoFinal(t.COD_ARTICULO,tipoArticulo);
                auditoria.Cell(r,c++).Value=t.LOCALIZA_RESULTADO??t.LOCALIZA;
                auditoria.Cell(r,c++).Value=t.USUARIO_ORIGINAL??"";
                auditoria.Cell(r,c++).Value=t.COD_USUARIO;
                auditoria.Cell(r,c++).Value="T"+t.MODO;
                void Valor(decimal? v)
                {
                    var celda=auditoria.Cell(r,c++);
                    if (!v.HasValue) return;
                    celda.Value=(double)v.Value;
                    celda.Style.NumberFormat.Format=FormatoCantidadDiferencias(v.Value);
                }
                Valor(t.T1_ORIGINAL);if(usa2)Valor(t.T2_ORIGINAL);if(usa3)Valor(t.T3_ORIGINAL);Valor(t.CANTIDAD);
                r++;
            }
            auditoria.Columns(1,titulos.Count).Width=23;
            auditoria.SheetView.FreezeRows(1);
            auditoria.Range(1,1,r-1,titulos.Count).SetAutoFilter();
        }
        using var ms = new MemoryStream(); libro.SaveAs(ms);
        return File(ms.ToArray(),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Diferencias_finales_{toma.SECUENCIA}.xlsx");
    }
}
