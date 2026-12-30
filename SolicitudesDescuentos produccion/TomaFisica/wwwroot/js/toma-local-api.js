/* Canal de comunicación Windows/Android -> transporte local -> IIS TOMAFIS -> Oracle.
 * Sin consultas SQL locales; IndexedDB guarda solo preparaciones de captura y conteos. */
(() => {
'use strict';
const $ = id => document.getElementById(id);
const DB = window.TomaOfflineDB;
const api = (path, options = {}) => fetch('/api/' + path, {
    cache:'no-store',
    ...options,
    headers:{'Accept':'application/json',...(options.method==='POST'?{'X-Toma-Local':'1'}:{}),...(options.headers||{})}
});
const norm = value => String(value ?? '').trim().toUpperCase();
function aviso(texto, error = false) {
    for (const id of ['mensajeConexion','mensajeTomasIis']) {
        $(id).textContent = texto;
        $(id).className = 'mensaje '+(error?'error':'ok');
    }
}
async function leer(respuesta) {
    const json = await respuesta.json().catch(()=>null);
    if (!respuesta.ok || !json?.ok)
        throw new Error(json?.mensaje || json?.detail ||
            (respuesta.status===401?'Inicie sesión con el servidor TOMAFIS.':'Error HTTP '+respuesta.status));
    return json;
}
function setConectado(ok, usuario='') {
    $('opcionesServidor').hidden = !ok;
    $('formLoginIis').hidden = ok;
    // No repetir «Iniciar sesión» cuando las tomas del servidor ya están disponibles.
    $('irLoginTomas').hidden = ok;
    $('estadoIis').textContent = ok ? 'Sesión: '+usuario : 'Sin iniciar sesión';
    if (ok) {
        $('passwordIis').value='';
        try{localStorage.setItem('toma-identidad-activa',norm(usuario));}catch{}
    }
}
let versionLista=0,tomasServidor=[],modoLista='',cargandoLista=false,descargandoToma=false;
function filtrarTomasServidor(tomas,entrada){
    const v=String(entrada??'').trim();
    if(!v)return tomas;
    return /^[0-9]{1,10}$/.test(v)?tomas.filter(t=>Number(t.secuencia)===Number(v)):[];
}
function renderizarTomasServidor(seleccionar=false){
    const entrada=$('consecutivoIis').value.trim(),select=$('tomasIis');
    const previo=select.value;
    const visibles=modoLista===$('etapaIis').value?filtrarTomasServidor(tomasServidor,entrada):[];
    select.replaceChildren(new Option(visibles.length?'Seleccione una toma':'No hay tomas coincidentes',''));
    for(const t of visibles)select.add(new Option('Toma '+t.secuencia+' · '+t.codBodega+' · '+(t.desBodega||''),String(t.secuencia)));
    if(seleccionar&&entrada&&visibles.length===1)select.value=String(visibles[0].secuencia);
    else if(visibles.some(t=>String(t.secuencia)===previo))select.value=previo;
    else select.value='';
    select.disabled=cargandoLista||descargandoToma||!visibles.length;
    $('prepararTomaIis').disabled=cargandoLista||descargandoToma||!select.value;
    if(entrada&&!visibles.length)aviso('La toma '+entrada+' no está disponible para esta etapa. Borre el consecutivo para ver todas las tomas.',true);
    else if(select.value)aviso('Toma '+select.value+' seleccionada. Puede descargarla.');
    else if(!visibles.length)aviso('No hay tomas disponibles para esta etapa.',true);
    else aviso(visibles.length+' tomas disponibles. Seleccione una.');
}
async function listar(consecutivo=''){
    if(descargandoToma)return;
    const modo=$('etapaIis').value,version=++versionLista;
    cargandoLista=true;tomasServidor=[];modoLista='';
    $('tomasIis').disabled=true;$('buscarTomaIis').disabled=true;$('prepararTomaIis').disabled=true;
    $('tomasIis').replaceChildren(new Option('Consultando IIS...',''));
    try{
        const datos=await leer(await api('tomas?modo='+encodeURIComponent(modo)));
        if(version!==versionLista)return;
        tomasServidor=Array.isArray(datos.tomas)?datos.tomas:[];modoLista=modo;
        cargandoLista=false;
        renderizarTomasServidor(Boolean(consecutivo||$('consecutivoIis').value.trim()));
    }catch(e){
        if(version===versionLista){$('tomasIis').replaceChildren(new Option('Sin tomas',''));aviso(e.message,true);}
    }finally{
        if(version===versionLista){cargandoLista=false;$('buscarTomaIis').disabled=false;}
    }
}
function buscarConsecutivoIis(){
    const entrada=$('consecutivoIis').value.trim(),n=Number(entrada);
    if(entrada&&(!/^[0-9]{1,10}$/.test(entrada)||!Number.isSafeInteger(n)||n<=0||n>2147483647)){
        aviso('Digite un consecutivo válido.',true);return;
    }
    void listar(entrada?String(n):'');
}
$('buscarTomaIis').addEventListener('click',buscarConsecutivoIis);
$('consecutivoIis').addEventListener('input',()=>{if(!cargandoLista&&!descargandoToma)renderizarTomasServidor(true);});
$('consecutivoIis').addEventListener('keydown',e=>{
    if(e.key==='Enter'||e.code==='NumpadEnter'||e.keyCode===13){e.preventDefault();if(!$('buscarTomaIis').disabled&&!e.repeat)buscarConsecutivoIis();}
});
$('tomasIis').addEventListener('change',()=>{
    $('consecutivoIis').value=$('tomasIis').value;renderizarTomasServidor(true);
});
$('formLoginIis').addEventListener('submit',async e=>{
    e.preventDefault();
    $('entrarIis').disabled=true;
    aviso('Validando usuario en IIS TOMAFIS...');
    try {
        const datos=await leer(await api('login',{method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({usuario:$('usuarioIis').value,password:$('passwordIis').value})}));
        setConectado(true,datos.usuario);
        document.dispatchEvent(new CustomEvent('tomafisica:sesion',{detail:{usuario:datos.usuario}}));
        aviso('Conectado a la web. Seleccione la etapa y descargue la toma.');
        await listar();
    } catch (e) {aviso(e.message,true);}
    finally {$('entrarIis').disabled=false;}
});
$('actualizarTomasIis').addEventListener('click',()=>{
    const entrada=$('consecutivoIis').value.trim();
    void listar(/^[0-9]+$/.test(entrada)?String(Number(entrada)):'');
});
$('etapaIis').addEventListener('change',()=>{
    const entrada=$('consecutivoIis').value.trim();
    void listar(/^[0-9]+$/.test(entrada)?String(Number(entrada)):'');
});
$('salirIis').addEventListener('click',async()=>{
    await api('salir',{method:'POST'});
    setConectado(false);
    document.dispatchEvent(new CustomEvent('tomafisica:sesion-cerrada'));
    aviso('Sesión remota cerrada. Puede seguir capturando tomas ya preparadas.');
});
$('prepararTomaIis').addEventListener('click',async()=>{
    const secuencia=Number($('tomasIis').value);
    const modo=$('etapaIis').value;
    if(descargandoToma||cargandoLista)return;
    if (!Number.isSafeInteger(secuencia)||secuencia<=0||modoLista!==modo||
        !filtrarTomasServidor(tomasServidor,$('consecutivoIis').value).some(t=>Number(t.secuencia)===secuencia)) {
        aviso('Seleccione una toma válida que coincida con el consecutivo.',true);return;
    }
    descargandoToma=true;
    for(const id of ['prepararTomaIis','buscarTomaIis','tomasIis','consecutivoIis','etapaIis','actualizarTomasIis'])$(id).disabled=true;
    aviso('Descargando datos de captura desde IIS...');
    try {
        await DB.comprobarNuevaDescarga();
        const datos=await leer(await api('preparar?secuencia='+secuencia+'&modo='+modo));
        const estado=await leer(await api('estado'));
        if (norm(estado.usuario)!==norm(datos.usuario) ||
            (estado.cia && norm(estado.cia)!==norm(datos.cia)) ||
            (estado.sucursal && norm(estado.sucursal)!==norm(datos.sucursal)))
            throw new Error('La preparación no corresponde al usuario autenticado.');
        const clave=await DB.guardarPreparacion(datos);
        document.dispatchEvent(new CustomEvent('tomafisica:preparada',{detail:{clave,reconteoCiego:!!datos.reconteoCiego}}));
        aviso(datos.reconteoCiego?'Reconteos asignados descargados. Vaya a Consulta; puede trabajar sin internet.':'Toma '+secuencia+', etapa '+modo+', preparada localmente. Puede desconectar internet y contar.');
    } catch(e) {aviso(e.message,true);}
    finally {
        descargandoToma=false;
        for(const id of ['buscarTomaIis','consecutivoIis','etapaIis','actualizarTomasIis'])$(id).disabled=false;
        $('tomasIis').disabled=!filtrarTomasServidor(tomasServidor,$('consecutivoIis').value).length;
        $('prepararTomaIis').disabled=!$('tomasIis').value;
    }
});
$('sincronizarIis').addEventListener('click',async()=>{
    if ($('sincronizarIis').disabled) return;
    $('sincronizarIis').disabled=true;
    try {
    const clave=$('preparacion').value;
    if (!clave) {aviso('Seleccione una toma preparada.',true);return;}
    const preparada=await DB.obtenerPreparacion(clave);
    if(!preparada) {aviso('No se encontró la preparación.',true);return;}
    const sesion=await api('estado').then(x=>x.json());
    if(!sesion.ok||norm(sesion.usuario)!==norm(preparada.usuario)||
        (sesion.cia&&norm(sesion.cia)!==norm(preparada.cia))||
        (sesion.sucursal&&norm(sesion.sucursal)!==norm(preparada.sucursal))) {
        aviso('Inicie sesión en IIS con el mismo usuario que preparó esta toma.',true);return;
    }
    const pendientes=(await DB.listarConteos(clave))
        .filter(DB.puedeEnviarConteo);
    const reintentos=pendientes.filter(x=>x.estado==='conflicto').length;
    const codigosPendientes=preparada.reconteoCiego?[]:(await DB.listarCodigosIdentidad(preparada)).filter(x=>x.estado!=='sincronizado');
    if(!pendientes.length&&!codigosPendientes.length){aviso('No hay conteos ni códigos pendientes de sincronizar.');return;}
    const avisoConflictos=reintentos?' También se reintentarán los registros en conflicto ('+reintentos+') incluidos en el total.':'';
    if(!confirm('¿Enviar '+pendientes.length+' conteos y '+codigosPendientes.length+' códigos de barras al servidor?'+avisoConflictos+' Las correcciones explícitas actualizarán solo la cantidad física si el valor original no cambió.'))return;
    let codOk=0,codError=0;
    for(const op of codigosPendientes){
        try{
            const respuesta=await api('sincronizar',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({
                tipoOperacion:'CODBAR',idOperacion:op.idOperacion,secuencia:op.secuencia,modo:op.modo,
                codigoArticulo:op.codigoArticulo,codigoBarras:op.codigoBarras})});
            const datos=await respuesta.json().catch(()=>null);
            if(respuesta.ok&&datos?.ok===true){await DB.estadoCodigoPendiente(op.idOperacion,'sincronizado',datos.mensaje);codOk++;}
            else{await DB.estadoCodigoPendiente(op.idOperacion,respuesta.status===409?'conflicto':respuesta.status===400?'error':'incierto',datos?.mensaje||'Sin confirmación');codError++;}
        }catch(e){await DB.estadoCodigoPendiente(op.idOperacion,'incierto',e.message);codError++;}
    }
    document.dispatchEvent(new CustomEvent('tomafisica:codigos'));
    $('resumenCodigosSync').textContent=codOk+' códigos confirmados; '+codError+' pendientes/conflictos.';
    if(codError){aviso('Hay códigos sin confirmar. Revise sus mensajes en Contar; corrija o quite el pendiente antes de enviar conteos.',true);return;}
    let ok=0, conflictos=0, errores=0, inciertos=0;
    let detalleFallo = '';
    const informarEnvio = (texto, error = false) => {
        aviso(texto,error);
        const destino=$('mensajeSync');
        if(destino) {
            destino.textContent=texto;
            destino.className='mensaje'+(error?' error':' ok');
        }
    };
    try {
        // No existe conexión directa con la base. El POST llega al servidor IIS,
        // que ejecuta las validaciones y la transacción Oracle.
        for(const pendiente of pendientes){
            // Congelar el payload antes de enviarlo. Un reintento mantiene el mismo ID.
            const op=await DB.tomarParaEnvio(clave,pendiente.idOperacion);
            if(!op) continue;
            informarEnvio('Sincronizando '+(ok+conflictos+errores+inciertos+1)+' de '+pendientes.length+'...');
            let respuesta, datos;
            try {
                const body=JSON.stringify({
                    idOperacion:op.idOperacion,secuencia:op.secuencia,modo:op.modo,
                    localiza:op.localiza,codigoArticulo:op.codigoArticulo,
                    cantidad:op.cantidad,origen:op.origen,batch:op.batch,
                    tipoOperacion:op.tipoOperacion,cantidadAnterior:op.cantidadAnterior,idAsignacion:op.idAsignacion
                });
                for(let intento=0; intento<3; intento++){
                    respuesta=await api('sincronizar',{method:'POST',
                        headers:{'Content-Type':'application/json'},body});
                    datos=await respuesta.json().catch(()=>null);
                    if(respuesta.status!==503 || datos?.codigo!=='BLOQUEO_TEMPORAL' || intento===2) break;
                    informarEnvio('Oracle ocupado; reintentando el mismo conteo sin duplicarlo...');
                    await new Promise(resolve=>setTimeout(resolve,750*(intento+1)));
                }
            } catch(e) {
                detalleFallo = 'Sin respuesta del servidor: '+e.message;
                await DB.actualizarEstado(op.idOperacion,'incierto',
                    'Sin confirmación desde IIS; reenviar con el mismo identificador.');
                inciertos++;
                break;
            }
            if(respuesta.ok && datos?.ok===true) {
                await DB.actualizarEstado(op.idOperacion,'sincronizado',datos.mensaje||'Confirmado en Oracle.');
                ok++;
            } else if(respuesta.status===409 || respuesta.status===404 ||
                (respuesta.status===400 && pendiente.estado==='conflicto')) {
                await DB.actualizarEstado(op.idOperacion,'conflicto',datos?.mensaje||'Conflicto: no se sobrescribe.');
                conflictos++;
            } else if(respuesta.status===503 && datos?.codigo==='BLOQUEO_TEMPORAL') {
                await DB.actualizarEstado(op.idOperacion,'incierto',datos.mensaje);
                inciertos++;
                // No detener el resto de los registros por un bloqueo temporal.
                continue;
            } else if(respuesta.status===400) {
                await DB.actualizarEstado(op.idOperacion,'error',datos?.mensaje||'Validación rechazada.');
                errores++;
            } else {
                detalleFallo = (datos?.codigo ? datos.codigo+' · ' : '') +
                    (datos?.mensaje || 'El servidor respondió HTTP '+respuesta.status+
                     '. No se pudo confirmar el registro.');
                await DB.actualizarEstado(op.idOperacion,'incierto',detalleFallo);
                inciertos++;
                break;
            }
        }
        document.dispatchEvent(new CustomEvent('tomafisica:sync-fin',{detail:{clave,ok,conflictos,errores,inciertos}}));
        document.dispatchEvent(new CustomEvent('tomafisica:preparada',{detail:{clave,permanecer:true}}));
        informarEnvio('Códigos: '+codOk+' confirmados. Conteos: '+ok+' confirmados, '+conflictos+' conflictos, '+
            errores+' errores, '+inciertos+' sin confirmar.'+
            (conflictos && window.TomaAndroid ? '\nPuede reintentar los conflictos con Sincronizar con IIS después de revisar el motivo.' : '')+
            (detalleFallo ? '\nEnvío detenido: '+detalleFallo+
              '\nLos conteos no confirmados siguen guardados localmente. Corrija el servidor y reintente.' : ''),
            conflictos+errores+inciertos>0);
    } catch(e) {informarEnvio('No se completó la sincronización: '+e.message,true);}
    } catch(e) { aviso('No se pudo iniciar la sincronización: '+e.message,true); }
    finally {$('sincronizarIis').disabled=false;}
});
api('estado').then(x=>x.json()).then(x=>{if(x.ok&&x.usuario){setConectado(true,x.usuario);document.dispatchEvent(new CustomEvent('tomafisica:sesion-recuperada',{detail:{usuario:x.usuario}}));return listar();}})
    .catch(()=>{});
})();