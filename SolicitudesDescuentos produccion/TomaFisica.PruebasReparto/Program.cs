using TomaFisica.ModelsTomaFis;
using TomaFisica.Services;

static INV_DETTOMAFI Fila(string codigo, string loc, string? autor = "EXTERNO") =>
    new() { COD_ARTICULO=codigo, LOCALIZA=loc, COD_USUARIO=autor, CONTEO1=0 };

static INV_TOMA_DIF_ASIG Hecha(string codigo, string loc, string usuario) =>
    new() { COD_ARTICULO=codigo, LOCALIZA=loc, COD_USUARIO=usuario, MODO="1", FECHA_CONTEO=DateTime.Today };

static void Validar(bool cumple, string caso)
{
    if (!cumple) throw new Exception(caso);
    Console.WriteLine("OK " + caso);
}

var usuarios = new[] { "A", "B", "C" };
var sinHistorial = Array.Empty<AutorConteoAuditado>();
var sinTareas = Array.Empty<INV_TOMA_DIF_ASIG>();
var filas = new[] { Fila("p1 ", "01", " a "), Fila("P1","02","B") };
var plan = RepartoPorArticulo.Preparar(filas,sinHistorial,sinTareas,usuarios,false);
var grupo = plan.Articulos.Single();
Validar(grupo.Codigo=="P1" && grupo.Lineas.Count==2 && grupo.Elegibles.Single()=="C" && !grupo.TodosContaron,
    "Una persona sin conteos cubre ambas ubicaciones, incluso con conteos de cero");

var equipo = new[] { "A", "B" };
var previas = new[] { Hecha("OTRO","01","B") };
plan = RepartoPorArticulo.Preparar(filas,sinHistorial,previas,equipo,false);
var asignadas = RepartoPorArticulo.Distribuir(plan.Articulos,equipo,previas,CancellationToken.None);
Validar(plan.Articulos.Single().TodosContaron && asignadas["P1"]=="A",
    "Cuando todos contaron, el artículo completo va al de menor carga");

var parcial = new[] { Hecha("P1","02","A") };
plan = RepartoPorArticulo.Preparar(filas,sinHistorial,parcial,equipo,false);
Validar(plan.Articulos.Single().TodosContaron && plan.Articulos.Single().Lineas.Single().Detalle.LOCALIZA=="01",
    "La excepción sigue vigente al sincronizar la segunda línea, aunque sea propia");
plan = RepartoPorArticulo.Preparar(filas,sinHistorial,parcial,usuarios,false);
Validar(!plan.Articulos.Single().TodosContaron && plan.Articulos.Single().Elegibles.Single()=="C",
    "Con un participante nuevo sin autoría se vuelve a exigir la restricción");

var auditoria = new[] { new AutorConteoAuditado { COD_ARTICULO="P1", LOCALIZA="01", MODO="1", USUARIO="C", TIPO_OPERACION="CONTEO" } };
plan = RepartoPorArticulo.Preparar(filas,auditoria,sinTareas,usuarios,false);
Validar(plan.Articulos.Single().TodosContaron, "También se considera el historial auditado");
var desconocida = new[] { Fila("P1","01",null) };
auditoria[0].TIPO_OPERACION = "CORRECCION";
plan = RepartoPorArticulo.Preparar(desconocida,auditoria,sinTareas,new[]{"C"},false);
Validar(plan.SinAutor==1 && plan.Articulos.Single().Elegibles.Length==0 && !plan.Articulos.Single().TodosContaron,
    "Una corrección sin autor original no habilita la excepción");

var incompletas = new[] { Fila("Y","01","A"), Fila("Y","02","A") };
var conservada = new[] { Hecha("Y","01","C") };
plan = RepartoPorArticulo.Preparar(incompletas,sinHistorial,conservada,usuarios,false);
Validar(plan.Articulos.Single().Lineas.Count==1 && plan.Articulos.Single().Elegibles.Single()=="C",
    "Regenerar conserva el responsable elegible y omite la ubicación terminada");
incompletas[1].CONTEO1=null;
plan = RepartoPorArticulo.Preparar(incompletas,sinHistorial,conservada,usuarios,true);
Validar(plan.Articulos.Single().Lineas.Select(l=>l.Modo).OrderBy(x=>x).SequenceEqual(new[]{"1","2"})
    && plan.Articulos.Single().Elegibles.Single()=="B", "T1 y T2 pendientes se agrupan sin repetir el autor de otra etapa");

var soloExcel = new[] { Fila("E","001",null), Fila("E","999",null) };
foreach(var d in soloExcel) { d.CONTEO1=null; d.CONTEO3=25; }
plan = RepartoPorArticulo.Preparar(soloExcel,sinHistorial,sinTareas,usuarios,false);
Validar(plan.SinUbicacion==1 && plan.Articulos.Single().Lineas.Single().SinLocalizacion, "Una sola búsqueda de Excel por artículo");

var pesos = new[] { 8,7,6,5,4 };
var carga = pesos.SelectMany((n,i)=>Enumerable.Range(1,n).Select(j=>Fila($"ART{i}",j.ToString()))).ToArray();
plan = RepartoPorArticulo.Preparar(carga,sinHistorial,sinTareas,equipo,false);
asignadas = RepartoPorArticulo.Distribuir(plan.Articulos,equipo,sinTareas,CancellationToken.None);
Validar(equipo.All(u=>plan.Articulos.Where(g=>asignadas[g.Codigo]==u).Sum(g=>g.Lineas.Count)==15),
    "El intercambio de artículos equilibra 30 ubicaciones en 15 y 15");

var doce = Enumerable.Range(1,12).Select(i=>$"U{i:00}").ToArray();
var muestra = Enumerable.Range(0,3063).Select(i=>Fila($"A{i/4:D4}",$"L{i%4}",doce[i%12])).ToArray();
plan = RepartoPorArticulo.Preparar(muestra,sinHistorial,sinTareas,doce,false);
asignadas = RepartoPorArticulo.Distribuir(plan.Articulos,doce,sinTareas,CancellationToken.None);
var totales = doce.Select(u=>plan.Articulos.Where(g=>asignadas[g.Codigo]==u).Sum(g=>g.Lineas.Count)).ToArray();
Validar(totales.Sum()==3063 && totales.Max()-totales.Min()<=4 && asignadas.Count==766 &&
    plan.Articulos.All(g=>g.Lineas.All(l=>l.Detalle.COD_USUARIO!=asignadas[g.Codigo])),
    "3063 líneas y 12 participantes sin dividir artículos ni asignar autores");
Console.WriteLine(string.Join(", ",totales));
