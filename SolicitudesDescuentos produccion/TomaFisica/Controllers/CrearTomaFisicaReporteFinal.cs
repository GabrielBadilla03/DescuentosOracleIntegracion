using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    private async Task<IActionResult> ExportarDiferenciasFinalesAsync(INV_TOMAFI toma,
        List<ComparacionExcel> filas, CancellationToken ct)
    {
        var tipo = Normalizar(toma.TIPO);
        var usa2 = tipo is "2" or "3";
        var usa3 = tipo is "3" or "4";
        var revisados = (await _context.Set<INV_TOMA_DIF_ASIG>().AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.FECHA_CONTEO != null)
            .Select(x => x.COD_ARTICULO).ToListAsync(ct))
            .Select(Normalizar).ToHashSet(StringComparer.Ordinal);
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
            hoja.Column(c).Style.NumberFormat.Format = "0.####";
        }
        var i = 2;
        foreach (var fila in filas)
        {
            decimal? referencia = usa3 ? fila.Verificacion : usa2 ? fila.Conteo2 : fila.Conteo1;
            decimal? difT1 = fila.Conteo1 - referencia, difFinal = fila.CantidadFinal - referencia;
            if (!fila.Diferente && !revisados.Contains(fila.Codigo) && (!difT1.HasValue || difT1.Value == 0m) &&
                (!difFinal.HasValue || difFinal.Value == 0m)) continue;
            var c = 1;
            hoja.Cell(i,c++).Value = CodigoExportado(fila.Codigo);
            hoja.Cell(i,c++).Value = fila.Descripcion;
            void Cantidad(decimal? cantidad, bool diferencia = false)
            {
                var celda = hoja.Cell(i,c++);
                if (!cantidad.HasValue) return;
                celda.Value = (double)cantidad.Value;
                if (diferencia && cantidad.Value != 0)
                    celda.Style.Font.FontColor = cantidad.Value < 0 ? XLColor.DarkRed : XLColor.DarkGreen;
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
        notas.Column(1).Width = 110;
        using var ms = new MemoryStream(); libro.SaveAs(ms);
        return File(ms.ToArray(),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Diferencias_finales_{toma.SECUENCIA}.xlsx");
    }
}
