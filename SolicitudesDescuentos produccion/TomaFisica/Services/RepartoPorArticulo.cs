using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Services;

internal sealed record CandidatoReconteo(INV_DETTOMAFI Detalle, bool AutorCompleto, string Modo, bool SinLocalizacion);
internal sealed record ArticuloReconteo(string Codigo, List<CandidatoReconteo> Lineas, string[] Elegibles, bool TodosContaron);
internal sealed record PlanReconteo(List<CandidatoReconteo> Candidatos, List<ArticuloReconteo> Articulos)
{
    public int SinUbicacion => Candidatos.Count(x => x.SinLocalizacion);
    public int SinAutor => Candidatos.Count(x => !x.AutorCompleto);
}

internal static class RepartoPorArticulo
{
    private static string Clave(string? valor) => (valor ?? "").Trim().ToUpperInvariant();

    public static bool EsFilaFisica(string? localiza, decimal? conteo1, decimal? conteo2) =>
        conteo1.HasValue || conteo2.HasValue || (Clave(localiza) != "001" && Clave(localiza) != "999");

    // La generación y la validación de excepciones al sincronizar usan el mismo historial.
    // Los datos pertenecen a una sola toma y al lote de trabajo.
    public static PlanReconteo Preparar(IEnumerable<INV_DETTOMAFI> detalles,
        IEnumerable<AutorConteoAuditado> auditoria, IEnumerable<INV_TOMA_DIF_ASIG> tareas,
        IEnumerable<string> participantes, bool usa2)
    {
        var usuarios = participantes.OrderBy(x => Clave(x), StringComparer.Ordinal).ToArray();
        var historial = auditoria.Where(x => x.MODO is "1" or "2")
            .ToLookup(x => (Clave(x.COD_ARTICULO), Clave(x.LOCALIZA)));
        var completas = tareas.Where(x => x.FECHA_CONTEO.HasValue).ToLookup(x => Clave(x.COD_ARTICULO));
        var candidatos = new List<CandidatoReconteo>();
        var articulos = new List<ArticuloReconteo>();
        foreach (var grupo in detalles.GroupBy(d => Clave(d.COD_ARTICULO)))
        {
            var fisicas = grupo.Where(d => EsFilaFisica(d.LOCALIZA,d.CONTEO1,d.CONTEO2)).ToList();
            var buscar = fisicas.Count == 0;
            // Un artículo que solo existe en el Excel genera una única búsqueda.
            if (buscar)
            {
                var auxiliar = grupo.Where(d => d.CONTEO3.HasValue).OrderBy(d => d.LOCALIZA,StringComparer.Ordinal).FirstOrDefault();
                if (auxiliar == null) continue;
                fisicas.Add(auxiliar);
            }

            var previas = completas[grupo.Key].ToLookup(t => Clave(t.LOCALIZA_RESULTADO ?? t.LOCALIZA));
            var autores = new HashSet<string>(StringComparer.Ordinal);
            var pendientes = new List<CandidatoReconteo>();
            var responsables = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in fisicas)
            {
                var loc = Clave(d.LOCALIZA);
                var original = Clave(d.COD_USUARIO);
                if (original.Length > 0) autores.Add(original);
                bool t1 = !d.CONTEO1.HasValue || original.Length > 0, t2 = !d.CONTEO2.HasValue;
                foreach (var h in historial[(grupo.Key,loc)])
                {
                    var usuario = Clave(h.USUARIO);
                    if (usuario.Length == 0) continue;
                    autores.Add(usuario);
                    // Una corrección no acredita la autoría del conteo inicial.
                    if (Clave(h.TIPO_OPERACION) is not ("" or "CONTEO")) continue;
                    if (h.MODO == "1") t1 = true;
                    if (h.MODO == "2") t2 = true;
                }

                var modo = !d.CONTEO1.HasValue ? "1" : usa2 ? "2" : "1";
                var linea = new CandidatoReconteo(d, t1 && t2, modo, buscar);
                candidatos.Add(linea);
                var terminada = previas[loc].FirstOrDefault(t => t.MODO == modo);
                if (terminada != null)
                {
                    responsables.Add(Clave(terminada.COD_USUARIO));
                    continue;
                }
                // Si falta la segunda etapa, quien completó la primera también es autor.
                autores.UnionWith(previas[loc].Select(t => Clave(t.COD_USUARIO)));
                pendientes.Add(linea);
            }
            if (pendientes.Count == 0) continue;

            var libres = usuarios.Where(u => !autores.Contains(Clave(u))).ToArray();
            bool verificable = pendientes.All(x => x.AutorCompleto);
            bool todosContaron = verificable && usuarios.Length > 0 && libres.Length == 0;
            var elegibles = !verificable ? Array.Empty<string>() : todosContaron ? usuarios : libres;
            // Al regenerar, mantener el único responsable previo si sigue siendo elegible.
            if (responsables.Count == 1)
            {
                var anterior = elegibles.FirstOrDefault(u => responsables.Contains(Clave(u)));
                if (anterior != null) elegibles = new[] { anterior };
            }
            articulos.Add(new ArticuloReconteo(grupo.Key, pendientes, elegibles, todosContaron));
        }
        return new PlanReconteo(candidatos, articulos);
    }

    // La carga se mide en localizaciones, incluidas las confirmadas. Solo se mueven
    // artículos completos. Cada movimiento o intercambio reduce la suma de cargas al cuadrado.
    public static Dictionary<string,string> Distribuir(IEnumerable<ArticuloReconteo> articulos,
        IEnumerable<string> participantes, IEnumerable<INV_TOMA_DIF_ASIG> tareas, CancellationToken ct)
    {
        var realizadas = tareas.Where(t => t.FECHA_CONTEO.HasValue).ToLookup(t => Clave(t.COD_USUARIO));
        var carga = participantes.ToDictionary(u => u, u => realizadas[Clave(u)].Count(), StringComparer.Ordinal);
        var orden = articulos.OrderBy(a => a.Elegibles.Length)
            .ThenByDescending(a => a.Lineas.Count).ThenBy(a => a.Codigo,StringComparer.Ordinal).ToArray();
        var destino = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var a in orden)
        {
            ct.ThrowIfCancellationRequested();
            if (a.Elegibles.Length == 0) throw new InvalidOperationException($"Sin responsable para {a.Codigo}.");
            var u = a.Elegibles.MinBy(x => carga[x])!;
            destino.Add(a.Codigo,u);
            carga[u] += a.Lineas.Count;
        }
        if (carga.Count < 2) return destino;

        var movibles = orden.Where(a => a.Elegibles.Length > 1).OrderBy(a => a.Lineas.Count).ToArray();
        bool cambio;
        do
        {
            cambio = false;
            if (carga.Values.Max() - carga.Values.Min() <= 1) break;
            foreach (var a in orden)
            {
                ct.ThrowIfCancellationRequested();
                if (a.Elegibles.Length < 2) continue;
                var origen = destino[a.Codigo];
                var receptor = a.Elegibles.MinBy(u => carga[u])!;
                int peso = a.Lineas.Count;
                if (carga[origen] - carga[receptor] <= peso) continue;
                destino[a.Codigo] = receptor;
                carga[origen] -= peso;
                carga[receptor] += peso;
                cambio = true;
            }
            if (cambio) continue;

            // Dos artículos de pesos distintos pueden equilibrarse aunque ninguno
            // pueda trasladarse por sí solo. Se omiten pares del mismo peso.
            int minimo = carga.Values.Min();
            foreach (var a in movibles)
            {
                ct.ThrowIfCancellationRequested();
                var origen = destino[a.Codigo];
                if (a.Lineas.Count == 1 || carga[origen] - minimo < 2) continue;
                foreach (var b in movibles)
                {
                    int diferencia = a.Lineas.Count - b.Lineas.Count;
                    if (diferencia <= 0) break;
                    var receptor = destino[b.Codigo];
                    if (carga[origen] - carga[receptor] <= diferencia ||
                        !a.Elegibles.Contains(receptor) || !b.Elegibles.Contains(origen)) continue;
                    destino[a.Codigo] = receptor;
                    destino[b.Codigo] = origen;
                    carga[origen] -= diferencia;
                    carga[receptor] += diferencia;
                    cambio = true;
                    break;
                }
            }
        } while (cambio);
        return destino;
    }
}
