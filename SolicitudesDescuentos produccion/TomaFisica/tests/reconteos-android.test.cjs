// Desde TomaFisica, ejecutar node --test tests/reconteos-android.test.cjs
const {readFileSync} = require('node:fs');
const {join} = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const {test} = require('node:test');

const fuente = readFileSync(join(__dirname,'../wwwroot/js/toma-offline-ui.js'),'utf8');
const inicio = fuente.indexOf('    function separarReconteos(');
const fin = fuente.indexOf('    function mostrarReconteosAsignados(',inicio);
assert.ok(inicio>=0 && fin>inicio);
const separar = vm.runInNewContext(fuente.slice(inicio,fin)+'\nsepararReconteos;');
const ids = tareas => Array.from(tareas,t=>t.idAsignacion);

test('La cantidad cero se guarda por asignación, aunque el artículo se repita',()=>{
    const tareas = ['A','B'].map((id,i)=>({idAsignacion:id,articulo:'P1',localiza:String(20+i)}));
    const ops = new Map();
    assert.deepEqual(ids(separar(tareas,ops).sinCantidad),['A','B']);
    ops.set('A',{cantidad:'0',estado:'pendiente'});
    const resultado = separar(tareas,ops);
    assert.deepEqual(ids(resultado.sinCantidad),['B']);
    assert.deepEqual(ids(resultado.conCantidad),['A']);
    ops.delete('A');
    assert.deepEqual(ids(separar(tareas,ops).sinCantidad),['A','B']);
});

test('La confirmación de una nueva descarga sustituye la operación local sin duplicarla',()=>{
    const tareas = [{idAsignacion:'A',completa:true},{idAsignacion:'B',completa:false}];
    const ops = new Map([['A',{estado:'sincronizado',cantidad:'6'}]]);
    assert.deepEqual(ids(separar(tareas,ops).conCantidad),['A']);
    ops.clear();
    const resultado = separar(tareas,ops);
    assert.deepEqual(ids(resultado.conCantidad),['A']);
    assert.deepEqual(ids(resultado.sinCantidad),['B']);
    assert.equal(resultado.porRevisar,0);
});

test('Los envíos con problemas permanecen en Con cantidad y se avisa de su estado',()=>{
    const estados = ['error','conflicto','incierto','pendiente','sincronizado'];
    const tareas = estados.map((estado,i)=>({idAsignacion:i}));
    const ops = new Map(estados.map((estado,i)=>[i,{estado,cantidad:'3'}]));
    const resultado = separar(tareas,ops);
    assert.deepEqual(ids(resultado.conCantidad),[0,1,2,3,4]);
    assert.equal(resultado.sinCantidad.length,0);
    assert.equal(resultado.porRevisar,3);
    assert.equal(separar(tareas.slice(3),ops).porRevisar,0);
});

test('El reparto de 250 líneas conserva el orden y cuenta solo las asignaciones visibles',()=>{
    const tareas = Array.from({length:250},(_,i)=>({idAsignacion:i,completa:i<25}));
    const ops = new Map(Array.from({length:25},(_,i)=>[25+i,{estado:'pendiente',cantidad:'1'}]));
    const {sinCantidad,conCantidad} = separar(tareas,ops);
    assert.equal(sinCantidad.length,200);
    assert.equal(conCantidad.length,50);
    assert.deepEqual(ids(sinCantidad),ids(tareas.slice(50)));
    assert.deepEqual(ids(conCantidad),ids(tareas.slice(0,50)));
});
