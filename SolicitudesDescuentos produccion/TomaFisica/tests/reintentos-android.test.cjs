// Ejecuta la cola y el manejador de Sincronizar con IIS con datos locales preexistentes.
const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm');
const leer=nombre=>readFileSync(join(__dirname,'../wwwroot/js',nombre),'utf8');
const clave='OPERADOR|001|001|2|1';
const original={clave,secuencia:2,modo:'1',localiza:'A12',codigoArticulo:'DEMO01',
    cantidad:'120',cajas:'10',unidadesSueltas:'0',estado:'conflicto',
    idOperacion:'abf8ba32-f91a-4296-8331-ff64debe26dd',tipoOperacion:'RECONTEO',
    idAsignacion:'9da2aa3d-29e5-4fe5-b155-70019a1d2172'};

// IndexedDB devuelve copias, no objetos por referencia. El clic debe volver a
// leer y congelar el registro, sin reemplazar la toma ni regenerar el UUID.
function entorno({android=true,usuario='OPERADOR',aceptar=true,op=original}={}){
    const preparacion={clave,usuario:'OPERADOR',cia:'001',sucursal:'001',secuencia:2,
        reconteoCiego:op.tipoOperacion==='RECONTEO',asignaciones:[{idAsignacion:op.idAsignacion,completa:false}],detalles:[]};
    const tablas={
        preparaciones:new Map([[clave,preparacion]]),codigosPendientes:new Map(),
        conteos:new Map([[op.idOperacion,{...op}],['confirmado',{...op,idOperacion:'confirmado',estado:'sincronizado'}]])
    };
    function solicitud(result){
        const r={result};
        queueMicrotask(()=>r.onsuccess());
        return r;
    }
    const indexedDB={open(nombre,version){
        assert.equal(nombre,'toma-fisica-offline-v1');
        assert.equal(version,2);
        return solicitud({transaction(){
            const tx={objectStore(nombre){
                const tabla=tablas[nombre];
                const todas=()=>[...tabla.values()].map(v=>structuredClone(v));
                return {
                    get:k=>solicitud(structuredClone(tabla.get(k))),
                    getAll:()=>solicitud(todas()),
                    index:()=>({getAll:k=>solicitud(todas().filter(v=>v.clave===k))}),
                    put:v=>tabla.set(v.idOperacion||v.clave,structuredClone(v))
                };
            }};
            setImmediate(()=>tx.oncomplete?.());
            return tx;
        }});
    }};
    const campos={},envios=[],preguntas=[];
    function campo(id){
        return campos[id]??={value:'',addEventListener(evento,fn){this[evento]=fn;}};
    }
    campo('preparacion').value=clave;
    let respuesta,arranque=true;
    const ctx=vm.createContext({
        indexedDB,TomaAndroid:android?{}:undefined,
        location:{origin:android?'https://appassets.androidplatform.net':'http://localhost'},
        document:{getElementById:campo,dispatchEvent(){}},CustomEvent:class {},
        confirm:s=>{preguntas.push(s);return aceptar;},
        async fetch(url,options){
            if(url==='/api/estado'){
                const ok=!arranque;
                arranque=false;
                return {json:async()=>({ok,usuario,cia:'001',sucursal:'001'})};
            }
            assert.equal(url,'/api/sincronizar');
            envios.push(JSON.parse(options.body));
            if(!respuesta)throw new Error('Sin red');
            const ok=respuesta===200;
            return {ok,status:respuesta,json:async()=>({ok,mensaje:ok?'Confirmado':'Rechazado'})};
        }
    });
    ctx.window=ctx;
    for(const nombre of ['toma-offline-db.js','toma-local-api.js'])vm.runInContext(leer(nombre),ctx);
    return {envios,preguntas,db:ctx.TomaOfflineDB,tablas,
        enviar:status=>{respuesta=status;return campo('sincronizarIis').click();},
        fila:()=>tablas.conteos.get(op.idOperacion)};
}

test('Android reenvía un conflicto guardado una vez por clic hasta confirmar la misma asignación',async()=>{
    const e=entorno();
    for(const status of [409,409,400,404]){
        const antes=e.envios.length;
        await e.enviar(status);
        assert.equal(e.envios.length,antes+1);
        assert.equal(e.fila().estado,'conflicto');
        assert.equal(e.fila().ultimoError,'Rechazado');
        assert.equal(e.tablas.preparaciones.get(clave).asignaciones[0].completa,false);
    }
    assert.match(e.preguntas[0],/conflicto \(1\)/);
    await e.enviar(200);
    assert.equal(e.fila().estado,'sincronizado');
    assert.equal(e.tablas.preparaciones.get(clave).asignaciones[0].completa,true);
    await e.enviar(200);
    assert.equal(e.envios.length,5);
    for(const envio of e.envios){
        assert.equal(envio.idOperacion,original.idOperacion);
        assert.equal(envio.idAsignacion,original.idAsignacion);
        assert.equal(envio.cantidad,original.cantidad);
        assert.deepEqual(envio,e.envios[0]);
    }
});

test('Capturas y correcciones mantienen cero y el mismo identificador incluso si se corta la red',async()=>{
    for(const tipoOperacion of [undefined,'CONTEO','CORRECCION']){
        const e=entorno({op:{...original,idAsignacion:undefined,tipoOperacion,cantidad:'0',cajas:'0',
            cantidadAnterior:tipoOperacion==='CORRECCION'?'15':undefined}});
        await e.enviar(0);
        assert.equal(e.fila().estado,'incierto');
        await e.enviar(200);
        assert.equal(e.fila().estado,'sincronizado');
        assert.equal(e.envios[0].cantidad,'0');
        assert.deepEqual(e.envios[1],e.envios[0]);
        if(tipoOperacion==='CORRECCION')assert.equal(e.envios[1].cantidadAnterior,'15');
    }
});

test('Cancelar, usar otra cuenta o sincronizar desde Windows deja intacto el conflicto',async()=>{
    for(const opciones of [{aceptar:false},{usuario:'OTRO'},{android:false}]){
        const e=entorno(opciones);
        await e.enviar(200);
        assert.equal(e.envios.length,0);
        assert.deepEqual(e.fila(),original);
    }
});

test('La lectura transaccional descarta otra toma y operaciones ya confirmadas',async()=>{
    const e=entorno();
    assert.equal(await e.db.tomarParaEnvio('otra',original.idOperacion),null);
    assert.equal(await e.db.tomarParaEnvio(clave,'confirmado'),null);
    assert.deepEqual(e.fila(),original);
});
