/* Conteo desconectado: ninguna petición durante la captura. Sólo sincroniza al pulsar el botón. */
(async function () {
    'use strict';
    const $ = id => document.getElementById(id);
    const DB = window.TomaOfflineDB;
    const esAndroid = location.origin === 'https://appassets.androidplatform.net' && !!window.TomaAndroid;
    if(esAndroid) document.documentElement.classList.add('apk-android');
    const esLocal = esAndroid || ['localhost','127.0.0.1','[::1]'].includes(location.hostname);
    // La captura en la web remota queda prohibida; la única UI de conteos es localhost.
    if (!esLocal) {
        document.querySelectorAll('button,input,select').forEach(x=>x.disabled=true);
        $('avisoGeneral').textContent = 'Los conteos offline solo se realizan en TomaFisica.Local o TomaFisica.Android.';
        return;
    }
    const base = new URL('../', location.href);
    const urlIdentidad = new URL('ConteoTomaFisica/OfflineIdentidad', base);
    const urlSync = new URL('ConteoTomaFisica/OfflineSincronizar', base);
    const upper = x => String(x ?? '').trim().toUpperCase();
    const cantidadValida = x => /^[0-9]{1,10}(?:[.,][0-9]{1,4})?$/.test(String(x??'').trim());
    // Producto y suma exactos; redondear una sola vez a cuatro decimales.
    function calcularCantidadTotal(cajas,sueltas,multiplo) {
        cajas=String(cajas??'').trim().replace(',','.');
        sueltas=String(sueltas??'').trim().replace(',','.');
        if(!cajas&&!sueltas)throw new Error('Digite cajas o unidades sueltas. Para un conteo cero, indique 0.');
        if(cajas&&!cantidadValida(cajas))throw new Error('Cantidad de cajas inválida (máximo 4 decimales).');
        if(sueltas&&!cantidadValida(sueltas))throw new Error('Unidades sueltas inválidas (máximo 4 decimales).');
        function partes(v) {
            const s=String(v??'').trim().replace(',','.');
            if(!/^[0-9]{1,10}(?:\.[0-9]{1,12})?$/.test(s)) throw new Error('Cantidad o múltiplo de caja inválido.');
            const [e,d='']=s.split('.');
            return [BigInt(e+d),d.length];
        }
        const [a,da]=partes(cajas||'0'),[u,du]=partes(sueltas||'0');
        let b=0n,db=0;
        if(a>0n){
            if(multiplo==null)throw new Error('No se descargó el múltiplo de caja. Actualice la toma o registre solo unidades sueltas.');
            [b,db]=partes(multiplo);
            if(b<=0n)throw new Error('El artículo no tiene un múltiplo de caja válido. Revise el catálogo.');
        }
        let dec=Math.max(da+db,du);
        let n=a*b*10n**BigInt(dec-da-db)+u*10n**BigInt(dec-du);
        if(dec>4) {
            const divisor=10n**BigInt(dec-4);
            n=(n+divisor/2n)/divisor;dec=4;
        }
        const unidades=10n**BigInt(dec);
        if(n>=10000000000n*unidades) throw new Error('La cantidad final supera el máximo permitido.');
        const fraccion=dec?String(n%unidades).padStart(dec,'0').replace(/0+$/,''):'';
        return String(n/unidades)+(fraccion?'.'+fraccion:'');
    }
    // Las operaciones antiguas guardaban un total editable. No deducir cajas
    // ni volver a multiplicar ese importe; mostrarlo como unidades sueltas.
    function cantidadesGuardadas(op,multiplo){
        if(!op)return {cajas:'',sueltas:'',total:''};
        const total=String(op.cantidad??'');
        if(op.unidadesSueltas!=null){
            const cajas=String(op.cajas??''),sueltas=String(op.unidadesSueltas);
            try{if(Number(calcularCantidadTotal(cajas,sueltas,multiplo))===Number(total))
                return {cajas,sueltas,total};}catch{}
        }
        return {cajas:'',sueltas:total,total};
    }
    function crearCamposCantidades(multiplo,op){
        const datos=cantidadesGuardadas(op,multiplo);
        const grupo=document.createElement('div');grupo.className='reconteo-cantidades';
        function campo(labelText,valor,lectura=false){
            const wrapper=document.createElement('div'),label=document.createElement('label'),input=document.createElement('input');
            label.textContent=labelText;input.setAttribute('aria-label',labelText);
            input.className='form-control';input.inputMode=lectura?'none':'decimal';input.value=valor;
            input.readOnly=lectura;input.enterKeyHint=lectura?'done':'next';
            wrapper.append(label,input);grupo.append(wrapper);return input;
        }
        const cajas=campo('Cajas',datos.cajas),sueltas=campo('Unidades sueltas',datos.sueltas),
            total=campo('Cantidad final (unidades)',datos.total,true);
        sueltas.enterKeyHint='done';
        const calcular=()=>{
            total.value='';
            const resultado=calcularCantidadTotal(cajas.value,sueltas.value,multiplo);
            total.value=resultado;return resultado;
        };
        const actualizar=()=>{try{calcular();}catch{}};
        for(const input of [cajas,sueltas])input.addEventListener('input',actualizar);
        return {grupo,cajas,sueltas,total,calcular};
    }
    const filaKey = (l,a) => upper(l) + '|' + upper(a);
    let snapshot = null, preparando = false, sincronizando = false, filas = [];
    let verConCantidad = false;
    let preparaciones = [], guardandoLocal = false, temporizadorLocal = null, articuloPrecargado = '';
    let escaneandoCamara = false, guardandoCodigo = false;
    const selectoresPreparados = [ ['preparacion','consecutivoPreparada','buscarTomaPreparada','mensajeTomaPreparada'],
        ['selectTomaCaptura','consecutivoCaptura','buscarTomaCaptura','mensajeTomaCaptura'],
        ['selectTomaConsulta','consecutivoConsulta','buscarTomaConsulta','mensajeTomaConsulta'] ];
    function etapaNombre(modo) { return String(modo)==='3'?'Verificación':'Conteo '+modo; }
    function bloquearCambioToma() { return preparando || sincronizando || guardandoLocal || escaneandoCamara || guardandoCodigo || $('sincronizarIis').disabled; }
    const compararUbicacion=(a,b)=>upper(a).localeCompare(upper(b),'es',{numeric:true,sensitivity:'base'}) ||
        upper(a).localeCompare(upper(b),'es');
    function ordenarReconteos(tareas){
        return tareas.slice().sort((a,b)=>Number(!!a.requiereLocalizacion)-Number(!!b.requiereLocalizacion)||compararUbicacion(a.localiza,b.localiza)||
            compararUbicacion(a.articulo,b.articulo));
    }
    function filtrarPreparacionesPorConsecutivo(lista,valor){
        const v=String(valor??'').trim();
        if(!v)return lista;
        return /^[0-9]{1,10}$/.test(v)?lista.filter(p=>Number(p.secuencia)===Number(v)):[];
    }
    function mostrarOpcionesPreparadas(sel,valor){
        const lista=$(sel), coincidencias=filtrarPreparacionesPorConsecutivo(preparaciones,valor);
        const anterior=lista.value;
        lista.replaceChildren(new Option(coincidencias.length?'Seleccione una toma':'No hay tomas coincidentes',''));
        for(const p of coincidencias)
            lista.add(new Option('Toma '+p.secuencia+' · '+(p.reconteoCiego?'Reconteos asignados':etapaNombre(p.modo))+' · '+p.bodega+' · '+p.usuario,p.clave));
        lista.disabled=!coincidencias.length;
        lista.value=coincidencias.some(p=>p.clave===anterior)?anterior:
            coincidencias.some(p=>p.clave===snapshot?.clave)?snapshot.clave:'';
        return coincidencias;
    }
    function sincronizarSelectores(key) {
        const p=preparaciones.find(x=>x.clave===key);
        for (const [sel,entrada] of selectoresPreparados) {
            $(entrada).value=p?String(p.secuencia):'';
            mostrarOpcionesPreparadas(sel,$(entrada).value);
            $(sel).value=key;
        }
    }
    async function seleccionarPreparada(key, mensajeId) {
        if (bloquearCambioToma()) { sincronizarSelectores(snapshot?.clave||''); mensaje(mensajeId,'Espere a que termine la operación actual.','error'); return; }
        if (!key || !preparaciones.some(p=>p.clave===key)) { sincronizarSelectores(snapshot?.clave||''); mensaje(mensajeId,'Seleccione una toma preparada.','error'); return; }
        sincronizarSelectores(key);
        await cargarPreparacion(key);
        mensaje(mensajeId, snapshot?.clave===key?'Toma '+snapshot.secuencia+' · '+etapaNombre(snapshot.modo)+' seleccionada.':'No se pudo cargar la toma.', snapshot?.clave===key?'ok':'error');
        if (mensajeId==='mensajeTomaConsulta') void consultarLocal();
    }
    for (const [sel,entrada,boton,msg] of selectoresPreparados) {
        $(sel).addEventListener('change',()=>void seleccionarPreparada($(sel).value,msg));
        const buscar=()=>{
            const valor=$(entrada).value.trim(), n=Number(valor);
            if (!/^[0-9]{1,10}$/.test(valor)||!Number.isSafeInteger(n)||n<=0||n>2147483647) { mensaje(msg,'Digite un consecutivo válido.','error'); return; }
            let coincidencias=mostrarOpcionesPreparadas(sel,valor);
            if(snapshot) {
                const mismaSesion=coincidencias.filter(p=>upper(p.usuario)===upper(snapshot.usuario)&&upper(p.cia)===upper(snapshot.cia)&&upper(p.sucursal)===upper(snapshot.sucursal));
                if(mismaSesion.length) coincidencias=mismaSesion;
                const mismaEtapa=coincidencias.filter(p=>String(p.modo)===String(snapshot.modo));
                if(mismaEtapa.length) coincidencias=mismaEtapa;
            }
            if(coincidencias.length!==1) {
                mensaje(msg,coincidencias.length?'Hay varias preparaciones para ese consecutivo. Seleccione la etapa y el usuario en la lista.':'La toma '+n+' no está descargada en este dispositivo. Prepárela desde Tomas.','error'); return;
            }
            void seleccionarPreparada(coincidencias[0].clave,msg);
        };
        $(entrada).addEventListener('input',()=>{
            if(bloquearCambioToma())return;
            const coincidencias=mostrarOpcionesPreparadas(sel,$(entrada).value);
            const valor=$(entrada).value.trim();
            mensaje(msg,valor&&!coincidencias.length?
                'No hay toma local con ese consecutivo. La toma descargada no se ha cambiado. Busque en Tomas para descargar otra.':'',
                valor&&!coincidencias.length?'error':'');
        });
        $(boton).addEventListener('click',buscar);
        $(entrada).addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();buscar();}});
    }
    let articulos = new Map(), codigos = new Map(), localizaciones = new Set(),
        origenes = new Set(), batches = new Set(), previos = new Map();

    function estado(texto, tipo='') {
        const aviso = $('avisoGeneral'); aviso.textContent = texto;
        aviso.className = 'alerta' + (tipo ? ' '+tipo : '');
    }
    function mensaje(id, texto, tipo='') {
        const e = $(id); e.textContent = texto || '';
        e.className = 'mensaje' + (tipo ? ' '+tipo : '');
    }
    function conexion() {
        const online = navigator.onLine;
        $('conexion').className = 'estado ' + (online ? 'online':'offline');
        $('conexion').textContent = esLocal ? 'App local (sin internet durante la captura)' :
            (online ? 'Red disponible (sincronización manual)' : 'Sin conexión');
    }
    addEventListener('online', conexion);
    addEventListener('offline', conexion);
    conexion();

    function seleccionarCatalogos(data) {
        articulos = new Map((data.articulos || []).map(x => [upper(x.codigo),x]));
        codigos = new Map((data.codigos || []).map(x => [upper(x.barras),upper(x.articulo)]));
        localizaciones = new Set((data.localizaciones || []).map(upper));
        origenes = new Set((data.origenes || []).map(x => String(x.codigo)));
        batches = new Set((data.batches || []).map(x => upper(x.batch)+'|'+upper(x.articulo)));
        previos = new Map((data.detalles || []).map(x => [filaKey(x.localiza,x.articulo),x]));

    }
    function identidadLocal(){
        try{return localStorage.getItem('toma-identidad-activa')||'';}catch{return '';}
    }
    function limpiarPreparacionVisible(){
        snapshot=null;filas=[];seleccionarCatalogos({});
        $('guardar').disabled=true;$('formCaptura').hidden=true;
        $('avisoReconteoCaptura').hidden=true;
        document.documentElement.classList.remove('reconteo-ciego');
        if(esAndroid) $('filtrosReconteo').hidden=true;
        $('listaConsultaLocal').replaceChildren();$('tituloResultadoLocal').textContent='';
        $('ultimosLista').replaceChildren();$('registros').replaceChildren();
        $('datosToma').textContent='';$('resumen').textContent='';$('pendientes').textContent='0 pendientes';
        for(const id of ['infoSecuenciaLocal','infoBodegaLocal','infoTipoLocal','infoEstadoLocal','fechaPreparacion'])
            $(id).textContent='—';
    }
    async function cargarPreparaciones(seleccionar = '') {
        const identidad=identidadLocal();
        const todas = (await DB.listarPreparaciones()).filter(x=>!identidad||upper(x.usuario)===identidad);
        preparaciones = todas;
        for (const [sel] of selectoresPreparados) {
            const lista=$(sel);
            lista.replaceChildren(new Option(todas.length?'Seleccione una toma':'No hay tomas preparadas',''));
            lista.disabled=!todas.length;
            for(const p of todas)
                lista.add(new Option('Toma '+p.secuencia+' · '+(p.reconteoCiego?'Reconteos asignados':etapaNombre(p.modo))+' · '+p.bodega+' · '+p.usuario,p.clave));
        }
        if (!todas.length) {
            limpiarPreparacionVisible();
            estado('No hay datos offline. Conéctese y prepare una toma desde Tomas.', 'error');
            return;
        }
        const key = [seleccionar,snapshot?.clave].find(k=>k&&todas.some(x=>x.clave===k)) || todas[0].clave;
        sincronizarSelectores(key);
        await cargarPreparacion(key);
    }
    async function cargarPreparacion(key) {
        if (sincronizando) return;
        const locAnterior=snapshot?.clave===key?$('localiza').value:'';
        preparando = true;
        clearTimeout(temporizadorLocal); temporizadorLocal=null; articuloPrecargado='';
        try {
            snapshot = await DB.obtenerPreparacion(key);
            if (!snapshot || (identidadLocal() && upper(snapshot.usuario)!==identidadLocal()))
                throw new Error('No se encontró una toma preparada para el usuario actual.');
            seleccionarCatalogos(snapshot);
            await refrescarCodigosPendientes();
            sincronizarSelectores(key);
            for (const b of document.querySelectorAll('[data-etapa]')) {
                const activo=b.dataset.etapa===String(snapshot.modo);
                b.className='boton '+(activo?'principal':'secundario');
                b.setAttribute('aria-pressed',String(activo));
            }
            $('fechaPreparacion').textContent = 'Preparado: ' +
                new Date(snapshot.preparadoEn).toLocaleString('es-CR');
            $('infoSecuenciaLocal').textContent = String(snapshot.secuencia);
            $('infoBodegaLocal').textContent = snapshot.bodega +
                (snapshot.descripcionBodega ? ' - '+snapshot.descripcionBodega : '');
            $('infoTipoLocal').textContent = snapshot.reconteoCiego?'Reconteo asignado':'Conteo ' + snapshot.modo;
            $('infoEstadoLocal').textContent = 'Offline';
            $('datosToma').textContent = 'Usuario: '+snapshot.usuario+
                ' · '+snapshot.articulos.length+' artículos · '+
                snapshot.localizaciones.length+' localizaciones';
            $('instruccionCapturaLocal').textContent = 'Localización → artículo → cajas → unidades sueltas → batch.';
            $('guardar').disabled = !!snapshot.reconteoCiego;
            $('formCaptura').hidden = !!snapshot.reconteoCiego;
            $('avisoReconteoCaptura').hidden = !snapshot.reconteoCiego;
            document.documentElement.classList.toggle('reconteo-ciego',!!snapshot.reconteoCiego);
            if(esAndroid){
                verConCantidad=false;
                $('filtrosReconteo').hidden=!snapshot.reconteoCiego;
            }
            $('formCaptura').reset();
            try { $('localiza').value=locAnterior||localStorage.getItem('toma-localiza:'+key)||''; }
            catch { $('localiza').value=locAnterior; }
            $('metaArticuloLocal').textContent='';
            $('labelBatchLocal').textContent='Batch (opcional)';
            limpiarValidacionCampos();
            $('descripcionArticulo').textContent = 'Escanee o digite un artículo.';
            mensaje('mensajeCaptura','');
            await refrescarFilas();
            estado('Modo local listo. Los datos de esta preparación se consultan sin internet.', 'ok');
            if (!$('pasoCaptura').hidden && !snapshot.reconteoCiego) enfocarCampo($('localiza').value?'codigo':'localiza');
            if (!$('pasoConsulta').hidden) void consultarLocal();
        } catch(e) {
            limpiarPreparacionVisible();
            estado(e.message,'error');
        } finally { preparando = false; }
    }
    function mostrarVentana(tipo) {
        const capturar = tipo === 'capturar';
        $('capturarContenido').hidden = !capturar;
        $('consultarContenido').hidden = capturar;
        $('tabCapturar').className = 'boton '+(capturar ? 'principal':'secundario');
        $('tabConsultar').className = 'boton '+(!capturar ? 'principal':'secundario');
        $('tabCapturar').setAttribute('aria-selected', String(capturar));
        $('tabConsultar').setAttribute('aria-selected', String(!capturar));
        if (!capturar) void consultarLocal();
    }
    function pintarElemento(celda,texto) {
        const span=document.createElement('span');
        span.textContent=texto==null||texto==='' ? '-' : String(texto);
        celda.appendChild(span);
    }
    // Tarjetas de consulta con la estructura visual de ConteoTomaFisica/Index
    // (consulta-item, consulta-conteos y editor desplegable).
    function crearConteoLocal(etiqueta, valor, activo) {
        const box = document.createElement('div');
        box.className = 'consulta-conteo' + (activo ? ' activo' : '');
        const label = document.createElement('div');
        label.className = 'consulta-conteo-label';
        label.textContent = etiqueta;
        const dato = document.createElement('div');
        dato.className = 'consulta-conteo-valor';
        dato.textContent = valor === null || valor === undefined || valor === '' ? '-' : String(valor);
        box.append(label,dato);
        return box;
    }
    function validarEdicionLocal(fila, cantidadEntrada, origenEntrada, batchEntrada) {
        if (!snapshot || fila.clave !== snapshot.clave || !['pendiente','error'].includes(fila.estado))
            throw new Error('Solo es posible editar conteos locales pendientes o con error.');
        const localiza = upper(fila.localiza);
        const articuloKey = upper(fila.codigoArticulo);
        validarFormatoLocalizacion(localiza);
        if (!articulos.has(articuloKey))
            throw new Error('El artículo no existe en la preparación descargada.');
        const referencia = previos.get(filaKey(localiza,articuloKey));
        const modo = String(snapshot.modo);
        if (modo === '2' && (referencia?.conteo1 == null || Number(referencia.conteo1)<0))
            throw new Error('No existe Conteo 1 confirmado para esta línea.');
        if (modo === '3' && (referencia?.conteo2 == null || Number(referencia.conteo2)<0))
            throw new Error('No existe Conteo 2 confirmado para esta línea.');
        const contado = modo === '1' ? referencia?.conteo1 : modo === '2' ? referencia?.conteo2 : referencia?.conteo3;
        if (contado != null) throw new Error('Este conteo ya estaba registrado en Oracle.');
        const cantidad = String(cantidadEntrada ?? '').trim().replace(',','.');
        if (!/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(cantidad) || Number(cantidad)>=10000000000)
            throw new Error('La cantidad debe ser cero o positiva, con máximo 4 decimales.');
        const origen = '18';
        const batch = upper(batchEntrada);
        if (batch.length > 30) throw new Error('El batch no puede superar 30 caracteres.');
        return {secuencia:snapshot.secuencia,modo,localiza,codigoArticulo:articuloKey,cantidad,origen,batch};
    }
    function crearEditorLocal(fila, contenedor, botonEditar) {
        // No toca Oracle: conserva el idOperacion y actualiza IndexedDB.
        if (!['pendiente','error'].includes(fila.estado)) return;
        const editor = document.createElement('div');
        editor.className = 'consulta-editar';
        const titulo = document.createElement('div');
        titulo.className = 'consulta-articulo';
        titulo.textContent = 'Editar línea · ' + fila.codigoArticulo + ' · ' + fila.localiza;
        const grid = document.createElement('div');
        grid.className = 'consulta-editar-grid';
        function campo(etiqueta, control) {
            const wrapper = document.createElement('div');
            const label = document.createElement('label');
            label.className = 'campo-label';
            label.textContent = etiqueta;
            wrapper.append(label,control);
            return wrapper;
        }
        const cantidades=crearCamposCantidades(articulos.get(upper(fila.codigoArticulo))?.multiploCaja,fila);
        const cantidad=cantidades.total;
        const batch = document.createElement('input');
        batch.className = 'form-control text-uppercase';
        batch.maxLength = 30;
        batch.value = fila.batch || '';
        grid.append(campo('Batch',batch));
        editor.append(titulo,cantidades.grupo);
        const acciones = document.createElement('div');
        acciones.className = 'consulta-editor-acciones';
        const guardar = document.createElement('button');
        guardar.type = 'button';
        guardar.textContent = 'Guardar cambios';
        const cancelar = document.createElement('button');
        cancelar.type = 'button';
        cancelar.className = 'cancelar';
        cancelar.textContent = 'Cancelar';
        const respuesta = document.createElement('div');
        respuesta.className = 'mensaje';
        respuesta.setAttribute('role','status');
        acciones.append(guardar,cancelar);
        editor.append(grid,acciones,respuesta);
        contenedor.append(editor);
        botonEditar.disabled = true;
        cancelar.addEventListener('click',()=>{editor.remove();botonEditar.disabled=false;});
        guardar.addEventListener('click',async()=>{
            guardar.disabled = true;
            try {
                const editado = validarEdicionLocal(fila,cantidades.calcular(),'18',batch.value);
                editado.cajas=cantidades.cajas.value.trim().replace(',','.');
                editado.unidadesSueltas=cantidades.sueltas.value.trim().replace(',','.');
                await DB.guardarConteo(snapshot.clave,editado);
                await refrescarFilas();
                mensaje('mensajeConsultaLocal','Línea actualizada localmente. Todavía no se ha enviado a Oracle.','ok');
            } catch(error) {
                respuesta.textContent = error.message;
                respuesta.className = 'mensaje error';
                guardar.disabled = false;
            }
        });
        cantidades.cajas.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();cantidades.sueltas.focus();}});
        cantidades.sueltas.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();batch.focus();}});
        batch.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();if(!guardar.disabled)guardar.click();}});
        cantidades.cajas.focus();
    }
    function crearTarjetaConsulta(fila) {
        const item = document.createElement('div');
        item.className = 'consulta-item';
        const cabecera = document.createElement('div');
        cabecera.className = 'consulta-cabecera';
        const loc = document.createElement('div');
        loc.className = 'consulta-localiza';
        loc.textContent = fila.localiza || '';
        const art = document.createElement('div');
        art.className = 'consulta-articulo';
        art.textContent = fila.codigoArticulo || '';
        const acciones = document.createElement('div');
        acciones.className = 'consulta-acciones-fila';
        if (fila.estado === 'pendiente' || fila.estado === 'error') {
            const editar = document.createElement('button');
            editar.type = 'button';
            editar.textContent = 'Editar línea';
            editar.addEventListener('click',()=>crearEditorLocal(fila,item,editar));
            const eliminar = document.createElement('button');
            eliminar.type = 'button';
            eliminar.className = 'peligro';
            eliminar.textContent = snapshot.modo === '1' ? 'Eliminar C1' :
                snapshot.modo === '2' ? 'Eliminar C2' : 'Eliminar Verif.';
            eliminar.addEventListener('click',async()=>{
                if(!confirm('¿Eliminar este conteo pendiente de ' + fila.codigoArticulo +
                    ' en ' + fila.localiza + '?')) return;
                await DB.eliminarConteo(fila.idOperacion);
                await refrescarFilas();
            });
            acciones.append(editar,eliminar);
        }
        cabecera.append(loc,art,acciones);
        const descripcion = document.createElement('div');
        descripcion.className = 'consulta-descripcion';
        descripcion.textContent = articulos.get(upper(fila.codigoArticulo))?.descripcion || '-';
        const conteos = document.createElement('div');
        conteos.className = 'consulta-conteos';
        const referencia = previos.get(filaKey(fila.localiza,fila.codigoArticulo));
        const valores = [referencia?.conteo1,referencia?.conteo2,referencia?.conteo3];
        if (fila.estado !== 'oracle') valores[Number(snapshot.modo)-1] = fila.cantidad;
        conteos.append(
            crearConteoLocal('Conteo 1',valores[0],snapshot.modo==='1'),
            crearConteoLocal('Conteo 2',valores[1],snapshot.modo==='2'),
            crearConteoLocal('Verificación',valores[2],snapshot.modo==='3')
        );
        const extra = document.createElement('div');
        extra.className = 'consulta-extra';
        const origenDesc=(snapshot.origenes||[]).find(o=>String(o.codigo)===String(fila.origen))?.descripcion;
        const fecha=fila.estado==='oracle'?fila.fechaLote:
            (fila.fechaLote??(snapshot.batches||[]).find(b=>upper(b.batch)===upper(fila.batch)&&upper(b.articulo)===upper(fila.codigoArticulo))?.fecha);
        const extras=[];
        // Origen fijo 18: no mostrarlo en captura/consulta.
        if(fila.batch) extras.push('Batch: '+fila.batch);
        if(fecha) { const d=String(fecha).slice(0,10).split('-'); extras.push('Fecha lote: '+(d.length===3?d.reverse().join('/'):fecha)); }
        extra.textContent=extras.length?extras.join(' · '):'Sin batch';
        const estado = document.createElement('div');
        estado.className = 'consulta-estado '+fila.estado;
        estado.textContent = fila.estado === 'oracle' ? 'Registrado en Oracle · solo consulta' :
            fila.estado === 'sincronizado' ? 'Sincronizado · solo consulta' :
            fila.estado === 'conflicto' || fila.estado === 'incierto' ? 'Bloqueado: '+fila.estado+(fila.ultimoError?' · '+fila.ultimoError:'') :
            'Local: '+fila.estado;
        item.append(cabecera,descripcion,conteos,extra,estado);
        return item;
    }
    // Comparación por artículo, no por fila de ubicación. Usar enteros de
    // cuatro decimales para evitar diferencias de coma flotante.
    function calcularDiferencias(detalles,tipo) {
        const usa2=['2','3'].includes(tipo), usa3=['3','4'].includes(tipo);
        const cargada=usa3&&detalles.some(x=>x.conteo3!=null&&Number(x.conteo3)>=0);
        const fisica=x=>x.conteo1!=null||x.conteo2!=null||!['001','999'].includes(upper(x.localiza));
        const total=vals=>vals.length&&vals.every(v=>v!=null&&Number(v)>=0)
            ? vals.reduce((a,v)=>a+BigInt(Math.round(Number(v)*10000)),0n):null;
        const grupos=new Map();
        for(const x of detalles) {
            if(!fisica(x)&&!(usa3&&x.conteo3!=null))continue;
            const k=upper(x.articulo); if(!grupos.has(k))grupos.set(k,[]); grupos.get(k).push(x);
        }
        const resultado=[];
        for(const [codigo,rows] of grupos){
            const fis=rows.filter(fisica);
            const c1=total(fis.map(x=>x.conteo1)),c2=usa2?total(fis.map(x=>x.conteo2)):null;
            const c3=usa3?total(rows.filter(x=>x.conteo3!=null).map(x=>x.conteo3)):null;
            if((usa2&&(c1==null||c2==null||c1!==c2))||(cargada&&(c1==null||c3==null||c1!==c3||(usa2&&(c2==null||c2!==c3)))))
                resultado.push({codigo,rows,c1,c2,c3,usa2,usa3});
        }
        return resultado;
    }
    function mostrarDiferencias(lista,localiza,codigo) {
        const tipo=String(snapshot.tipoToma||'');
        if(!['P','1','2','3','4'].includes(tipo)) {
            mensaje('mensajeConsultaLocal','Descargue nuevamente esta toma para consultar diferencias.','error');return;
        }
        const modo=['2','3'].includes(tipo)?'2':'1', campo='conteo'+modo;
        const correcciones=new Map(filas.filter(x=>x.tipoOperacion==='CORRECCION').map(x=>[filaKey(x.localiza,x.codigoArticulo),x]));
        const diferencias=calcularDiferencias(snapshot.detalles||[],tipo).filter(g=>
            (!codigo||g.codigo===codigo)&&(!localiza||g.rows.some(x=>upper(x.localiza)===localiza)));
        // Las diferencias se mantienen visibles mientras las correcciones estén pendientes.
        $('tituloResultadoLocal').textContent=diferencias.length+' artículos con diferencias · Editar Conteo '+modo;
        mensaje('mensajeConsultaLocal',diferencias.length?'Totales descargados de Oracle. Corrija por localización y sincronice en Enviar.':'No hay diferencias en los datos descargados.','ok');
        const fmt=v=>v==null?'Pendiente':String(v/10000n)+(v%10000n?'.'+String(v%10000n).padStart(4,'0').replace(/0+$/,''):'');
        for(const g of diferencias.slice(0,200)){
            const item=document.createElement('div');item.className='consulta-item';
            const titulo=document.createElement('strong');titulo.textContent=g.codigo+' · '+(articulos.get(g.codigo)?.descripcion||'');
            const tot=document.createElement('div');tot.className='consulta-conteos';
            tot.append(crearConteoLocal('Total C1',fmt(g.c1),modo==='1'));
            if(g.usa2)tot.append(crearConteoLocal('Total C2',fmt(g.c2),modo==='2'));
            if(g.usa3)tot.append(crearConteoLocal('Excel',fmt(g.c3),false));
            item.append(titulo,tot);
            for(const r of g.rows.slice().sort((a,b)=>compararUbicacion(a.localiza,b.localiza))){
                if(localiza&&upper(r.localiza)!==localiza)continue;
                const linea=document.createElement('div');linea.className='consulta-editar';
                const key=filaKey(r.localiza,g.codigo), op=correcciones.get(key);
                const label=document.createElement('label'); label.textContent='Localización '+r.localiza+' · C'+modo+': '+(r[campo]??'Sin conteo físico');
                linea.append(label);
                if(r[campo]!=null){
                    const cantidades=crearCamposCantidades(articulos.get(g.codigo)?.multiploCaja,
                        op&&op.estado!=='sincronizado'?op:{cantidad:r[campo]});
                    const entrada=cantidades.total;
                    const guardar=document.createElement('button');guardar.type='button';guardar.className='boton principal pequeno';guardar.textContent='Guardar corrección';
                    const nota=document.createElement('small');nota.textContent=op&&op.estado!=='sincronizado'?op.estado+' · '+(op.ultimoError||'pendiente de enviar'):'';
                    const bloqueado=!!op&&['incierto','conflicto'].includes(op.estado);
                    entrada.disabled=bloqueado;cantidades.cajas.disabled=bloqueado;cantidades.sueltas.disabled=bloqueado;guardar.disabled=bloqueado;
                    entrada.enterKeyHint='done';
                    const guardarCantidad=async()=>{
                        if(bloquearCambioToma()||guardandoLocal||bloqueado)return;
                        let cantidad;
                        try{cantidad=cantidades.calcular();}catch(e){nota.textContent=e.message;return;}
                        if(Number(cantidad)===Number(r[campo])){
                            nota.textContent=op&&['pendiente','error'].includes(op.estado)?
                                'La cantidad es igual a la original. Descarte la corrección pendiente desde Enviar.':'La cantidad no cambió.';
                            return;
                        }
                        guardar.disabled=true;guardandoLocal=true;
                        try{
                            await DB.guardarCorreccion(snapshot.clave,{modo,localiza:r.localiza,codigoArticulo:g.codigo,cantidad,
                                cajas:cantidades.cajas.value.trim().replace(',','.'),unidadesSueltas:cantidades.sueltas.value.trim().replace(',','.')});
                            await refrescarFilas();
                        }catch(e){nota.textContent=e.message;}
                        finally{guardandoLocal=false;guardar.disabled=bloqueado;}
                    };
                    guardar.addEventListener('click',guardarCantidad);
                    entrada.addEventListener('keydown',e=>{
                        if(e.key==='Enter'||e.code==='NumpadEnter'||e.keyCode===13){e.preventDefault();if(!e.repeat&&!e.isComposing)void guardarCantidad();}
                    });
                    cantidades.cajas.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();cantidades.sueltas.focus();}});
                    cantidades.sueltas.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();if(!e.repeat&&!e.isComposing)void guardarCantidad();}});
                    linea.append(cantidades.grupo,guardar,nota);
                }
                item.append(linea);
            }
            lista.append(item);
        }
        if(diferencias.length>200) $('tituloResultadoLocal').textContent+=' · Primeros 200, filtre por artículo o localización.';
    }
    function separarReconteos(tareas,ops){
        const sinCantidad=[], conCantidad=[];
        let porRevisar=0;
        for(const tarea of tareas){
            const op=ops.get(tarea.idAsignacion);
            // Una operación local ya guardada cuenta incluso con cero unidades.
            // Al descargar de nuevo solo queda la marca de confirmación del servidor.
            if(tarea.completa || op) conCantidad.push(tarea);
            else sinCantidad.push(tarea);
            if(op && ['error','conflicto','incierto'].includes(op.estado)) porRevisar++;
        }
        return {sinCantidad,conCantidad,porRevisar};
    }
    function actualizarFiltrosReconteo(sinCantidad,conCantidad){
        const sin=$('sinCantidadReconteo'), con=$('conCantidadReconteo');
        sin.setAttribute('aria-pressed',String(!verConCantidad));
        con.setAttribute('aria-pressed',String(verConCantidad));
        sin.querySelector('span').textContent=sinCantidad;
        con.querySelector('span').textContent=conCantidad;
    }
    function mostrarReconteosAsignados(lista,localiza,codigo){
        const tareas=ordenarReconteos(snapshot.asignaciones||[]);
        const ops=new Map(filas.filter(x=>x.tipoOperacion==='RECONTEO').map(x=>[x.idAsignacion,x]));
        const coincidencias=tareas.filter(t=>(!localiza||upper(ops.get(t.idAsignacion)?.localiza??t.localiza)===localiza)&&(!codigo||upper(t.articulo)===codigo));
        let visibles=coincidencias;
        let aviso='';
        if(esAndroid){
            const {sinCantidad,conCantidad,porRevisar}=separarReconteos(coincidencias,ops);
            visibles=verConCantidad?conCantidad:sinCantidad;
            actualizarFiltrosReconteo(sinCantidad.length,conCantidad.length);
            if(porRevisar) aviso=' · Por revisar en Con cantidad ('+porRevisar+')';
            if(!visibles.length){
                const vacio=document.createElement('p');
                vacio.className='nota';
                vacio.textContent=!coincidencias.length?
                    (tareas.length?'No hay coincidencias con la búsqueda.':'No hay reconteos asignados.'):
                    verConCantidad?'Todavía no hay cantidades guardadas.':
                    'Todas las líneas de esta consulta tienen cantidad. Podés revisar la sincronización en Enviar.';
                lista.append(vacio);
            }
        }
        $('tituloResultadoLocal').textContent=tareas.filter(x=>x.completa||ops.get(x.idAsignacion)?.estado==='sincronizado').length+
            ' / '+tareas.length+' reconteos confirmados · '+visibles.length+' resultados'+aviso;
        mensaje('mensajeConsultaLocal',esAndroid?(verConCantidad?
            'Reconteos guardados en el dispositivo o confirmados por el servidor.':
            'Presioná Enter en unidades sueltas para guardar y avanzar.') :
            'Reconteo ciego: digite cajas y unidades sueltas. Enter en unidades sueltas guarda el total calculado. Ordenado por localización.','ok');
        for(const tarea of visibles){
            const op=ops.get(tarea.idAsignacion), completa=tarea.completa||op?.estado==='sincronizado';
            const item=document.createElement('div');item.className='consulta-item';
            const loc=document.createElement('strong');loc.textContent=tarea.requiereLocalizacion?
                (op?.localiza?'Localización encontrada: '+op.localiza:'Sin localizar — buscar artículo'):
                'Localización: '+tarea.localiza;
            const art=document.createElement('div');art.className='consulta-articulo';art.textContent=tarea.articulo;
            const desc=document.createElement('div');desc.textContent=articulos.get(upper(tarea.articulo))?.descripcion||'';
            item.append(loc,art,desc);
            if(completa){
                const ok=document.createElement('small');ok.textContent='Reconteo confirmado';ok.className='text-success';item.append(ok);
            }else{
                const articulo=articulos.get(upper(tarea.articulo));
                const multiplo=articulo?.multiploCaja;
                const meta=document.createElement('small');
                meta.className='text-muted';
                meta.textContent='Múltiplo de caja: '+(multiplo??'No descargado');
                const form=document.createElement('form');form.autocomplete='off';form.noValidate=true;
                let ubicacion=null;
                if(tarea.requiereLocalizacion){
                    const label=document.createElement('label');label.textContent='Localización encontrada';
                    ubicacion=document.createElement('input');ubicacion.className='form-control text-uppercase';
                    ubicacion.maxLength=15;ubicacion.autocomplete='off';ubicacion.enterKeyHint='next';
                    ubicacion.placeholder='Escanee o digite la localización';ubicacion.value=op?.localiza??'';
                    ubicacion.dataset.reconteoLocaliza=tarea.idAsignacion;
                    form.append(label,ubicacion);
                }
                const cantidades=crearCamposCantidades(multiplo,op);
                const {grupo:camposCantidad,cajas,sueltas,total:entrada}=cantidades;
                cajas.dataset.reconteoCajas=tarea.idAsignacion;
                sueltas.dataset.reconteoSueltas=tarea.idAsignacion;
                entrada.dataset.reconteoId=tarea.idAsignacion;
                cajas.enterKeyHint='next';sueltas.enterKeyHint='done';
                const boton=document.createElement('button');boton.type='submit';boton.className='boton principal pequeno';boton.textContent='Guardar reconteo';
                const nota=document.createElement('small');nota.textContent=op?op.estado+' · '+(op.ultimoError||'Pendiente de enviar'):'Diferencia asignada';
                const bloqueado=op&&['incierto','conflicto'].includes(op.estado);
                entrada.disabled=!!bloqueado;cajas.disabled=!!bloqueado;sueltas.disabled=!!bloqueado;boton.disabled=!!bloqueado;
                if(ubicacion){ubicacion.disabled=!!bloqueado;ubicacion.addEventListener('keydown',e=>{
                    if(e.key==='Enter'||e.keyCode===13){e.preventDefault();cajas.focus();}
                });}
                const clave=snapshot.clave;
                let guardandoFila=false;
                const guardar=async()=>{
                    if(guardandoFila||bloqueado||bloquearCambioToma()||snapshot?.clave!==clave)return;
                    let cantidad, cantidadCajas, cantidadSueltas, locEncontrada='';
                    try{
                        if(ubicacion){
                            locEncontrada=upper(ubicacion.value);
                            if(!locEncontrada||locEncontrada.length>15||locEncontrada==='999'){
                                ubicacion.focus();throw new Error('Indique una localización física válida, distinta de 999.');
                            }
                        }
                        cantidadCajas=cajas.value.trim().replace(',','.');
                        cantidadSueltas=sueltas.value.trim().replace(',','.');
                        cantidad=cantidades.calcular();
                    }catch(e){nota.textContent=e.message;return;}
                    guardandoFila=true;guardandoLocal=true;boton.disabled=true;cajas.readOnly=true;sueltas.readOnly=true;
                    if(ubicacion)ubicacion.readOnly=true;
                    try{
                        await DB.guardarReconteo(clave,tarea.idAsignacion,cantidad,cantidadCajas,locEncontrada,cantidadSueltas);
                        // Actualiza el listado solo tras confirmar la escritura en IndexedDB.
                        await refrescarFilas();
                        if(snapshot?.clave===clave&&!$('pasoConsulta').hidden){
                            mensaje('mensajeConsultaLocal',tarea.articulo+' · '+(locEncontrada||tarea.localiza)+' guardado localmente: '+cantidad+' unidades. Pendiente de sincronizar.','ok');
                            const indice=visibles.findIndex(t=>t.idAsignacion===tarea.idAsignacion);
                            const pendientes=new Set(filas.filter(x=>x.tipoOperacion==='RECONTEO').map(x=>x.idAsignacion));
                            const campos=[...lista.querySelectorAll('input[data-reconteo-cajas]')];
                            const siguiente=visibles.slice(indice+1).find(t=>!t.completa&&!pendientes.has(t.idAsignacion)&&campos.some(c=>c.dataset.reconteoCajas===t.idAsignacion&&!c.disabled));
                            // Tras quitar la última línea visible, retomar la primera que falte.
                            const destino=campos.find(c=>c.dataset.reconteoCajas===(siguiente?.idAsignacion||tarea.idAsignacion))
                                ?? (esAndroid&&!verConCantidad?campos.find(c=>!c.disabled):null);
                            if(destino) enfocarReconteo([...lista.querySelectorAll('input[data-reconteo-localiza]')].find(c=>c.dataset.reconteoLocaliza===destino.dataset.reconteoCajas)||destino);
                        }
                    }catch(e){nota.textContent=e.message;sueltas.focus();}
                    finally{guardandoFila=false;guardandoLocal=false;boton.disabled=!!bloqueado;cajas.readOnly=false;sueltas.readOnly=false;if(ubicacion)ubicacion.readOnly=false;}
                };
                // El submit cubre el botón y la acción IME del teclado Android.
                // Enter físico también entra por la misma rutina, una sola vez.
                const esEnter=e=>e.key==='Enter'||e.code==='NumpadEnter'||e.keyCode===13;
                const pasarASueltas=()=>{
                    if(bloqueado||guardandoFila)return;
                    if(cajas.value.trim()&&!cantidadValida(cajas.value)){
                        nota.textContent='Cantidad de cajas inválida.';cajas.focus();return;
                    }
                    enfocarReconteo(sueltas);
                };
                cajas.addEventListener('keydown',e=>{
                    if(esEnter(e)){e.preventDefault();if(!e.repeat&&!e.isComposing)pasarASueltas();}
                });
                // El botón explícito guarda aunque Android conserve el foco
                // en cajas/localización. Enter sigue avanzando entre campos.
                boton.addEventListener('click',e=>{
                    e.preventDefault();void guardar();
                });
                form.addEventListener('submit',e=>{
                    e.preventDefault();
                    if(document.activeElement===ubicacion){enfocarReconteo(cajas);return;}
                    if(document.activeElement===cajas)pasarASueltas();else void guardar();
                });
                for(const campo of [sueltas,entrada])campo.addEventListener('keydown',e=>{
                    if(esEnter(e)){e.preventDefault();if(!e.repeat&&!e.isComposing)void guardar();}
                });
                form.append(meta,camposCantidad,boton,nota);item.append(form);
            }
            lista.append(item);
        }
    }
    async function consultarLocal() {
        const lista = $('listaConsultaLocal');
        lista.replaceChildren();
        if (!snapshot) {
            $('mensajeConsultaLocal').textContent='Seleccione una toma preparada.';
            return;
        }
        const localiza = upper($('consultaLocaliza').value);
        const codigoEntrada = upper($('consultaCodigo').value);
        const codigo = codigos.get(codigoEntrada) || codigoEntrada;
        try {
            if (localiza) validarFormatoLocalizacion(localiza);
            if (codigo && !articulos.has(codigo)) throw new Error('El artículo o código de barras no existe en el catálogo descargado.');
        } catch(e) {
            if(esAndroid && snapshot.reconteoCiego) actualizarFiltrosReconteo(0,0);
            mensaje('mensajeConsultaLocal',e.message,'error');
            $('tituloResultadoLocal').textContent='';
            return;
        }
        if(snapshot.reconteoCiego){mostrarReconteosAsignados(lista,localiza,codigo);return;}
        const filtroEstado = $('consultaEstado').value;
        if(filtroEstado==='diferencias'){mostrarDiferencias(lista,localiza,codigo);return;}
        const normales=filas.filter(x=>x.tipoOperacion!=='CORRECCION');
        const localMap = new Map(normales.map(x=>[filaKey(x.localiza,x.codigoArticulo),x]));
        const resultados = [];
        for (const remoto of snapshot.detalles || []) {
            const key = filaKey(remoto.localiza,remoto.articulo);
            if (localMap.has(key)) continue;
            resultados.push({
                localiza:remoto.localiza,codigoArticulo:remoto.articulo,
                conteo1:remoto.conteo1,conteo2:remoto.conteo2,conteo3:remoto.conteo3,
                origen:remoto.origen,batch:remoto.batch,fechaLote:remoto.fechaLote,estado:'oracle'
            });
        }
        resultados.push(...normales);
        const modo=String(snapshot.modo);
        const validoPrevio=v=>v!=null&&Number(v)>=0;
        const visibles = resultados.filter(x=>{
            const ref=previos.get(filaKey(x.localiza,x.codigoArticulo));
            return (modo!=='2'||validoPrevio(ref?.conteo1)) &&
                (modo!=='3'||validoPrevio(ref?.conteo2)) &&
                (!localiza || upper(x.localiza)===localiza) &&
                (!codigo || upper(x.codigoArticulo)===codigo) &&
                (!filtroEstado || x.estado===filtroEstado);
        }).sort((a,b)=>upper(a.localiza).localeCompare(upper(b.localiza))||
            upper(a.codigoArticulo).localeCompare(upper(b.codigoArticulo)));
        const limite=200;
        const titulo = $('tituloResultadoLocal');
        titulo.textContent='Conteo '+snapshot.modo+' · Registros: '+visibles.length+
            (visibles.length > limite ? ' · Máximo 200, utilice filtros' : '');
        mensaje('mensajeConsultaLocal',visibles.length ?
            'Resultados locales y registros descargados de Oracle.' :
            'No se encontraron conteos con los filtros indicados.','ok');
        for (const x of visibles.slice(0,limite))
            lista.appendChild(crearTarjetaConsulta(x));
    }
    async function refrescarFilas() {
        if (!snapshot) return;
        filas = await DB.listarConteos(snapshot.clave);
        if ($('consultarContenido') && !$('consultarContenido').hidden) void consultarLocal();
        const contar = estado => filas.filter(x=>x.estado===estado).length;
        const pendientes = contar('pendiente')+contar('incierto')+contar('error');
        $('pendientes').textContent = pendientes+' pendientes';
        $('resumen').textContent = pendientes+' pendientes · '+contar('sincronizado')+
            ' sincronizados · '+contar('conflicto')+' conflictos';
        // Igual que en la web: últimas capturas en tarjetas compactas bajo Guardar.
        const ultimos=$('ultimosLista');
        ultimos.replaceChildren();
        const recientes=[...filas].reverse().slice(0,5);
        $('ultimosContenedor').hidden = recientes.length === 0;
        for (const x of recientes) {
            const card=document.createElement('div');
            card.className='ultimo-item';
            const loc=document.createElement('span');
            loc.textContent=x.localiza;
            const art=document.createElement('span');
            art.textContent=x.codigoArticulo;
            const cantidad=document.createElement('span');
            cantidad.className='cantidad';
            cantidad.textContent=x.cantidad;
            card.append(loc,art,cantidad);
            ultimos.append(card);
        }
        $('registros').innerHTML = '';
        if (!filas.length) {
            const p = document.createElement('p'); p.className='nota';
            p.textContent='Todavía no hay conteos locales para esta toma.';
            $('registros').appendChild(p); return;
        }
        for(const x of [...filas].reverse()) {
            const card = document.createElement('div'); card.className = 'registro';
            const main = document.createElement('div'); main.className='registro-main';
            const titulo = document.createElement('strong');
            titulo.textContent = x.localiza+' · '+x.codigoArticulo+' · '+x.cantidad;
            const subtitulo = document.createElement('small');
            subtitulo.textContent = x.ultimoError || new Date(x.guardadoEn).toLocaleString('es-CR');
            main.append(titulo,subtitulo);
            const acciones = document.createElement('div'); acciones.className='registro-actions';
            const est = document.createElement('span'); est.className='estado-conteo '+x.estado;
            est.textContent = x.estado; acciones.appendChild(est);
            if (x.estado !== 'sincronizado' && x.estado !== 'incierto') {
                const quitar = document.createElement('button');
                quitar.className = 'boton pequeno peligro'; quitar.type='button';
                quitar.textContent='Descartar';
                quitar.disabled = sincronizando;
                quitar.addEventListener('click',async()=>{
                    if (bloquearCambioToma()) return;
                    if (!confirm('¿Descartar definitivamente este conteo local? No se borrará nada de Oracle.')) return;
                    await DB.eliminarConteo(x.idOperacion);
                    await refrescarFilas();
                });
                acciones.appendChild(quitar);
            }
            card.append(main,acciones);
            $('registros').appendChild(card);
        }
    }
    function resolverArticulo(entrada) {
        if (!snapshot) throw new Error('Seleccione una toma preparada.');
        if (snapshot.reconteoCiego) throw new Error('Use Consulta para registrar las diferencias asignadas.');
        let codigo = upper(entrada);
        let cantidadCodigo = '';
        const delimiter = snapshot.delimitador || '%';
        const idx = codigo.indexOf(delimiter);
        if (idx > 0) {
            cantidadCodigo = codigo.slice(idx+delimiter.length).trim();
            if(!cantidadValida(cantidadCodigo)) throw new Error('La cantidad incluida en el código no es válida.');
            codigo = codigo.slice(0,idx).trim();
        }
        const articuloCodigo = codigos.get(codigo) || codigo;
        const articulo = articulos.get(articuloCodigo);
        if (!articulo) throw new Error('Código no encontrado. Puede asociarlo a un artículo en Códigos de barras nuevos.');
        return {articulo, cantidadCodigo};
    }
    // Validación progresiva para lectores de códigos de barras y handheld.
    // Enter, Tab, clic y Guardar deben respetar localización -> artículo ->
    // cantidad -> origen -> batch; los catálogos ya están descargados y nunca
    // se consulta Oracle durante la captura.
    const pasosCaptura = ['localiza','codigo','cantidad','unidadesSueltas','batch'];
    function marcarCampo(id, texto = '', fallo = false) {
        const campo = $(id);
        campo.classList.toggle('campo-invalido', fallo);
        campo.setAttribute('aria-invalid', String(fallo));
        let aviso = document.getElementById('validacion-' + id);
        if (!aviso) {
            aviso = document.createElement('small');
            aviso.id = 'validacion-' + id;
            aviso.className = 'mensaje-campo';
            aviso.setAttribute('role', 'status');
            campo.insertAdjacentElement('afterend', aviso);
        }
        aviso.className = 'mensaje-campo' + (fallo ? ' error' : '');
        aviso.textContent = texto;
    }
    function limpiarValidacionCampos() {
        for (const id of pasosCaptura) marcarCampo(id);
    }
    // En Android focus() puede ocurrir antes de terminar la apertura del teclado
    // o de recuperar la WebView después de escanear con la cámara. Recalcular
    // usando el área realmente visible, descontando cabecera y menú fijos.
    let seguimientoCampo = 0, temporizadoresVista = [], cuadroVista = 0;
    function cancelarSeguimientoCampo() {
        ++seguimientoCampo;
        for (const t of temporizadoresVista) clearTimeout(t);
        temporizadoresVista = [];
        if (cuadroVista) cancelAnimationFrame(cuadroVista);
        cuadroVista = 0;
    }
    function esCampoReconteo(campo) {
        return !!campo?.matches?.('input[data-reconteo-cajas], input[data-reconteo-sueltas], input[data-reconteo-id], input[data-reconteo-localiza]');
    }
    function campoCapturaActivo(campo) {
        if (!campo || document.activeElement !== campo || !campo.isConnected ||
            campo.disabled || !campo.getClientRects().length) return false;
        if (esCampoReconteo(campo))
            return !$('pasoConsulta').hidden && !$('consultarContenido').hidden;
        return pasosCaptura.includes(campo.id) && !$('pasoCaptura').hidden &&
            !$('capturarContenido').hidden;
    }
    function desplazamientoCampo(rect, superior, inferior) {
        // Mostrar la etiqueta y el campo completos si hay espacio.
        const margen = 12;
        const alto = inferior - superior - 2*margen;
        if (alto <= 0) return 0;
        if (rect.bottom <= inferior-margen && rect.top >= superior+margen) return 0;
        if (rect.height > alto) return rect.bottom-(inferior-margen);
        return (rect.top+rect.bottom)/2-(superior+inferior)/2;
    }
    function inicioVisibleReconteo(topCampo,bottomCampo,topTarjeta,superior,inferior) {
        return Number.isFinite(topTarjeta) && bottomCampo-topTarjeta <= inferior-superior-24
            ? Math.min(topCampo,topTarjeta) : topCampo;
    }
    function mostrarCampoActivo(campo) {
        if (!campoCapturaActivo(campo) || escaneandoCamara || document.hidden) return;
        const viewport = window.visualViewport;
        let superior = viewport?.offsetTop ?? 0;
        let inferior = superior + (viewport?.height || window.innerHeight);
        const cabecera = document.querySelector('.handheld-header');
        const menu = $('navegacionInferior');
        const h = cabecera?.getBoundingClientRect();
        const n = !menu.hidden ? menu.getBoundingClientRect() : null;
        if (h && h.top <= superior+1 && h.bottom > superior) superior = Math.min(inferior,h.bottom);
        if (n && n.top < inferior && n.bottom > superior) inferior = Math.max(superior,n.top);
        const rect = campo.getBoundingClientRect();
        const etiqueta = campo.parentElement?.querySelector('label');
        const labelRect = etiqueta?.getBoundingClientRect();
        let top = labelRect && rect.bottom-labelRect.top <= inferior-superior-24 ? labelRect.top : rect.top;
        // En reconteos, mostrar también la ubicación y el código del artículo
        // si caben junto al campo. En pantallas muy pequeñas priorizar el input.
        if (esCampoReconteo(campo)) {
            const tarjeta = campo.closest('.consulta-item')?.getBoundingClientRect();
            top = inicioVisibleReconteo(top, rect.bottom, tarjeta?.top, superior, inferior);
        }
        const delta = desplazamientoCampo({top,bottom:rect.bottom,height:rect.bottom-top},superior,inferior);
        if (Math.abs(delta)>1) window.scrollBy({top:delta,left:0,behavior:'instant'});
    }
    function seguirCampoActivo(campo) {
        cancelarSeguimientoCampo();
        if (!esAndroid || !campoCapturaActivo(campo)) return;
        const turno = seguimientoCampo;
        const ajustar = () => {
            if (turno === seguimientoCampo) mostrarCampoActivo(campo);
        };
        // Primer cuadro y reintentos acotados mientras cambia el tamaño de la
        // pantalla. No volver a enfocar ni modificar valores durante el scroll.
        cuadroVista = requestAnimationFrame(ajustar);
        temporizadoresVista = (esCampoReconteo(campo)?[80,220,450,750,1100]:[80,220,450,750])
            .map(ms=>setTimeout(ajustar,ms));
    }
    if (esAndroid) {
        const reajustar = () => {
            if (campoCapturaActivo(document.activeElement)) seguirCampoActivo(document.activeElement);
        };
        window.addEventListener('resize',reajustar,{passive:true});
        window.visualViewport?.addEventListener('resize',reajustar,{passive:true});
        // Si el operador decide mover la pantalla, no pelear con su gesto.
        document.addEventListener('touchstart',cancelarSeguimientoCampo,{passive:true});
        document.addEventListener('visibilitychange',()=> {
            if (document.hidden) cancelarSeguimientoCampo();
            else reajustar();
        });
    }
    function enfocarReconteo(campo) {
        if (!campo?.isConnected || campo.disabled || $('pasoConsulta').hidden) return;
        campo.focus({preventScroll:true});
        campo.select();
        if(esAndroid) {
            // La lista acaba de reconstruirse tras guardar. No depender de un
            // scrollIntoView único antes de que el teclado termine de ajustarse.
            mostrarCampoActivo(campo);
            seguirCampoActivo(campo);
        } else {
            campo.scrollIntoView({block:'center',behavior:'auto'});
            mostrarCampoActivo(campo);
        }
    }
    $('listaConsultaLocal').addEventListener('focusin', e=>{
        if(esAndroid&&esCampoReconteo(e.target)) seguirCampoActivo(e.target);
    });
    function enfocarCampo(id) {
        const campo = $(id);
        campo.focus({ preventScroll: true });
        if (esAndroid) seguirCampoActivo(campo);
        else campo.scrollIntoView({ block:'center', behavior:'auto' });
    }
    function validarFormatoLocalizacion(localiza) {
        if (!localiza) throw new Error('Debe escanear o digitar una localización.');
        if (localiza.length > 15) throw new Error('La localización no puede superar 15 caracteres.');
    }
    function validarLocalizacion() {
        if (!snapshot) throw new Error('Primero seleccione una toma preparada.');
        const localiza = upper($('localiza').value);
        validarFormatoLocalizacion(localiza);
        $('localiza').value = localiza;
        return localiza;
    }
    function validarArticulo() {
        const localiza = upper($('localiza').value);
        if (!$('codigo').value.trim()) throw new Error('Debe escanear o digitar un artículo.');
        const {articulo, cantidadCodigo} = resolverArticulo($('codigo').value);
        const articuloKey = upper(articulo.codigo);
        const referencia = previos.get(filaKey(localiza, articuloKey));
        const modo = String(snapshot.modo);
        if (modo === '2' && (referencia?.conteo1 == null || Number(referencia.conteo1)<0))
            throw new Error('Este artículo y localización no tienen Conteo 1 confirmado en Oracle.');
        if (modo === '3' && (referencia?.conteo2 == null || Number(referencia.conteo2)<0))
            throw new Error('Este artículo y localización no tienen Conteo 2 confirmado en Oracle.');
        const actual = modo === '1' ? referencia?.conteo1 : modo === '2' ? referencia?.conteo2 : referencia?.conteo3;
        if (actual != null)
            throw new Error('Este artículo ya tiene un conteo de esta etapa en Oracle. No se sobrescribe.');
        return { articulo, articuloKey, referencia, modo, cantidadCodigo };
    }
    function validarCantidad() {
        validarArticulo();
        const valor=$('cantidad').value.trim().replace(',','.');
        if(valor&&!cantidadValida(valor))throw new Error('Ingrese una cantidad de cajas válida (máximo 4 decimales).');
        $('cantidad').value=valor;
        return valor;
    }
    function validarCantidadFinal() {
        const {articulo}=validarArticulo();
        const cajas=validarCantidad(),sueltas=$('unidadesSueltas').value.trim().replace(',','.');
        $('cantidadFinal').value='';
        const total=calcularCantidadTotal(cajas,sueltas,articulo.multiploCaja);
        $('unidadesSueltas').value=sueltas;
        $('cantidadFinal').value=total;
        return total;
    }
    function actualizarCantidadCaptura(){
        try{validarCantidadFinal();}catch{$('cantidadFinal').value='';}
    }
    function validarBatch() {
        const { referencia, modo } = validarArticulo();
        const batch = upper($('batch').value) ||
            (modo !== '1' ? upper(referencia?.batch) : '');
        if (batch.length > 30)
            throw new Error('El batch no puede superar 30 caracteres.');
        return batch;
    }
    function validarHasta(indice, enfocarError = true) {
        const validadores = [validarLocalizacion, validarArticulo, validarCantidad, validarCantidadFinal, validarBatch];
        for (let i = 0; i <= indice; i++) {
            try {
                const dato = validadores[i]();
                marcarCampo(pasosCaptura[i]);
                if (i === 1) {
                    $('descripcionArticulo').textContent = dato.articulo.codigo + ' — ' +
                        (dato.articulo.descripcion || '');
                    $('metaArticuloLocal').textContent = 'Múltiplo de caja: '+(dato.articulo.multiploCaja??'No descargado')+' · Batch opcional';
                    $('labelBatchLocal').textContent = 'Batch (opcional)';
                    const key=filaKey($('localiza').value,dato.articuloKey);
                    if (articuloPrecargado!==key) {
                        articuloPrecargado=key;
                        const pendiente=filas.find(f=>f.tipoOperacion!=='CORRECCION'&&filaKey(f.localiza,f.codigoArticulo)===key&&['pendiente','error'].includes(f.estado));
                        if(pendiente) {
                            const guardadas=cantidadesGuardadas(pendiente,dato.articulo.multiploCaja);
                            $('cantidad').value=guardadas.cajas;$('unidadesSueltas').value=guardadas.sueltas;$('cantidadFinal').value=guardadas.total;
                        }else if(dato.cantidadCodigo){$('cantidad').value=dato.cantidadCodigo;actualizarCantidadCaptura();}
                        const ref=pendiente||(dato.modo!=='1'?dato.referencia:null);
                        if(ref) $('batch').value=ref.batch??'';
                    }
                }
            } catch (error) {
                marcarCampo(pasosCaptura[i], error.message, true);
                mensaje('mensajeCaptura', error.message, 'error');
                if(i===1 && error.message.startsWith('Código no encontrado')) {
                    const entrada=upper($('codigo').value).split(snapshot?.delimitador||'%')[0];
                    if(entrada.length<=25) $('nuevoCodigoBarras').value=entrada;
                    $('panelCodigosPendientes').open=true;
                }
                if (enfocarError) enfocarCampo(pasosCaptura[i]);
                return false;
            }
        }
        mensaje('mensajeCaptura', '');
        return true;
    }
    function validarCaptura() {
        if (!validarHasta(4)) return null;
        const { articuloKey, referencia, modo } = validarArticulo();
        return {
            secuencia:snapshot.secuencia, modo,
            localiza:upper($('localiza').value), codigoArticulo:articuloKey,
            cantidad:validarCantidadFinal(), cajas:$('cantidad').value, unidadesSueltas:$('unidadesSueltas').value, origen:'18',
            batch:validarBatch()
        };
    }
    function previsualizar() {
        if (!$('codigo').value.trim()) {
            $('descripcionArticulo').textContent='Escanee o digite un artículo.';
            marcarCampo('codigo');
            return false;
        }
        return validarHasta(1, false);
    }
    async function guardar(e) {
        e.preventDefault();
        if (bloquearCambioToma()) return;
        clearTimeout(temporizadorLocal); temporizadorLocal=null;
        guardandoLocal=true;
        try {
            const r = validarCaptura();
            if (!r) return;
            const row = await DB.guardarConteo(snapshot.clave,r);
            await refrescarFilas();
            mensaje('mensajeCaptura','Guardado LOCALMENTE: '+row.codigoArticulo+' = '+row.cantidad,'ok');
            articuloPrecargado='';
            $('codigo').value=''; $('cantidad').value=''; $('unidadesSueltas').value=''; $('batch').value='';
            $('cantidadFinal').value=''; $('descripcionArticulo').textContent = 'Escanee un artículo o código de barras.';
            $('metaArticuloLocal').textContent='';
            $('labelBatchLocal').textContent='Batch (opcional)';
            limpiarValidacionCampos();
            enfocarCampo('codigo');
        } catch(e) { mensaje('mensajeCaptura',e.message,'error'); }
        finally { guardandoLocal=false; }
    }
    async function sincronizar() {
        if (sincronizando || preparando || !snapshot) return;
        if (!confirm('¿Enviar los conteos pendientes a Oracle? Los registros existentes no se sobrescribirán.')) return;
        sincronizando = true;
        $('sincronizar').disabled = true;
        $('guardar').disabled = true;
        $('preparacion').disabled = true;
        try {
            const respuesta = await fetch(urlIdentidad,{
                credentials:'same-origin',cache:'no-store',
                headers:{'Accept':'application/json','X-Requested-With':'XMLHttpRequest'}
            });
            if (!respuesta.ok || respuesta.redirected)
                throw new Error('Debe iniciar sesión nuevamente desde la aplicación para sincronizar.');
            const identidad = await respuesta.json();
            if (!identidad.ok || !identidad.token ||
                upper(identidad.usuario)!==upper(snapshot.usuario) ||
                upper(identidad.cia)!==upper(snapshot.cia) ||
                upper(identidad.sucursal)!==upper(snapshot.sucursal))
                throw new Error('La sesión actual es de otro usuario, compañía o sucursal. Inicie sesión con el usuario que preparó la toma.');
            const pendientes = (await DB.listarConteos(snapshot.clave))
                .filter(x=>['pendiente','incierto','error'].includes(x.estado));
            if (!pendientes.length) { mensaje('mensajeSync','No hay conteos pendientes para enviar.','ok');return; }
            let ok=0, conflictos=0, errores=0;
            for (const op of pendientes) {
                mensaje('mensajeSync','Sincronizando '+(ok+conflictos+errores+1)+'/'+pendientes.length+'...','');
                let resp, data;
                try {
                    resp = await fetch(urlSync, {
                        method:'POST',credentials:'same-origin',cache:'no-store',
                        headers:{'Content-Type':'application/json','Accept':'application/json',
                            'X-Requested-With':'XMLHttpRequest',
                            'RequestVerificationToken':identidad.token},
                        body:JSON.stringify({
                            idOperacion:op.idOperacion, secuencia:op.secuencia, modo:op.modo,
                            localiza:op.localiza,codigoArticulo:op.codigoArticulo,
                            cantidad:op.cantidad,origen:op.origen,batch:op.batch,
                            tipoOperacion:op.tipoOperacion,cantidadAnterior:op.cantidadAnterior,idAsignacion:op.idAsignacion
                        })
                    });
                    data = await resp.json().catch(()=>({mensaje:'Respuesta inválida del servidor.'}));
                } catch(e) {
                    await DB.actualizarEstado(op.idOperacion,'incierto',
                        'Conexión interrumpida. Se reintentará con el mismo ID, sin duplicar.');
                    throw new Error('Se perdió la conexión. Los pendientes siguen guardados localmente.');
                }
                if (resp.ok && data.ok===true) {
                    await DB.actualizarEstado(op.idOperacion,'sincronizado',data.mensaje);
                    ok++;
                } else if (resp.status===409 || resp.status===404) {
                    await DB.actualizarEstado(op.idOperacion,'conflicto',
                        data.mensaje||'Conflicto con conteo existente en Oracle.');
                    conflictos++;
                } else if(resp.status===400) {
                    await DB.actualizarEstado(op.idOperacion,'error',
                        data.mensaje||'El servidor rechazó este conteo.');
                    errores++;
                } else {
                    // 401, 403, 500 y errores desconocidos nunca se marcan como confirmados.
                    await DB.actualizarEstado(op.idOperacion,'incierto',
                        data.mensaje||'No se confirmó el envío; reintente con el mismo ID.');
                    throw new Error(data.mensaje||'Sincronización interrumpida; reintente o inicie sesión.');
                }
                await refrescarFilas();
            }
            mensaje('mensajeSync','Sincronización manual finalizada: '+ok+' confirmados, '+
                conflictos+' conflictos y '+errores+' errores.',conflictos||errores?'error':'ok');
        } catch(e) { mensaje('mensajeSync',e.message,'error'); }
        finally {
            sincronizando = false;
            $('sincronizar').disabled = false;
            $('guardar').disabled = !snapshot;
            $('preparacion').disabled = !snapshot;
            await refrescarFilas();
        }
    }
    async function respaldo(paraSincronizar = false) {
        if (!snapshot) {estado('Primero seleccione una toma preparada.','error');return;}
        const preparada = snapshot;
        if(preparada.reconteoCiego){estado('Los reconteos asignados se envían directamente desde Enviar.','error');return;}
        const todosConteos = await DB.listarConteos(preparada.clave);
        if(todosConteos.some(x=>x.tipoOperacion==='CORRECCION'&&x.estado!=='sincronizado')){
            estado('Sincronice las correcciones desde Enviar antes de exportar archivos.','error');return;
        }
        const conteos=todosConteos.filter(x=>x.tipoOperacion!=='CORRECCION');
        const codigosPendientes=await DB.listarCodigosPendientes(preparada.clave);
        if(paraSincronizar && (await DB.listarCodigosIdentidad(preparada)).some(x=>x.estado!=='sincronizado')){
            estado('Hay códigos de barras pendientes: envíelos por Sincronizar con IIS. Puede exportar un respaldo de seguridad.','error');return;
        }
        const contenido = {
            version:1,exportadoEn:new Date().toISOString(),
            preparacion:preparada, conteos, codigosPendientes
        };
        const nombre='toma-'+preparada.secuencia+'-conteo-'+preparada.modo+(paraSincronizar?'-para-sincronizar':'-respaldo')+'.json';
        const json=JSON.stringify(contenido,null,2);
        if (esAndroid) {
            try { await window.TomaAndroidGuardar(nombre,json); }
            catch(e) { estado(e.message,'error'); return; }
        } else {
            const blob = new Blob([json],{type:'application/json'});
            const url = URL.createObjectURL(blob);
            const a=document.createElement('a');
            a.href=url; a.download=nombre;
            document.body.appendChild(a); a.click(); a.remove();
            setTimeout(()=>URL.revokeObjectURL(url),1000);
        }
        if (paraSincronizar) {
            await DB.marcarParaEnvio(preparada.clave,
                conteos.filter(x=>['pendiente','error','incierto'].includes(x.estado))
                    .map(x=>x.idOperacion));
            await refrescarFilas();
            estado('Archivo para sincronizar exportado. Abra la página web de conteos con ?transferencia=1 al final de la URL y use «Sincronizar archivo local». Después importe aquí el resultado. Los registros exportados quedan bloqueados para edición.','ok');
        } else {
            estado('Respaldo de seguridad exportado. Guárdelo en una ubicación segura.','ok');
        }
    }
    $('importar').addEventListener('click',()=>{$('archivoRespaldo').click();});
    $('archivoRespaldo').addEventListener('change',async e=>{
        const archivo = e.target.files?.[0];
        if (!archivo) return;
        try {
            if (archivo.size > 100 * 1024 * 1024)
                throw new Error('El respaldo supera el límite de 100 MB.');
            const datos = JSON.parse(await archivo.text());
            const resultado = await DB.restaurarRespaldo(datos);
            await cargarPreparaciones(resultado.clave);
            estado('Respaldo restaurado. Nuevos conteos recuperados: '+resultado.nuevos+' · Códigos: '+(resultado.nuevosCodigos||0)+
                '. Verifique los pendientes antes de sincronizar.','ok');
        } catch(error) { estado('No se pudo restaurar: '+error.message,'error'); }
        finally { e.target.value=''; }
    });
    for (const b of document.querySelectorAll('[data-etapa]')) {
        b.addEventListener('click',async()=>{
            const preparados=(await DB.listarPreparaciones()).filter(x=>!identidadLocal()||upper(x.usuario)===identidadLocal());
            const candidatas=preparados.filter(x=>String(x.modo)===b.dataset.etapa);
            const nueva=candidatas.find(x=>Number(x.secuencia)===Number(snapshot?.secuencia)&&upper(x.usuario)===upper(snapshot?.usuario)&&upper(x.cia)===upper(snapshot?.cia)&&upper(x.sucursal)===upper(snapshot?.sucursal)) || (candidatas.length===1?candidatas[0]:null);
            if (!nueva) {
                estado(candidatas.length?'Seleccione la toma y etapa deseadas en la lista.':'No hay preparación local para '+etapaNombre(b.dataset.etapa)+'. Descárguela desde Tomas.','error');
                return;
            }
            await seleccionarPreparada(nueva.clave,'mensajeTomaPreparada');
        });
    }
    $('tabCapturar').addEventListener('click',()=>mostrarVentana('capturar'));
    $('tabConsultar').addEventListener('click',()=>mostrarVentana('consultar'));
    $('btnBuscarLocal').addEventListener('click',()=>{void consultarLocal();});
    if(esAndroid){
        for(const [id,conCantidad] of [['sinCantidadReconteo',false],['conCantidadReconteo',true]]){
            $(id).addEventListener('click',()=>{
                if(guardandoLocal || verConCantidad===conCantidad) return;
                verConCantidad=conCantidad;
                void consultarLocal();
            });
        }
    }
    $('btnDiferenciasLocal').addEventListener('click',()=>{
        $('consultaEstado').value='diferencias';void consultarLocal();
    });
    $('btnLimpiarLocal').addEventListener('click',()=>{
        verConCantidad=false;
        $('consultaLocaliza').value='';
        $('consultaCodigo').value='';
        $('consultaEstado').value='';
        void consultarLocal();
    });
    for(const evento of ['tomafisica:sesion','tomafisica:sesion-recuperada'])
        document.addEventListener(evento,()=>{limpiarPreparacionVisible();void cargarPreparaciones();});
    document.addEventListener('tomafisica:preparada',e=>{
        if(esAndroid && e.detail?.reconteoCiego && !e.detail.permanecer){
            $('consultaLocaliza').value='';
            $('consultaCodigo').value='';
        }
        void cargarPreparaciones(e.detail?.clave || '');
    });

    $('formCaptura').addEventListener('submit',e=>{void guardar(e);});
    function programarAutoGuardadoLocal() {
        clearTimeout(temporizadorLocal); temporizadorLocal=null;
        if(!snapshot||bloquearCambioToma()||$('pasoCaptura').hidden||!$('cantidadFinal').value.trim()) return;
        try {
            validarArticulo();
            validarCantidadFinal();
            if(!$('batch').value.trim()) return;
        } catch { return; }
        const key=snapshot.clave, loc=$('localiza').value, cod=$('codigo').value;
        temporizadorLocal=setTimeout(()=>{
            temporizadorLocal=null;
            if(snapshot?.clave===key&&loc===$('localiza').value&&cod===$('codigo').value&&
                !$('pasoCaptura').hidden&&document.activeElement!==$('batch')&&!bloquearCambioToma())
                $('formCaptura').requestSubmit();
        },800);
    }
    $('batch').addEventListener('change',programarAutoGuardadoLocal);
    $('batch').addEventListener('blur',programarAutoGuardadoLocal);
    for(const id of ['localiza','codigo','cantidad','unidadesSueltas','batch']) $(id).addEventListener('input',()=>{
        clearTimeout(temporizadorLocal); temporizadorLocal=null;
        if(id==='cantidad'||id==='unidadesSueltas') actualizarCantidadCaptura();
        if(id==='localiza'||id==='codigo') {
            if(articuloPrecargado) { $('cantidad').value=''; $('unidadesSueltas').value=''; $('cantidadFinal').value=''; $('batch').value=''; }
            articuloPrecargado='';
        }
    });
    for(const id of ['consultaLocaliza','consultaCodigo']) $(id).addEventListener('keydown',e=>{
        if(e.key==='Enter'){e.preventDefault();void consultarLocal();}
    });
    $('consultaEstado').addEventListener('change',()=>void consultarLocal());
    // Enter del escáner: jamás saltar al campo siguiente si el actual o
    // cualquier campo anterior es inválido. Tab y clic también deben respetarlo.
    for (let i = 0; i < pasosCaptura.length; i++) {
        const id = pasosCaptura[i];
        $(id).addEventListener('keydown', event => {
            if (event.key !== 'Enter' && (event.key !== 'Tab' || event.shiftKey)) return;
            event.preventDefault();
            event.stopPropagation();
            if(id==='cantidad') actualizarCantidadCaptura();
            if (!validarHasta(i)) return;
            if (i === pasosCaptura.length - 1) {
                $('formCaptura').requestSubmit();
            } else {
                enfocarCampo(pasosCaptura[i+1]);
                if(id==='cantidad') $('unidadesSueltas').select();
            }
        });
        $(id).addEventListener('input', () => {
            marcarCampo(id);
            mensaje('mensajeCaptura', '');
        });
        $(id).addEventListener('change', () => {
            // Mostrar error inmediato al cambiar a un valor incorrecto.
            if ($(id).value.trim()) validarHasta(i, false);
        });
    }
    // Un toque sobre un campo posterior tampoco omite la validación.
    $('formCaptura').addEventListener('focusin', event => {
        const i = pasosCaptura.indexOf(event.target?.id);
        if (i > 0 && !validarHasta(i-1)) return;
        if (i >= 0 && esAndroid) seguirCampoActivo(event.target);
    });
    $('localiza').addEventListener('input', event => {
        event.target.value = upper(event.target.value);
        if(snapshot) try {localStorage.setItem('toma-localiza:'+snapshot.clave,event.target.value);}catch{}
        marcarCampo('codigo');
    });
    for(const id of ['codigo','consultaCodigo','nuevoCodigoArticulo','nuevoCodigoBarras']) $(id).addEventListener('input',e=>{e.target.value=e.target.value.toUpperCase();});
    $('batch').addEventListener('input', event => {
        event.target.value = upper(event.target.value);
    });
    async function refrescarCodigosPendientes() {
        if(!snapshot) return;
        const key=snapshot.clave;
        const registros=await DB.listarCodigosIdentidad(snapshot);
        if(snapshot?.clave!==key)return;
        // Volver a construir el catálogo para no usar asociaciones rechazadas.
        codigos=new Map((snapshot.codigos||[]).map(x=>[upper(x.barras),upper(x.articulo)]));
        const lista=$('listaCodigosPendientes');lista.replaceChildren();
        for(const r of registros){
            if(['pendiente','incierto','sincronizado'].includes(r.estado)&&!codigos.has(r.codigoBarras))
                codigos.set(r.codigoBarras,r.codigoArticulo);
            const div=document.createElement('div');div.className='mensaje '+(r.estado==='conflicto'||r.estado==='error'?'error':'');
            div.textContent=r.codigoBarras+' → '+r.codigoArticulo+' · '+r.estado+(r.ultimoError?' · '+r.ultimoError:'');
            if(r.estado!=='sincronizado'){
                const quitar=document.createElement('button');
                quitar.type='button';quitar.className='boton secundario';quitar.textContent='Quitar pendiente';
                quitar.addEventListener('click',async()=>{
                    if(bloquearCambioToma())return;
                    if(!confirm('¿Quitar el código '+r.codigoBarras+' de los pendientes? No elimina códigos en Oracle ni modifica conteos ya capturados. Si hubo un envío sin confirmar, podría estar registrado.'))return;
                    guardandoCodigo=true;
                    try{await DB.eliminarCodigoPendiente(r.idOperacion);await refrescarCodigosPendientes();}
                    catch(e){mensaje('mensajeCodigoPendiente',e.message,'error');}
                    finally{guardandoCodigo=false;}
                });
                div.append(document.createTextNode(' '),quitar);
            }
            lista.append(div);
        }
        const pendientes=registros.filter(x=>x.estado!=='sincronizado').length;
        $('totalCodigosPendientes').textContent=String(pendientes);
        $('resumenCodigosSync').textContent=pendientes+' códigos de barras pendientes o por revisar.';
    }
    document.addEventListener('tomafisica:codigos',()=>void refrescarCodigosPendientes());
    $('nuevoCodigoArticulo').addEventListener('input',()=>{
        const a=articulos.get(upper($('nuevoCodigoArticulo').value));
        $('nuevoArticuloDescripcion').textContent=a?a.descripcion:'Digite un código de artículo existente.';
    });
    $('nuevoCodigoArticulo').addEventListener('keydown',e=>{
        if(e.key==='Enter'){e.preventDefault();$('nuevoCodigoBarras').focus();}
    });
    $('nuevoCodigoBarras').addEventListener('keydown',e=>{
        if(e.key==='Enter'){e.preventDefault();$('guardarCodigoPendiente').click();}
    });
    $('guardarCodigoPendiente').addEventListener('click',async()=>{
        if(!snapshot||bloquearCambioToma())return;
        const articulo=upper($('nuevoCodigoArticulo').value),barras=upper($('nuevoCodigoBarras').value);
        if(!articulos.has(articulo)||!barras||barras.length>25||/[\x00-\x1f\x7f%]/.test(barras)){
            mensaje('mensajeCodigoPendiente','Seleccione un artículo existente y un código válido (máximo 25 caracteres).','error');return;
        }
        const existente=codigos.get(barras)||(articulos.has(barras)?barras:null);
        if(existente){mensaje('mensajeCodigoPendiente',existente===articulo?'El código ya está disponible para este artículo.':'El código pertenece a otro artículo.',existente===articulo?'ok':'error');return;}
        guardandoCodigo=true;
        try{
            const r=await DB.guardarCodigoPendiente(snapshot.clave,articulo,barras);
            await refrescarCodigosPendientes();
            mensaje('mensajeCodigoPendiente','Código '+r.estado+' · '+barras+' → '+articulo,'ok');
            $('nuevoCodigoBarras').value='';$('nuevoCodigoBarras').focus();
        }catch(e){mensaje('mensajeCodigoPendiente',e.message,'error');}
        finally{guardandoCodigo=false;}
    });
    if(esAndroid&&typeof window.TomaAndroidEscanear==='function'){
        for(const id of ['nuevoCodigoArticulo','nuevoCodigoBarras']){
            const entrada=$(id),boton=document.createElement('button');
            boton.type='button';boton.className='boton secundario';boton.textContent='Escanear';
            entrada.after(boton);
            boton.addEventListener('click',async()=>{
                if(bloquearCambioToma()||!snapshot)return;
                clearTimeout(temporizadorLocal);temporizadorLocal=null;
                escaneandoCamara=true;const clave=snapshot.clave;
                try{
                    const valor=await window.TomaAndroidEscanear('codigo');
                    if(valor!==null&&snapshot?.clave===clave&&valor.length<=25){entrada.value=upper(valor);entrada.dispatchEvent(new Event('input',{bubbles:true}));}
                }catch(e){mensaje('mensajeCodigoPendiente',e.message,'error');}
                finally{escaneandoCamara=false;}
            });
        }
    }
    // Botones únicamente para el APK. El lector físico y la entrada manual
    // mantienen su comportamiento habitual. Se reutilizan los eventos Enter.
    if (esAndroid && typeof window.TomaAndroid.escanear === 'function') {
        const campos = [
            ['localiza','localización'], ['codigo','artículo'], ['batch','batch'],
            ['consultaLocaliza','localización'], ['consultaCodigo','artículo']
        ];
        for (const [id,nombre] of campos) {
            const campo=$(id);
            const etiqueta=campo.parentElement.querySelector('label');
            if (!etiqueta) continue;
            const fila=document.createElement('div');
            fila.style.cssText='display:flex;align-items:center;justify-content:space-between;gap:4px;flex-wrap:wrap;margin-bottom:3px';
            etiqueta.before(fila);
            fila.append(etiqueta);
            const boton=document.createElement('button');
            boton.type='button';
            boton.textContent='Escanear';
            boton.setAttribute('aria-label','Escanear '+nombre+' con cámara');
            boton.style.cssText='background:#b8202b;color:#fff;border:0;border-radius:5px;min-height:36px;padding:5px 9px;font-size:13px;font-weight:600;flex:none';
            fila.append(boton);
            // No provocar blur/auto-guardado al tocar el botón del escáner.
            boton.addEventListener('pointerdown', e=>e.preventDefault());
            boton.addEventListener('click', async ()=>{
                const consulta=id.startsWith('consulta');
                const mensajeId=consulta?'mensajeConsultaLocal':'mensajeCaptura';
                if (bloquearCambioToma() || !snapshot || campo.disabled) {
                    mensaje(mensajeId,'Seleccione una toma y termine la operación actual.','error'); return;
                }
                const indice=pasosCaptura.indexOf(id);
                clearTimeout(temporizadorLocal); temporizadorLocal=null;
                if (!consulta && indice>0 && !validarHasta(indice-1)) return;
                const clave=snapshot.clave;
                const loc=$('localiza').value, cod=$('codigo').value;
                const paso=consulta?'pasoConsulta':'pasoCaptura';
                escaneandoCamara=true; boton.disabled=true;
                let valor;
                try {
                    valor=await window.TomaAndroidEscanear(id);
                } catch(e) {
                    mensaje(mensajeId,e.message,'error'); return;
                } finally {
                    escaneandoCamara=false; boton.disabled=false;
                }
                if (valor===null) {
                    if (!consulta && snapshot?.clave===clave && !$(paso).hidden) enfocarCampo(id);
                    return; // cancelar no cambia ningún dato
                }
                if (snapshot?.clave!==clave || $(paso).hidden ||
                    (!consulta && (loc!==$('localiza').value || cod!==$('codigo').value))) {
                    mensaje(mensajeId,'Cambió el contexto del conteo; escanee nuevamente.','error'); return;
                }
                if (bloquearCambioToma()) return;
                // Conservar ceros iniciales; no convertir a número ni truncar.
                const max=campo.maxLength>0?campo.maxLength:100;
                if (typeof valor!=='string'||!valor.trim()||valor.length>max||/[\x00-\x1f\x7f]/.test(valor)) {
                    mensaje(mensajeId,'El código escaneado no es válido para este campo (máximo '+max+' caracteres).','error');
                    return;
                }
                campo.value=valor;
                campo.dispatchEvent(new Event('input',{bubbles:true}));
                campo.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',code:'Enter',bubbles:true,cancelable:true}));
            });
        }
    }
    if (esLocal) {
        $('sincronizar').hidden = true;
        $('instruccionLocal').hidden = false;
        $('volverOnline').hidden = true;
        $('conexion').textContent = 'Aplicación local: los conteos se guardan sin internet';
    } else {
        $('aplicarResultado').hidden = true;
        $('sincronizar').addEventListener('click',()=>{void sincronizar();});
    }
    $('aplicarResultado').addEventListener('click',()=>{$('archivoResultado').click();});
    $('archivoResultado').addEventListener('change',async e=>{
        const f = e.target.files?.[0];
        if (!f) return;
        try {
            if (f.size > 20 * 1024 * 1024)
                throw new Error('El resultado excede 20 MB.');
            const datos = JSON.parse(await f.text());
            const n = await DB.aplicarResultado(datos);
            await cargarPreparaciones(datos.clave);
            estado('Resultado aplicado: '+n+
                ' operaciones actualizadas. Revise los conflictos y pendientes.','ok');
        } catch(error) {
            estado('No se pudo aplicar resultado: '+error.message,'error');
        } finally {e.target.value='';}
    });
    $('exportar').addEventListener('click',()=>{void respaldo(false);});
    $('exportarSync').addEventListener('click',()=>{
        if (!snapshot) return;
        void respaldo(true).catch(e=>estado('Error al exportar: '+e.message,'error'));
    });
    try {
        await DB.abrir();
        if (navigator.storage?.persist) navigator.storage.persist().catch(()=>{});
        const param = new URLSearchParams(location.search).get('clave') || '';
        await cargarPreparaciones(param);
    } catch(e) {
        estado('No fue posible abrir el almacenamiento local: '+e.message,'error');
        $('guardar').disabled = true; $('sincronizar').disabled = true;
    }
})();
