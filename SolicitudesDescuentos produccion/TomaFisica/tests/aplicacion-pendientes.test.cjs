// Ejecutar desde TomaFisica: node --test tests/aplicacion-pendientes.test.cjs
const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');
const {test}=require('node:test');
const fuente=readFileSync(join(__dirname,'../Views/CrearTomaFisica/Index.cshtml'),'utf8');
const inicio=fuente.indexOf('    function puedeSeleccionar()');
const fin=fuente.indexOf('    const resumenAplicacion =',inicio);
assert.ok(inicio>=0&&fin>inicio);

function escenario(filas, opciones={}){
    const el=()=>({disabled:false,textContent:'',classList:{toggle(){}},querySelectorAll:()=>[]});
    const elementos=new Map();
    const contexto=vm.createContext({
        ultimaToma:{estado:'L',puedeAplicar:true,requiereConteo2:true,requiereVerificacion:true,...opciones.toma},
        filasActuales:filas,selecciones:new Map(),diferenciasListas:true,secuenciaConsulta:1,
        repartoActual:{pendientes:opciones.pendientes??0},secuenciaReparto:1,
        cargandoExcel:false,aplicando:false,eliminandoLinea:false,guardandoReparto:false,cargandoReparto:false,
        btnAplicarToma:el(),resumenAplicacion:el(),estadoReparto(){},
        porId:id=>{if(!elementos.has(id))elementos.set(id,el());return elementos.get(id);}
    });
    vm.runInContext(fuente.slice(inicio,fin),contexto);
    for(const f of filas) if(opciones.elegidos?.[f.codigo])
        contexto.selecciones.set(f.codigo,{firma:contexto.firmaFila(f),fuente:opciones.elegidos[f.codigo]});
    contexto.actualizarEstadoAplicacion();
    return contexto;
}
const fila={codigo:'A',conteo1:15,conteo2:null,verificacion:16};
test('T2 pendiente: permite aplicar seleccionando T1 o verificación',()=>{
    for(const fuente of ['1','3']){
        const c=escenario([fila],{elegidos:{A:fuente}});
        assert.equal(c.btnAplicarToma.disabled,false);
        assert.equal(JSON.stringify(c.opcionesCantidadDisponibles(fila,c.ultimaToma).map(x=>x[0])), '["1","3"]');
    }
});
test('Reparto pendiente bloquea hasta cancelarlo; conserva selección',()=>{
    const c=escenario([fila],{pendientes:2,elegidos:{A:'1'}});
    assert.equal(c.btnAplicarToma.disabled,true);
    c.repartoActual.pendientes=0;c.actualizarEstadoAplicacion();
    assert.equal(c.btnAplicarToma.disabled,false);
    assert.equal(c.selecciones.size,1);
});
test('La verificación sola y el cero son opciones válidas',()=>{
    for(const f of [{codigo:'A',conteo1:null,conteo2:null,verificacion:8},
        {codigo:'A',conteo1:0,conteo2:null,verificacion:null}]){
        const c=escenario([f],{elegidos:{A:f.verificacion!==null?'3':'1'}});
        assert.equal(c.opcionesCantidadDisponibles(f,c.ultimaToma).length,1);
        assert.equal(c.btnAplicarToma.disabled,false);
    }
});
test('Sin fuente, sin selección, toma vacía o aplicada no se habilita',()=>{
    for(const c of [
        escenario([{codigo:'A',conteo1:null,conteo2:null,verificacion:null}]),
        escenario([fila]),
        escenario([fila],{elegidos:{A:'2'}}),
        escenario([],{toma:{puedeAplicar:false}}),
        escenario([fila],{toma:{estado:'A'},elegidos:{A:'1'}})
    ])assert.equal(c.btnAplicarToma.disabled,true);
});
test('Una toma sin diferencias se habilita si tiene artículos y no hay reparto pendiente',()=>{
    assert.equal(escenario([]).btnAplicarToma.disabled,false);
});
