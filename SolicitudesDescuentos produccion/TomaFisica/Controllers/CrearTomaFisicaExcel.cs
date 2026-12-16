using System.Globalization;
using System.Data;
using System.IO.Compression;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Controllers;

public partial class CrearTomaFisicaController
{
    // COD_LOTE=001 no implica que LOCALIZA=001 sea una ubicación especial.
    // 999 se asigna únicamente si el artículo importado no tiene detalle previo.
    private const string LocalizacionSinRegistroExcel = "999";
    private static bool RequiereVerificacionExcel(string tipo) => tipo is "3" or "4";

    // Las antiguas importaciones crearon filas auxiliares 001 sin conteos físicos.
    // No exigir conteos para esas filas ni para las nuevas 999 de solo Excel.
    // Una cantidad presente (incluido cero) siempre identifica un registro físico.
    private static bool EsFilaFisica(string? localiza, decimal? conteo1, decimal? conteo2) =>
        conteo1.HasValue || conteo2.HasValue ||
        (Normalizar(localiza) != "001" && Normalizar(localiza) != LocalizacionSinRegistroExcel);

    // El Excel no distribuye cantidades por ubicación. Guardar el total una vez
    // en un detalle existente, prefiriendo un registro físico y un orden estable.
    private static INV_DETTOMAFI ElegirDetalleExistente(IEnumerable<INV_DETTOMAFI> filas) =>
        filas.OrderByDescending(x => EsFilaFisica(x.LOCALIZA, x.CONTEO1, x.CONTEO2))
            .ThenByDescending(x => x.CONTEO3.HasValue)
            .ThenBy(x => Normalizar(x.LOCALIZA), StringComparer.Ordinal)
            .ThenBy(x => x.LOCALIZA, StringComparer.Ordinal)
            .First();

    private async Task<bool> BloquearEncabezadoExcelAsync(int secuencia, CancellationToken ct)
    {
        var tx = _context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Se requiere una transacción.");
        await using var cmd = (OracleCommand)_context.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = (OracleTransaction)tx.GetDbTransaction();
        cmd.BindByName = true;
        cmd.CommandText = @"SELECT SECUENCIA FROM TOMAFIS.INV_TOMAFIS
WHERE SECUENCIA = :secuencia AND TRIM(COD_CIA) = :cia FOR UPDATE WAIT 20";
        cmd.Parameters.Add("secuencia", OracleDbType.Int32).Value = secuencia;
        cmd.Parameters.Add("cia", OracleDbType.Varchar2).Value = CodCiaFijo;
        return await cmd.ExecuteScalarAsync(ct) is not (null or DBNull);
    }

    private static string CodigoExcel(string? texto)
    {
        var codigo = Normalizar(texto);
        if (codigo.Length == 0) return "";
        var sinCeros = codigo.TrimStart('0');
        return sinCeros.Length == 0 ? "0" : sinCeros;
    }

    private static string CodigoExportado(string codigo) => CodigoExcel(codigo).PadLeft(9, '0');

    private static string CodigoExportadoFinal(string codigo, string? tipoInventario)
    {
        var valor = Normalizar(codigo);
        if (Normalizar(tipoInventario) != "PRODUCTO TERMINADO")
            return valor.PadLeft(9, '0');
        // No duplicar el guion cuando ya está inmediatamente después del prefijo.
        if (valor.Length <= 2 || valor[2] == '-') return valor;
        return valor.Insert(2, "-");
    }

    private sealed record FilaExcel(string Codigo, decimal Cantidad, string Referencia);
    private sealed record ArticuloExcel(string Codigo, string Descripcion, string Medida, string TipoInventario);
    private sealed record ComparacionExcel(string Codigo, string Descripcion, string Medida,
        decimal? Conteo1, decimal? Conteo2, decimal? Verificacion, decimal? CantidadFinal, bool Diferente,
        List<LineaDiferencia> Localizaciones, string TipoInventario);

    private static List<FilaExcel> LeerVerificacion(IReadOnlyList<IFormFile> archivos, CancellationToken ct)
    {
        if (archivos.Count == 0 || archivos.Count > 10)
            throw new InvalidDataException("Seleccione entre 1 y 10 archivos .xlsx.");
        const long maxBytes = 20L * 1024 * 1024;
        if (archivos.Sum(x => x.Length) > maxBytes)
            throw new InvalidDataException("Los archivos no pueden superar 20 MB en total.");
        var filas = new List<FilaExcel>();
        var conocidos = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archivo in archivos)
        {
            ct.ThrowIfCancellationRequested();
            var nombre = Path.GetFileName(archivo.FileName);
            if (!nombre.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || archivo.Length == 0)
                throw new InvalidDataException($"{nombre}: se requiere un archivo .xlsx válido.");
            using var memoria = new MemoryStream();
            archivo.CopyTo(memoria);
            memoria.Position = 0;
            using (var zip = new ZipArchive(memoria, ZipArchiveMode.Read, leaveOpen:true))
            {
                if (zip.Entries.Count > 5000 || zip.Entries.Sum(x => x.Length) > 100L * 1024 * 1024)
                    throw new InvalidDataException($"{nombre}: el contenido descomprimido es demasiado grande.");
            }
            memoria.Position = 0;
            using var libro = new XLWorkbook(memoria);
            var hojasValidas = 0;
            foreach (var hoja in libro.Worksheets)
            {
                var primera = hoja.FirstRowUsed();
                if (primera == null) continue;
                var cabeceras = primera.CellsUsed().Select(c => new { Col = c.Address.ColumnNumber, Nombre = Normalizar(c.GetString()) }).ToList();
                var columnaCodigo = cabeceras.FirstOrDefault(c => c.Nombre is "CODIGO" or "CÓDIGO")?.Col;
                var columnaCantidad = cabeceras.FirstOrDefault(c => c.Nombre is "EXISTENCIA" or "CANTIDAD")?.Col;
                if (!columnaCodigo.HasValue || !columnaCantidad.HasValue)
                    throw new InvalidDataException($"{nombre} / {hoja.Name}: faltan las columnas CODIGO y EXISTENCIA (o CANTIDAD).");
                hojasValidas++;
                foreach (var fila in hoja.RowsUsed().Where(r => r.RowNumber() > primera.RowNumber()))
                {
                    ct.ThrowIfCancellationRequested();
                    var c = fila.Cell(columnaCodigo.Value);
                    var q = fila.Cell(columnaCantidad.Value);
                    if (c.IsEmpty() && q.IsEmpty()) continue;
                    var referencia = $"{nombre} / {hoja.Name}, fila {fila.RowNumber()}";
                    if (c.HasFormula || q.HasFormula)
                        throw new InvalidDataException($"{referencia}: se requieren valores, no fórmulas, en código y cantidad.");
                    string texto;
                    if (c.DataType == XLDataType.Number)
                    {
                        var n = c.GetDouble();
                        if (n < 0 || n != Math.Truncate(n) || n > 999999999999999d)
                            throw new InvalidDataException($"{referencia}: código numérico inválido; guárdelo como texto.");
                        texto = n.ToString("0", CultureInfo.InvariantCulture);
                        // Si Excel aplica un formato numérico con ceros iniciales,
                        // conservarlos para intentar primero la coincidencia exacta.
                        var formato = c.GetFormattedString(CultureInfo.InvariantCulture);
                        if (formato.Length <= 25 && formato.Length > texto.Length &&
                            formato.All(ch => ch >= '0' && ch <= '9') &&
                            CodigoExcel(formato) == CodigoExcel(texto))
                            texto = formato;
                    }
                    else if (c.DataType == XLDataType.Text) texto = c.GetString();
                    else throw new InvalidDataException($"{referencia}: código vacío o inválido.");
                    var codigo = Normalizar(texto);
                    if (codigo.Length == 0 || codigo.Length > 25 || codigo.Any(char.IsControl))
                        throw new InvalidDataException($"{referencia}: código inválido.");
                    decimal cantidad;
                    if (q.DataType == XLDataType.Number)
                    {
                        try { cantidad = (decimal)q.GetDouble(); }
                        catch (OverflowException) { throw new InvalidDataException($"{referencia}: cantidad fuera de rango."); }
                    }
                    else if (q.DataType == XLDataType.Text)
                    {
                        // Solo separador decimal; no aceptar agrupación ambigua.
                        var literal = q.GetString().Trim().Replace(',', '.');
                        if (!decimal.TryParse(literal, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                            CultureInfo.InvariantCulture, out cantidad))
                            throw new InvalidDataException($"{referencia}: cantidad inválida.");
                    }
                    else throw new InvalidDataException($"{referencia}: cantidad vacía o inválida.");
                    if (cantidad < 0 || cantidad > 9999999999.9999m)
                        throw new InvalidDataException($"{referencia}: cantidad negativa o fuera de rango.");
                    cantidad = Math.Round(cantidad, 1, MidpointRounding.AwayFromZero);
                    if (cantidad > 9999999999.9999m)
                        throw new InvalidDataException($"{referencia}: cantidad redondeada fuera de rango.");
                    if (conocidos.TryGetValue(codigo, out var anterior))
                        throw new InvalidDataException($"Código repetido {codigo}: {anterior} y {referencia}. No se suman automáticamente.");
                    conocidos.Add(codigo,referencia);
                    filas.Add(new FilaExcel(codigo,cantidad,referencia));
                    if (filas.Count > 50000) throw new InvalidDataException("Máximo 50.000 artículos por carga.");
                }
            }
            if (hojasValidas == 0) throw new InvalidDataException($"{nombre}: no contiene datos de verificación.");
        }
        if (filas.Count == 0) throw new InvalidDataException("No se encontraron artículos para importar.");
        return filas;
    }

    private async Task<List<ArticuloExcel>> CatalogoExcelAsync(CancellationToken ct)
    {
        var datos = await _context.INV_ARTICULOs.AsNoTracking()
            .Select(x => new { x.COD_ARTICULO, x.DESCRIPCION, x.MEDIDA, x.TIPOINVENTARIO }).ToListAsync(ct);
        return datos.Select(x => new ArticuloExcel(Normalizar(x.COD_ARTICULO),
            (x.DESCRIPCION ?? "").Trim(), (x.MEDIDA ?? "").Trim(), Normalizar(x.TIPOINVENTARIO))).ToList();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(22L * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 22L * 1024 * 1024)]
    public async Task<IActionResult> CargarVerificacionExcel(int secuencia, List<IFormFile>? archivos,
        bool reemplazar, CancellationToken cancellationToken)
    {
        var acceso = await ObtenerTomaAccesibleAsync(secuencia, false, cancellationToken);
        if (!acceso.Ok) return BadRequest(new { ok = false, mensaje = acceso.Mensaje });
        if (Normalizar(acceso.Toma!.ESTADO) != "L" || !RequiereVerificacionExcel(Normalizar(acceso.Toma.TIPO)))
            return BadRequest(new { ok = false, mensaje = "Solo las tomas tipo 3 o 4 en estado L admiten verificación Excel." });
        List<FilaExcel> filas;
        try { filas = LeerVerificacion(archivos ?? new List<IFormFile>(), cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            return BadRequest(new { ok = false, mensaje = e is InvalidDataException ? e.Message :
                "No se pudo leer el archivo Excel. Guárdelo como .xlsx y revise los datos." });
        }

        await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,cancellationToken);
        try
        {
            if (!await BloquearEncabezadoExcelAsync(secuencia,cancellationToken))
                return BadRequest(new { ok = false, mensaje = "No existe la toma." });
            var validacion = await ObtenerTomaAccesibleAsync(secuencia,true,cancellationToken);
            if (!validacion.Ok) return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
            var toma = validacion.Toma!;
            var tipo = Normalizar(toma.TIPO);
            if (Normalizar(toma.ESTADO) != "L" || !RequiereVerificacionExcel(tipo))
                return BadRequest(new { ok = false, mensaje = "La toma ya no permite cargar la verificación." });

            // La verificación puede importarse antes de completar los conteos físicos.
            // AplicarToma vuelve a validar las etapas requeridas bajo el bloqueo.

            // Consultar ambas tablas una vez. No ejecutar un SELECT por fila.
            // Primero probar el código tal como viene del Excel (ceros incluidos);
            // solo si no hay coincidencia, buscar quitando los ceros iniciales.
            var catalogo = (await CatalogoExcelAsync(cancellationToken))
                .Where(x => x.Codigo.Length > 0)
                .GroupBy(x => x.Codigo).ToDictionary(g => g.Key, g => g.ToList());
            var cia = Normalizar(toma.COD_CIA);
            var codigosDb = await _context.INV_ARTIC_CODBARs.AsNoTracking()
                .Where(x => x.COD_CIA != null && x.COD_CIA.Trim() == cia)
                .Select(x => new { x.COD_BARRAS, x.COD_ARTICULO })
                .ToListAsync(cancellationToken);
            var articulosExactos = catalogo.Keys.ToLookup(x => x, x => x);
            var articulosSinCeros = catalogo.Keys.ToLookup(CodigoExcel, x => x);
            var barras = codigosDb.Select(x => new {
                Codigo = Normalizar(x.COD_BARRAS), Articulo = Normalizar(x.COD_ARTICULO)
            }).Where(x => x.Codigo.Length > 0).ToList();
            var barrasExactas = barras.ToLookup(x => x.Codigo, x => x.Articulo);
            var barrasSinCeros = barras.ToLookup(x => CodigoExcel(x.Codigo), x => x.Articulo);

            var resueltos = new List<(ArticuloExcel Articulo,decimal Cantidad)>();
            var referencias = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var errores = new List<string>();
            var encontradosPorBarras = 0;
            foreach (var fila in filas)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directos = articulosExactos[fila.Codigo].ToArray();
                var alternos = barrasExactas[fila.Codigo].ToArray();
                if (directos.Length == 0 && alternos.Length == 0)
                {
                    var sinCeros = CodigoExcel(fila.Codigo);
                    directos = articulosSinCeros[sinCeros].ToArray();
                    alternos = barrasSinCeros[sinCeros].ToArray();
                }
                // Si ambos catálogos apuntan a artículos distintos, no adivinar.
                var candidatos = directos.Concat(alternos).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (candidatos.Length == 0)
                {
                    errores.Add($"{fila.Codigo}: no existe en INV_ARTICULO ni INV_ARTIC_CODBAR ({fila.Referencia})");
                    continue;
                }
                if (candidatos.Length != 1)
                {
                    errores.Add($"{fila.Codigo}: código ambiguo; coincide con {string.Join(", ", candidatos.Take(10))} ({fila.Referencia})");
                    continue;
                }
                if (!catalogo.TryGetValue(candidatos[0], out var articulos) || articulos.Count != 1)
                {
                    errores.Add($"{fila.Codigo}: artículo asociado {candidatos[0]} inexistente o ambiguo en INV_ARTICULO ({fila.Referencia})");
                    continue;
                }
                var articulo = articulos[0];
                // Dos códigos diferentes (artículo y barra, o dos barras) pueden
                // identificar la misma fila de CONTEO3. Conservar el rechazo de duplicados.
                if (referencias.TryGetValue(articulo.Codigo, out var anterior))
                {
                    errores.Add($"{fila.Codigo}: artículo {articulo.Codigo} repetido ({anterior}; {fila.Referencia}). No se suman automáticamente.");
                    continue;
                }
                referencias.Add(articulo.Codigo, $"{fila.Codigo} en {fila.Referencia}");
                if (directos.Length == 0) encontradosPorBarras++;
                resueltos.Add((articulo,fila.Cantidad));
            }
            if (errores.Count > 0)
                return BadRequest(new { ok = false, mensaje = $"Se encontraron {errores.Count} filas inválidas tras buscar artículos y códigos de barras. Se identificaron {resueltos.Count} artículos válidos ({encontradosPorBarras} por código de barras). No se guardó ninguna cantidad.",
                    detalle = string.Join(" | ",errores.Take(25)), errores });

            if (await _context.Set<INV_TOMA_DIF_ASIG>().AnyAsync(x =>
                x.SECUENCIA == secuencia && x.FECHA_CONTEO == null, cancellationToken))
                return Conflict(new { ok = false, mensaje = "Hay reconteos pendientes. No se puede reemplazar el Excel durante el reparto." });
            var detalles = await _context.INV_DETTOMAFIs.Where(x =>
                x.SECUENCIA == secuencia && x.COD_LOTE == LotePredeterminado).ToListAsync(cancellationToken);
            if (detalles.Any(x => x.CONTEO3.HasValue) && !reemplazar)
                return Conflict(new { ok = false, mensaje = "Ya hay una verificación. Confirme el reemplazo completo." });

            // Se reemplaza la etapa completa, nunca Conteo 1/2, costo, existencia,
            // origen, batch ni COD_USUARIO del primer conteo físico.
            // El importe global se escribe una sola vez por artículo.
            foreach (var d in detalles) d.CONTEO3 = null;
            var porArticulo = detalles.GroupBy(x => Normalizar(x.COD_ARTICULO))
                .ToDictionary(g => g.Key, g => g.ToList());
            var nuevosSinRegistro = 0;
            foreach (var (articulo,cantidad) in resueltos)
            {
                INV_DETTOMAFI detalle;
                if (porArticulo.TryGetValue(articulo.Codigo,out var existentes))
                {
                    detalle = ElegirDetalleExistente(existentes);
                }
                else
                {
                    detalle = new INV_DETTOMAFI {
                        SECUENCIA=secuencia, COD_LOTE=LotePredeterminado,
                        COD_ARTICULO=articulo.Codigo, LOCALIZA=LocalizacionSinRegistroExcel,
                        CAN_EXISTE=0, COSTO=0, LOCAL1="S", REPLICA1="S", COD_USUARIO=null
                    };
                    _context.INV_DETTOMAFIs.Add(detalle);
                    nuevosSinRegistro++;
                }
                detalle.CONTEO3 = cantidad;
            }
            await _context.SaveChangesAsync(cancellationToken);
            var resumen = await ObtenerResumenConteosAsync(toma,cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Json(new { ok = true, mensaje = $"Verificación guardada: {resueltos.Count} artículos ({encontradosPorBarras} identificados por código de barras; {nuevosSinRegistro} nuevos en localización 999).",
                encontradosPorBarras, nuevosSinRegistro, toma = CrearRespuestaConsulta(toma,validacion.Bodega!,resumen) });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            await tx.RollbackAsync(cancellationToken);
            _context.ChangeTracker.Clear();
            return StatusCode(500,new { ok = false, mensaje = "No se guardó la verificación.", detalle = e.GetBaseException().Message });
        }
    }

    private static decimal? TotalCompleto(IEnumerable<decimal?> valores)
    {
        var lista = valores.ToList();
        return lista.Count > 0 && lista.All(x => x >= 0) ? lista.Sum(x => x!.Value) : null;
    }

    private async Task<List<ComparacionExcel>> CompararExcelAsync(INV_TOMAFI toma,CancellationToken ct)
    {
        var tipo = Normalizar(toma.TIPO);
        var usa2 = tipo is "2" or "3";
        var usa3 = RequiereVerificacionExcel(tipo);
        var detalles = await _context.INV_DETTOMAFIs.AsNoTracking()
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.COD_LOTE == LotePredeterminado)
            .ToListAsync(ct);
        // Incluir también cantidades definitivas de filas auxiliares antiguas.
        var totalesFinales = detalles.GroupBy(x => Normalizar(x.COD_ARTICULO))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CAN_EXISTE));
        var activos = detalles.Where(x => EsFilaFisica(x.LOCALIZA, x.CONTEO1, x.CONTEO2) ||
            (usa3 && x.CONTEO3.HasValue)).ToList();
        var cargada = usa3 && activos.Any(x => x.CONTEO3 >= 0);
        var catalogo = (await CatalogoExcelAsync(ct)).GroupBy(x => x.Codigo).ToDictionary(g => g.Key,g => g.First());
        return activos.GroupBy(x => Normalizar(x.COD_ARTICULO)).OrderBy(g => g.Key).Select(g =>
        {
            var fisicos = g.Where(x => EsFilaFisica(x.LOCALIZA, x.CONTEO1, x.CONTEO2)).ToList();
            var verificacion = g.Where(x => x.CONTEO3.HasValue).ToList();
            var c1 = TotalCompleto(fisicos.Select(x => x.CONTEO1));
            var c2 = usa2 ? TotalCompleto(fisicos.Select(x => x.CONTEO2)) : null;
            var c3 = usa3 ? TotalCompleto(verificacion.Select(x => x.CONTEO3)) : null;
            var diferencia = (!c1.HasValue) || (usa2 && (!c2.HasValue || c1 != c2))
                || (cargada && (!c1.HasValue || !c3.HasValue || c1 != c3 ||
                    (usa2 && (!c2.HasValue || c2 != c3))));
            catalogo.TryGetValue(g.Key,out var articulo);
            return new ComparacionExcel(g.Key,articulo?.Descripcion ?? "",articulo?.Medida ?? "",
                c1,c2,c3,Normalizar(toma.ESTADO) == "A" ? totalesFinales[g.Key] : null,diferencia,
                diferencia && Normalizar(toma.ESTADO) == "L"
                    ? fisicos.OrderBy(x => x.LOCALIZA, StringComparer.Ordinal).Select(CrearLineaDiferencia).ToList()
                    : new List<LineaDiferencia>(), articulo?.TipoInventario ?? "");
        }).ToList();
    }

    public sealed class SeleccionExcelAplicacion
    {
        public string? Codigo { get; set; }
        public string? Fuente { get; set; }
        public decimal? Conteo1 { get; set; }
        public decimal? Conteo2 { get; set; }
        public decimal? Verificacion { get; set; }
    }

    // Solo desde AplicarToma, bajo el bloqueo de encabezado y la transacción.
    private async Task<string?> ConfirmarSeleccionesExcelAsync(INV_TOMAFI toma, string? json, CancellationToken ct)
    {
        List<SeleccionExcelAplicacion>? seleccion;
        try
        {
            seleccion = string.IsNullOrWhiteSpace(json) ? new List<SeleccionExcelAplicacion>() :
                JsonSerializer.Deserialize<List<SeleccionExcelAplicacion>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException) { return "Las selecciones recibidas no son válidas. Actualice las diferencias."; }
        if (seleccion == null || seleccion.Count > 50000) return "Lista de selecciones inválida.";
        var porCodigo = new Dictionary<string, SeleccionExcelAplicacion>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in seleccion)
        {
            var codigo = Normalizar(item?.Codigo);
            if (item == null || codigo.Length == 0 || codigo.Length > 25 ||
                item.Fuente is not ("1" or "2" or "3") || !porCodigo.TryAdd(codigo, item))
                return "Existe una selección inválida o duplicada. Actualice las diferencias.";
        }
        var filas = await CompararExcelAsync(toma, ct);
        var tipo = Normalizar(toma.TIPO);
        var usa2 = tipo is "2" or "3";
        var usa3 = RequiereVerificacionExcel(tipo);
        var diferencias = filas.Count(x => x.Diferente);
        if (porCodigo.Count != diferencias)
            return $"Debe seleccionar la cantidad correcta de los {diferencias} artículos con diferencias. Actualice la lista.";
        var definitivos = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var fila in filas)
        {
            ct.ThrowIfCancellationRequested();
            decimal? cantidad;
            if (fila.Diferente)
            {
                if (!porCodigo.TryGetValue(fila.Codigo, out var item) ||
                    item.Conteo1 != fila.Conteo1 || item.Conteo2 != fila.Conteo2 ||
                    item.Verificacion != fila.Verificacion)
                    return $"Los conteos de {fila.Codigo} cambiaron o falta su selección. Actualice las diferencias.";
                cantidad = item.Fuente switch
                {
                    "1" => fila.Conteo1, "2" when usa2 => fila.Conteo2,
                    "3" when usa3 => fila.Verificacion, _ => null
                };
            }
            else
            {
                // Si todas las etapas coinciden (o solo hay un conteo), no
                // se exige selección manual, pero sí se guarda CAN_EXISTE.
                cantidad = fila.Conteo1;
            }
            if (!cantidad.HasValue || cantidad.Value < 0 || cantidad.Value >= 10000000000m ||
                decimal.Round(cantidad.Value, 4) != cantidad.Value)
                return $"La cantidad elegida de {fila.Codigo} está pendiente o supera el rango permitido.";
            definitivos.Add(fila.Codigo, cantidad.Value);
        }
        if (definitivos.Count == 0) return null;
        var detalles = await _context.INV_DETTOMAFIs
            .Where(x => x.SECUENCIA == toma.SECUENCIA && x.COD_LOTE == LotePredeterminado)
            .ToListAsync(ct);
        var porArticulo = detalles.GroupBy(x => Normalizar(x.COD_ARTICULO))
            .ToDictionary(g => g.Key, g => g.ToList());
        if (definitivos.Keys.Any(k => !porArticulo.ContainsKey(k)))
            return "Falta un detalle del artículo. Actualice las diferencias antes de aplicar.";

        // CAN_EXISTE conserva el total por artículo en una fila existente,
        // sin crear ubicaciones nuevas al aplicar ni alterar los conteos.
        foreach (var detalle in detalles) detalle.CAN_EXISTE = 0;
        foreach (var item in definitivos)
            ElegirDetalleExistente(porArticulo[item.Key]).CAN_EXISTE = item.Value;
        return null;
    }

    [HttpGet]
    [ResponseCache(NoStore=true, Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> DiferenciasExcel(int secuencia,CancellationToken cancellationToken)
    {
        var validacion = await ObtenerTomaAccesibleAsync(secuencia,false,cancellationToken);
        if (!validacion.Ok) return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
        var toma = validacion.Toma!;
        var filas = await CompararExcelAsync(toma,cancellationToken);
        var resumen = await ObtenerResumenConteosAsync(toma,cancellationToken);
        return Json(new { ok = true, totalArticulos = filas.Count,
            verificacionCargada = resumen.VerificacionCargada,
            requiereConteo2 = Normalizar(toma.TIPO) is "2" or "3",
            requiereVerificacion = RequiereVerificacionExcel(Normalizar(toma.TIPO)),
            toma = CrearRespuestaConsulta(toma, validacion.Bodega!, resumen),
            filas = filas.Where(x => x.Diferente).ToList() });
    }

    [HttpGet]
    public async Task<IActionResult> DescargarConteoExcel(int secuencia,string? etapa,CancellationToken cancellationToken)
    {
        var validacion = await ObtenerTomaAccesibleAsync(secuencia,false,cancellationToken);
        if (!validacion.Ok) return BadRequest(new { ok = false, mensaje = validacion.Mensaje });
        var toma = validacion.Toma!;
        var tipo = Normalizar(toma.TIPO);
        var modo = Normalizar(etapa);
        if (modo is not ("1" or "2" or "3" or "4" or "5") ||
            (modo == "2" && tipo is not ("2" or "3")) ||
            (modo == "3" && !RequiereVerificacionExcel(tipo)) ||
            ((modo is "4" or "5") && Normalizar(toma.ESTADO) != "A"))
            return BadRequest(new { ok = false, mensaje = "La etapa seleccionada no corresponde a esta toma." });
        var filas = await CompararExcelAsync(toma,cancellationToken);
        if (modo == "5") return await ExportarDiferenciasFinalesAsync(toma, filas, cancellationToken);
        using var libro = new XLWorkbook();
        var hoja = libro.Worksheets.Add("Inventario");
        hoja.Cell(1,1).Value="CODIGO"; hoja.Cell(1,2).Value="DESCRIPCION";
        hoja.Cell(1,3).Value="CANTIDAD"; hoja.Cell(1,4).Value="UNIDAD DE MEDIDA";
        var encabezado = hoja.Range(1,1,1,4);
        encabezado.Style.Font.Bold=true;
        encabezado.Style.Font.FontColor=XLColor.White;
        encabezado.Style.Fill.BackgroundColor=XLColor.DarkRed;
        hoja.Column(1).Style.NumberFormat.Format="@";
        hoja.Column(3).Style.NumberFormat.Format="0.####";
        var i=2;
        foreach (var fila in filas)
        {
            var cantidad = modo switch { "1" => fila.Conteo1, "2" => fila.Conteo2, "3" => fila.Verificacion, _ => fila.CantidadFinal };
            if (!cantidad.HasValue) continue;
            hoja.Cell(i,1).Value=modo == "4"
                ? CodigoExportadoFinal(fila.Codigo, fila.TipoInventario) : CodigoExportado(fila.Codigo);
            hoja.Cell(i,2).Value=fila.Descripcion;
            var celdaCantidad = hoja.Cell(i,3);
            celdaCantidad.Value=(double)cantidad.Value;
            // En totales finales, los enteros no llevan separador decimal.
            // Las cantidades fraccionarias conservan hasta cuatro decimales.
            if (modo == "4")
                celdaCantidad.Style.NumberFormat.Format =
                    cantidad.Value == decimal.Truncate(cantidad.Value) ? "0" : "0.####";
            hoja.Cell(i,4).Value=fila.Medida;
            i++;
        }
        hoja.Column(1).Width=22; hoja.Column(2).Width=58;
        hoja.Column(3).Width=18; hoja.Column(4).Width=23;
        hoja.SheetView.FreezeRows(1);
        if (i>2) hoja.Range(1,1,i-1,4).SetAutoFilter();
        using var memoria = new MemoryStream();
        libro.SaveAs(memoria);
        var nombre = (validacion.Bodega?.DES_BODEGA ?? "").Trim();
        const string invalidos = "<>:\"/\\|?*";
        nombre = string.Concat(nombre.Select(c => char.IsControl(c) || invalidos.Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(nombre)) nombre = Normalizar(toma.COD_BODEGA);
        return File(memoria.ToArray(),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            nombre + ".xlsx");
    }
}
