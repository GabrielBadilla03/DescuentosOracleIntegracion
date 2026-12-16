// Ejecutar desde TomaFisica: node --test tests/eliminar-linea.test.cjs
const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');
const {test}=require('node:test');
const fuente=readFileSync(join(__dirname,'../Views/CrearTomaFisica/Index.cshtml'),'utf8');
const inicio=fuente.indexOf('    async function eliminarLineaDiferencia(');
const fin=fuente.indexOf('    function detalleLocalizaciones(',inicio);
assert.ok(inicio>=0&&fin>inicio);
const fila={codigo:'ART-1',descripcion:'Artículo de prueba'};
const linea={codigoArticulo:'ART-1',localiza:'UP02',conteo1:0,conteo2:12,firma:'f'.repeat(64)};
function escenario(aceptar,estado='L'){
    const observado={avisos:[],envios:[],actualizaciones:0};
    const contexto=vm.createContext({
        eliminandoLinea:false,cargandoExcel:false,aplicando:false,guardandoReparto:false,
        diferenciasListas:true,secuenciaConsulta:10,ultimaToma:{estado,requiereConteo2:true},
        repartoActual:{pendientes:3},token:'token',urlEliminarLinea:'/eliminar',
        window:{confirm:aviso=>{observado.avisos.push(aviso);return aceptar;}},
        FormData,fetch:async(url,opciones)=>{
            observado.envios.push({url,datos:Object.fromEntries(opciones.body)});
            return {ok:true};
        },
        leerJson:async()=>({ok:true,mensaje:'Línea eliminada'}),
        errorServidor:()=>'',selecciones:new Map([['ART-1',{}]]),
        actualizarEstadoAplicacion(){},actualizarBotonVerificacion(){},renderizarDetalle(){},
        cargarDiferencias:async()=>{observado.actualizaciones++;},
        cargarReparto:async()=>{observado.actualizaciones++;},
        mostrarMensaje(){},porId:()=>({})
    });
    vm.runInContext(fuente.slice(inicio,fin),contexto);
    return {contexto,observado};
}
test('Cancelar advertencia no envía eliminación y muestra cantidades exactas',async()=>{
    const {contexto,observado}=escenario(false);
    await contexto.eliminarLineaDiferencia(fila,linea,10);
    assert.equal(observado.envios.length,0);
    assert.equal(observado.avisos.length,1);
    for(const texto of ['ART-1','UP02','Conteo 1: 0','Conteo 2: 12','verificación Excel','se cancelarán','definitiva'])
        assert.ok(observado.avisos[0].includes(texto));
});
test('Confirmar permite eliminar una línea aunque haya reparto pendiente',async()=>{
    const {contexto,observado}=escenario(true);
    await contexto.eliminarLineaDiferencia(fila,linea,10);
    assert.equal(observado.envios.length,1);
    assert.equal(observado.envios[0].datos.codigoArticulo,'ART-1');
    assert.equal(observado.envios[0].datos.localiza,'UP02');
    assert.equal(observado.envios[0].datos.firma,linea.firma);
    assert.equal(observado.actualizaciones,2);
    assert.equal(contexto.selecciones.has('ART-1'),false);
});
test('No se permite eliminar una línea de una toma aplicada',async()=>{
    const {contexto,observado}=escenario(true,'A');
    await contexto.eliminarLineaDiferencia(fila,linea,10);
    assert.equal(observado.avisos.length,0);
    assert.equal(observado.envios.length,0);
});
