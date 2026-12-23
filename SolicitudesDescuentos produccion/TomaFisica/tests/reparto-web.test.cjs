const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');
const {test}=require('node:test');

const fuente=readFileSync(join(__dirname,'../Views/CrearTomaFisica/Index.cshtml'),'utf8');
function extraer(desde,hasta){
    const inicio=fuente.indexOf(desde), fin=fuente.indexOf(hasta,inicio);
    assert.ok(inicio>=0 && fin>inicio);
    return fuente.slice(inicio,fin);
}

test('La web separa artículos pendientes, líneas asignadas y completadas',()=>{
    const celdas=[];
    const tabla={replaceChildren(){celdas.length=0;},insertRow(){return {insertCell(){
        const td={append(){}};
        celdas.push(td);
        return td;
    }}}};
    const ctx=vm.createContext({
        usuariosElegidosReparto:new Map([['A',{codigo:'A',descripcion:'Ana',articulosPendientes:2,asignadas:10,completas:3}]]),
        claveUsuarioReparto:x=>x, seleccionRepartoModificada:false, repartoActual:{estadisticas:[]},
        document:{createElement:()=>({addEventListener(){}})},estadoReparto(){},
        porId:id=>id==='usuariosReparto'?tabla:{}
    });
    vm.runInContext(extraer('    function estadisticasUsuariosReparto(', '    function filtrarUsuariosReparto('),ctx);
    ctx.renderizarUsuariosElegidos();
    assert.equal(celdas.length,7);
    assert.deepEqual(celdas.slice(3,6).map(c=>c.textContent),[2,10,3]);
    ctx.usuariosElegidosReparto.clear();
    ctx.renderizarUsuariosElegidos();
    assert.equal(celdas[0].colSpan,7);
});

test('Generar avisa de la excepción y muestra el resultado del servidor',async()=>{
    let aviso='', mostrado='', enviados;
    const ctx=vm.createContext({
        guardandoReparto:false,cargandoReparto:false,cargandoExcel:false,aplicando:false,eliminandoLinea:false,
        secuenciaReparto:7,secuenciaConsulta:7,ultimaToma:{estado:'L'},repartoActual:{estadisticas:[]},
        usuariosElegidosReparto:new Map([['A',{codigo:'A'}],['B',{codigo:'B'}]]),
        seleccionRepartoModificada:true,token:'test',FormData,urlGuardarReparto:'/test',
        confirm:t=>{aviso=t;return true;},estadoReparto(){},actualizarEstadoAplicacion(){},actualizarBotonVerificacion(){},
        fetch:async(url,x)=>{enviados=Object.fromEntries(x.body);return {ok:true};},
        leerJson:async()=>({ok:true,mensaje:'Artículos contados por todos los participantes (1): P1.'}),
        cargarReparto:async()=>{},porId:()=>({}),mostrarMensaje:(e,t)=>{mostrado=t;}
    });
    vm.runInContext(extraer('    async function guardarReparto(', '    async function deshacerReparto('),ctx);
    await ctx.guardarReparto(true);
    assert.match(aviso,/una sola persona/);
    assert.match(aviso,/todos los seleccionados/);
    assert.equal(enviados.generar,'true');
    assert.deepEqual(JSON.parse(enviados.usuariosJson),['A','B']);
    assert.match(mostrado,/P1/);
});
