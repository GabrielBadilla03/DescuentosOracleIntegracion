/* Conteo desconectado: ninguna petición durante la captura. Sólo sincroniza al pulsar el botón. */
(async function () {
    'use strict';
    const $ = id => document.getElementById(id);
    const DB = window.TomaOfflineDB;
    const esLocal = ['localhost','127.0.0.1','[::1]'].includes(location.hostname);
    // La captura en la web remota queda prohibida; la única UI de conteos es localhost.
    if (!esLocal) {
        document.querySelectorAll('button,input,select').forEach(x=>x.disabled=true);
        $('avisoGeneral').textContent = 'Los conteos solo se realizan en TomaFisica.Local (http://localhost:5080).';
        return;
    }
    const base = new URL('../', location.href);
    const urlIdentidad = new URL('ConteoTomaFisica/OfflineIdentidad', base);
    const urlSync = new URL('ConteoTomaFisica/OfflineSincronizar', base);
    const upper = x => String(x ?? '').trim().toUpperCase();
    const filaKey = (l,a) => upper(l) + '|' + upper(a);
    let snapshot = null, preparando = false, sincronizando = false, filas = [];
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
        $('origen').innerHTML = '<option value="">Seleccione origen</option>';
        for(const o of (data.origenes || [])) {
            const opt = document.createElement('option');
            opt.value = String(o.codigo);
            opt.textContent = o.descripcion ? o.codigo+' - '+o.descripcion : String(o.codigo);
            $('origen').appendChild(opt);
        }
    }
    async function cargarPreparaciones(seleccionar = '') {
        const todas = await DB.listarPreparaciones();
        $('preparacion').innerHTML = '';
        if (!todas.length) {
            const o = document.createElement('option'); o.value = '';
            o.textContent = 'No hay tomas preparadas'; $('preparacion').appendChild(o);
            $('preparacion').disabled = true; $('guardar').disabled = true;
            estado('No hay datos offline. Conéctese y prepare una toma desde Conteo Toma Física.', 'error');
            return;
        }
        $('preparacion').disabled = false;
        for (const p of todas) {
            const o = document.createElement('option');
            o.value = p.clave;
            o.textContent = 'Toma '+p.secuencia+' · Conteo '+p.modo+' · '+p.bodega+' · '+p.usuario;
            $('preparacion').appendChild(o);
        }
        const key = seleccionar && todas.some(x=>x.clave===seleccionar) ?
            seleccionar : todas[0].clave;
        $('preparacion').value = key;
        await cargarPreparacion(key);
    }
    async function cargarPreparacion(key) {
        if (sincronizando) return;
        preparando = true;
        try {
            snapshot = await DB.obtenerPreparacion(key);
            if (!snapshot) throw new Error('No se encontró la toma preparada.');
            seleccionarCatalogos(snapshot);
            for (const b of document.querySelectorAll('[data-etapa]')) {
                const activo=b.dataset.etapa===String(snapshot.modo);
                b.className='boton '+(activo?'principal':'secundario');
                b.setAttribute('aria-pressed',String(activo));
            }
            $('fechaPreparacion').textContent = 'Preparado: ' +
                new Date(snapshot.preparadoEn).toLocaleString('es-CR');
            $('datosToma').textContent = 'Consecutivo '+snapshot.secuencia+
                ' · Conteo '+snapshot.modo+' · Bodega '+snapshot.bodega+
                ' · Usuario '+snapshot.usuario+
                ' · '+snapshot.articulos.length+' artículos · '+
                snapshot.localizaciones.length+' localizaciones';
            $('guardar').disabled = false;
            $('formCaptura').reset();
            limpiarValidacionCampos();
            $('descripcionArticulo').textContent = 'Escanee o digite un artículo.';
            mensaje('mensajeCaptura','');
            await refrescarFilas();
            estado('Modo local listo. Los datos de esta preparación se consultan sin internet.', 'ok');
            $('localiza').focus();
        } catch(e) {
            estado(e.message,'error');
            $('guardar').disabled = true;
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
    async function consultarLocal() {
        const lista = $('listaConsultaLocal');
        lista.replaceChildren();
        if (!snapshot) {
            $('mensajeConsultaLocal').textContent='Importe una toma para consultar.';
            return;
        }
        const localiza = upper($('consultaLocaliza').value);
        const codigoEntrada = upper($('consultaCodigo').value);
        const codigo = codigos.get(codigoEntrada) || codigoEntrada;
        const filtroEstado = $('consultaEstado').value;
        const localMap = new Map(filas.map(x => [filaKey(x.localiza,x.codigoArticulo),x]));
        const resultados = [];
        // Mostrar tanto registros de Oracle (instantánea descargada) como locales,
        // al igual que la consulta de la página web anterior.
        for (const remoto of snapshot.detalles || []) {
            const key = filaKey(remoto.localiza,remoto.articulo);
            if (localMap.has(key)) continue;
            resultados.push({localiza:remoto.localiza,codigoArticulo:remoto.articulo,
                conteo1:remoto.conteo1,conteo2:remoto.conteo2,conteo3:remoto.conteo3,
                origen:remoto.origen,batch:remoto.batch,estado:'oracle'});
        }
        resultados.push(...filas);
        const visibles = resultados.filter(x=>
            (!localiza || upper(x.localiza).includes(localiza)) &&
            (!codigo || upper(x.codigoArticulo).includes(codigo)) &&
            (!filtroEstado || x.estado===filtroEstado));
        const limite = 200;
        $('mensajeConsultaLocal').textContent = visibles.length+
            ' registros: datos de Oracle descargados + capturas de este equipo.'+
            (visibles.length>limite?' Se muestran los primeros '+limite+'; filtre para encontrar otros.':'');
        for (const x of visibles.slice(0,limite).reverse()) {
            const card=document.createElement('div');card.className='registro';
            const descripcion=articulos.get(upper(x.codigoArticulo))?.descripcion || '';
            const info=document.createElement('div');info.className='registro-main';
            const principal=document.createElement('strong');
            const cantidad = x.estado==='oracle' ? '-' : x.cantidad;
            principal.textContent=x.localiza+' · '+x.codigoArticulo+
                (x.estado==='oracle'?' · En Oracle':' · Cantidad '+cantidad);
            const secundario=document.createElement('small');
            secundario.textContent=descripcion+' · Origen '+(x.origen ?? '-')+
                ' · Batch '+(x.batch || '-')+' · '+x.estado;
            const conteos=document.createElement('small');
            if (x.estado==='oracle') {
                conteos.textContent='Conteo 1: '+(x.conteo1 ?? '-')+
                    ' · Conteo 2: '+(x.conteo2 ?? '-')+
                    ' · Verificación: '+(x.conteo3 ?? '-');
            } else {
                conteos.textContent='Etapa '+x.modo+' · '+x.cantidad+
                    (x.ultimoError ? ' · '+x.ultimoError : '');
            }
            info.append(principal,secundario,conteos);
            card.append(info);
            if (x.estado==='pendiente'||x.estado==='error') {
                const editar=document.createElement('button');
                editar.type='button';editar.className='boton pequeno secundario';
                editar.textContent='Editar pendiente';
                editar.onclick=()=>{
                    $('localiza').value=x.localiza;
                    $('codigo').value=x.codigoArticulo;
                    $('cantidad').value=x.cantidad;
                    $('origen').value=x.origen || '';
                    $('batch').value=x.batch || '';
                    mostrarVentana('capturar');
                    previsualizar();
                    $('cantidad').focus();
                };
                card.append(editar);
            }
            lista.append(card);
        }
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
            if (x.estado !== 'sincronizado') {
                const quitar = document.createElement('button');
                quitar.className = 'boton pequeno peligro'; quitar.type='button';
                quitar.textContent='Descartar';
                quitar.disabled = sincronizando;
                quitar.addEventListener('click',async()=>{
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
        let codigo = upper(entrada);
        let cantidadCodigo = '';
        const delimiter = snapshot.delimitador || '%';
        const idx = codigo.indexOf(delimiter);
        if (idx > 0) {
            cantidadCodigo = codigo.slice(idx+delimiter.length);
            codigo = codigo.slice(0,idx);
        }
        const articuloCodigo = codigos.get(codigo) || codigo;
        const articulo = articulos.get(articuloCodigo);
        if (!articulo) throw new Error('El artículo o código de barras no estaba en el catálogo descargado.');
        return {articulo, cantidadCodigo};
    }
    // Validación progresiva para lectores de códigos de barras y handheld.
    // Enter, Tab, clic y Guardar deben respetar localización -> artículo ->
    // cantidad -> origen -> batch; los catálogos ya están descargados y nunca
    // se consulta Oracle durante la captura.
    const pasosCaptura = ['localiza','codigo','cantidad','origen','batch'];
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
    function enfocarCampo(id) {
        const campo = $(id);
        campo.focus({ preventScroll: true });
        campo.scrollIntoView({ block:'center', behavior:'auto' });
    }
    function validarLocalizacion() {
        if (!snapshot) throw new Error('Primero seleccione una toma preparada.');
        const localiza = upper($('localiza').value);
        if (!localiza) throw new Error('Debe escanear o digitar una localización.');
        if (!localizaciones.has(localiza))
            throw new Error('La localización ' + localiza + ' no existe en la bodega de esta toma.');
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
        if (modo === '2' && referencia?.conteo1 == null)
            throw new Error('Este artículo y localización no tienen Conteo 1 confirmado en Oracle.');
        if (modo === '3' && referencia?.conteo2 == null)
            throw new Error('Este artículo y localización no tienen Conteo 2 confirmado en Oracle.');
        const actual = modo === '1' ? referencia?.conteo1 : modo === '2' ? referencia?.conteo2 : referencia?.conteo3;
        if (actual != null)
            throw new Error('Este artículo ya tiene un conteo de esta etapa en Oracle. No se sobrescribe.');
        return { articulo, articuloKey, referencia, modo, cantidadCodigo };
    }
    function validarCantidad() {
        const { cantidadCodigo } = validarArticulo();
        const cantidad = $('cantidad').value.trim() || cantidadCodigo.trim();
        if (!/^[0-9]{1,10}(?:[.,][0-9]{1,4})?$/.test(cantidad) ||
            Number(cantidad.replace(',','.')) >= 10000000000)
            throw new Error('Ingrese una cantidad válida (0 o más, máximo 4 decimales).');
        $('cantidad').value = cantidad.replace(',','.');
        return $('cantidad').value;
    }
    function validarOrigen() {
        const { referencia, modo } = validarArticulo();
        const origen = $('origen').value.trim() ||
            (modo !== '1' && referencia?.origen != null ? String(referencia.origen) : '');
        if (modo === '1' && !origen)
            throw new Error('Seleccione un origen antes de continuar.');
        if (origen && !origenes.has(origen))
            throw new Error('El origen no está en el catálogo de esta toma.');
        return origen;
    }
    function validarBatch() {
        const { articulo, articuloKey, referencia, modo } = validarArticulo();
        const batch = upper($('batch').value) ||
            (modo !== '1' ? upper(referencia?.batch) : '');
        if (articulo.requiereBatch && !batch)
            throw new Error('Este artículo requiere batch. Escanee o digite uno.');
        if (batch.length > 30)
            throw new Error('El batch no puede superar 30 caracteres.');
        if (articulo.requiereBatch && !batches.has(batch + '|' + articuloKey))
            throw new Error('El batch ' + batch + ' no existe para este artículo en PRDBATCH.');
        return batch;
    }
    function validarHasta(indice, enfocarError = true) {
        const validadores = [validarLocalizacion, validarArticulo, validarCantidad, validarOrigen, validarBatch];
        for (let i = 0; i <= indice; i++) {
            try {
                const dato = validadores[i]();
                marcarCampo(pasosCaptura[i]);
                if (i === 1) {
                    $('descripcionArticulo').textContent = dato.articulo.codigo + ' — ' +
                        (dato.articulo.descripcion || '') +
                        (dato.articulo.requiereBatch ? ' · Batch obligatorio' : '');
                    if (dato.cantidadCodigo && !$('cantidad').value.trim())
                        $('cantidad').value = dato.cantidadCodigo;
                }
            } catch (error) {
                marcarCampo(pasosCaptura[i], error.message, true);
                mensaje('mensajeCaptura', error.message, 'error');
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
            cantidad:$('cantidad').value.trim(), origen:validarOrigen(),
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
        if (preparando || sincronizando) return;
        try {
            const r = validarCaptura();
            if (!r) return;
            const row = await DB.guardarConteo(snapshot.clave,r);
            await refrescarFilas();
            mensaje('mensajeCaptura','Guardado LOCALMENTE: '+row.codigoArticulo+' = '+row.cantidad,'ok');
            $('codigo').value=''; $('cantidad').value=''; $('batch').value='';
            $('origen').value=''; $('descripcionArticulo').textContent = 'Escanee o digite un artículo.';
            limpiarValidacionCampos();
            $('codigo').focus();
        } catch(e) { mensaje('mensajeCaptura',e.message,'error'); }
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
                            cantidad:op.cantidad,origen:op.origen,batch:op.batch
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
        const conteos = await DB.listarConteos(snapshot.clave);
        const contenido = {
            version:1,exportadoEn:new Date().toISOString(),
            preparacion:snapshot, conteos
        };
        const blob = new Blob([JSON.stringify(contenido,null,2)],{type:'application/json'});
        const url = URL.createObjectURL(blob);
        const a=document.createElement('a');
        a.href=url;
        a.download='toma-'+snapshot.secuencia+'-conteo-'+snapshot.modo+(paraSincronizar?'-para-sincronizar':'-respaldo')+'.json';
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(()=>URL.revokeObjectURL(url),1000);
        if (paraSincronizar) {
            await DB.marcarParaEnvio(snapshot.clave,
                conteos.filter(x=>['pendiente','error','incierto'].includes(x.estado))
                    .map(x=>x.idOperacion));
            await refrescarFilas();
            estado('Archivo para sincronizar exportado. Abra la página web principal y use «Sincronizar archivo local». Después importe aquí el resultado. Los registros exportados quedan bloqueados para edición.','ok');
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
            estado('Respaldo restaurado. Nuevos conteos recuperados: '+resultado.nuevos+
                '. Verifique los pendientes antes de sincronizar.','ok');
        } catch(error) { estado('No se pudo restaurar: '+error.message,'error'); }
        finally { e.target.value=''; }
    });
    for (const b of document.querySelectorAll('[data-etapa]')) {
        b.addEventListener('click',async()=>{
            const preparados=await DB.listarPreparaciones();
            const nueva=preparados.find(x=>String(x.modo)===b.dataset.etapa);
            if (!nueva) {
                estado('No hay preparación local de Conteo '+b.dataset.etapa+
                    '. Descargue esa etapa desde la web e importe el archivo antes de contar.','error');
                return;
            }
            $('preparacion').value=nueva.clave;
            await cargarPreparacion(nueva.clave);
        });
    }
    $('tabCapturar').addEventListener('click',()=>mostrarVentana('capturar'));
    $('tabConsultar').addEventListener('click',()=>mostrarVentana('consultar'));
    $('btnBuscarLocal').addEventListener('click',()=>{void consultarLocal();});
    $('btnLimpiarLocal').addEventListener('click',()=>{
        $('consultaLocaliza').value='';
        $('consultaCodigo').value='';
        $('consultaEstado').value='';
        void consultarLocal();
    });
    document.addEventListener('tomafisica:preparada',e=>{
        void cargarPreparaciones(e.detail?.clave || '');
    });
    $('preparacion').addEventListener('change',e=>{void cargarPreparacion(e.target.value);});
    $('formCaptura').addEventListener('submit',e=>{void guardar(e);});
    // Enter del escáner: jamás saltar al campo siguiente si el actual o
    // cualquier campo anterior es inválido. Tab y clic también deben respetarlo.
    for (let i = 0; i < pasosCaptura.length; i++) {
        const id = pasosCaptura[i];
        $(id).addEventListener('keydown', event => {
            if (event.key !== 'Enter' && (event.key !== 'Tab' || event.shiftKey)) return;
            event.preventDefault();
            event.stopPropagation();
            if (!validarHasta(i)) return;
            if (i === pasosCaptura.length - 1) {
                $('formCaptura').requestSubmit();
            } else {
                enfocarCampo(pasosCaptura[i+1]);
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
    });
    $('localiza').addEventListener('input', event => {
        event.target.value = upper(event.target.value);
        marcarCampo('codigo');
    });
    $('batch').addEventListener('input', event => {
        event.target.value = upper(event.target.value);
    });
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