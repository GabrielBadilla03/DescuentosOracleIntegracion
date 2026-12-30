/* Almacenamiento local de Conteo Toma Física. Sólo en localhost.
 * Nunca se borran pendientes al cerrar sesión ni tras errores de sincronización. */
(function () {
    'use strict';
    const NAME = 'toma-fisica-offline-v1';
    const VERSION = 2;
    function request(req) {
        return new Promise((resolve, reject) => {
            req.onsuccess = () => resolve(req.result);
            req.onerror = () => reject(req.error || new Error('Error de almacenamiento local.'));
        });
    }
    function terminado(tx) {
        return new Promise((resolve, reject) => {
            tx.oncomplete = () => resolve();
            tx.onabort = () => reject(tx.error || new Error('No se pudo guardar localmente.'));
            tx.onerror = () => reject(tx.error || new Error('Error de IndexedDB.'));
        });
    }
    let apertura;
    function abrir() {
        if (!('indexedDB' in window)) return Promise.reject(new Error('Este navegador no admite IndexedDB.'));
        if (!apertura) apertura = new Promise((resolve, reject) => {
            const r = indexedDB.open(NAME, VERSION);
            r.onupgradeneeded = () => {
                const db = r.result;
                if (!db.objectStoreNames.contains('preparaciones'))
                    db.createObjectStore('preparaciones', {keyPath:'clave'});
                if (!db.objectStoreNames.contains('codigosPendientes')) {
                    const store = db.createObjectStore('codigosPendientes', {keyPath:'idOperacion'});
                    store.createIndex('por_preparacion','clave',{unique:false});
                    store.createIndex('por_codigo','claveCodigo',{unique:true});
                }
                if (!db.objectStoreNames.contains('conteos')) {
                    const store = db.createObjectStore('conteos', {keyPath:'idOperacion'});
                    store.createIndex('por_preparacion', 'clave', {unique:false});
                    store.createIndex('por_fila', 'claveFila', {unique:true});
                }
            };
            r.onsuccess = () => {
                r.result.onversionchange = () => r.result.close();
                resolve(r.result);
            };
            r.onerror = () => reject(r.error || new Error('No se puede abrir la base local.'));
            r.onblocked = () => reject(new Error('Cierre las otras pestañas de Conteo Offline y reintente.'));
        }).catch(e => { apertura = null; throw e; });
        return apertura;
    }
    function clave(snapshot) {
        return [snapshot.usuario, snapshot.cia, snapshot.sucursal,
            snapshot.secuencia, snapshot.modo].map(x => String(x ?? '').trim().toUpperCase()).join('|');
    }
    function filaKey(prep, localiza, articulo) {
        return [prep, String(localiza).trim().toUpperCase(),
            String(articulo).trim().toUpperCase()].join('|');
    }
    async function guardarPreparacion(s) {
        if (!s || s.ok !== true || s.version !== 1 ||
            !s.secuencia || !['1','2','3'].includes(String(s.modo)) ||
            !s.usuario || !s.cia || !s.sucursal || !Array.isArray(s.articulos) ||
            !Array.isArray(s.localizaciones) || !Array.isArray(s.detalles) ||
            !Array.isArray(s.codigos) || !Array.isArray(s.batches))
            throw new Error('El paquete recibido del servidor está incompleto. No se guardó.');
        const db = await abrir();
        const dato = {...s, clave:clave(s)};
        const tx=db.transaction(['preparaciones','conteos','codigosPendientes'],'readwrite');
        const done=terminado(tx), ps=tx.objectStore('preparaciones'), store=tx.objectStore('conteos'), cs=tx.objectStore('codigosPendientes');
        try {
            if(dato.reconteoCiego&&(!Array.isArray(dato.asignaciones)||dato.detalles.length!==0))
                throw new Error('Paquete de reconteo inválido.');
            const todas=await request(ps.getAll());
            const ops=await request(store.getAll());
            const codigos=await request(cs.getAll());
            // Nunca sustituir una toma (ni su etapa o usuario) con envíos sin confirmar.
            // Incluye conflictos: se deben revisar y descartar explícitamente si procede.
            if(ops.some(x=>x.estado!=='sincronizado')||codigos.some(x=>x.estado!=='sincronizado'))
                throw new Error('Hay datos de la toma anterior sin confirmar. Sincronice o resuelva los conflictos en Enviar antes de descargar otra toma.');
            // La descarga ya fue recibida y validada. Reemplazo atómico: si
            // falla IndexedDB, se conserva íntegra la preparación anterior.
            for(const previa of todas)ps.delete(previa.clave);
            for(const x of ops)store.delete(x.idOperacion);
            for(const x of codigos)cs.delete(x.idOperacion);
            ps.put(dato);
            await done;
            return dato.clave;
        }catch(e){try{tx.abort()}catch{} await done.catch(()=>{});throw e;}
    }
    async function comprobarNuevaDescarga(){
        const db=await abrir(),tx=db.transaction(['conteos','codigosPendientes'],'readonly');
        const operaciones=await request(tx.objectStore('conteos').getAll());
        const codigos=await request(tx.objectStore('codigosPendientes').getAll());
        if([...operaciones,...codigos].some(x=>x.estado!=='sincronizado'))
            throw new Error('Sincronice los datos de la toma guardada antes de descargar otra. Si hay conflictos, revíselos en Enviar.');
    }

    async function listarPreparaciones() {
        const db = await abrir();
        const tx = db.transaction('preparaciones', 'readonly');
        const result = await request(tx.objectStore('preparaciones').getAll());
        return result.sort((a,b) => String(b.preparadoEn).localeCompare(String(a.preparadoEn)));
    }
    async function obtenerPreparacion(k) {
        const db = await abrir();
        return request(db.transaction('preparaciones','readonly').objectStore('preparaciones').get(k));
    }
    async function listarConteos(k) {
        const db = await abrir();
        const tx = db.transaction('conteos','readonly');
        const rows = await request(tx.objectStore('conteos').index('por_preparacion').getAll(k));
        return rows.sort((a,b) => String(a.guardadoEn).localeCompare(String(b.guardadoEn)));
    }
    // WebView Android anterior a Chromium 92 puede no implementar randomUUID.
    // Conservar UUID v4 criptográfico, nunca usar Math.random.
    function nuevoId() {
        if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
        const bytes = crypto.getRandomValues(new Uint8Array(16));
        bytes[6] = (bytes[6] & 15) | 64;
        bytes[8] = (bytes[8] & 63) | 128;
        const hex = Array.from(bytes,b=>b.toString(16).padStart(2,'0')).join('');
        return hex.slice(0,8)+'-'+hex.slice(8,12)+'-'+hex.slice(12,16)+'-'+hex.slice(16,20)+'-'+hex.slice(20);
    }
    async function guardarConteo(k, datos) {
        const db = await abrir();
        const key = filaKey(k,datos.localiza,datos.codigoArticulo);
        const tx = db.transaction('conteos','readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        const previo = await request(store.index('por_fila').get(key));
        if (previo && !['pendiente','error'].includes(previo.estado)) {
            tx.abort();
            await done.catch(() => {});
            throw new Error('Esta fila ya fue enviada o presenta un conflicto. No se puede sobrescribir.');
        }
        const row = {
            ...datos, clave:k, claveFila:key,
            // Al modificar un conteo todavía no enviado se conserva su ID.
            idOperacion: previo?.idOperacion || nuevoId(),
            estado:'pendiente',
            guardadoEn:new Date().toISOString(),
            ultimoError:''
        };
        store.put(row);
        await done;
        return row;
    }
    async function guardarReconteo(k,idAsignacion,cantidad,cajas='',localizaEncontrada='',unidadesSueltas='') {
        const db=await abrir(),tx=db.transaction(['preparaciones','conteos'],'readwrite'),done=terminado(tx);
        const store=tx.objectStore('conteos');
        try {
            const prep=await request(tx.objectStore('preparaciones').get(k));
            const tarea=prep?.reconteoCiego&&prep.asignaciones?.find(x=>x.idAsignacion===idAsignacion);
            if(!tarea||tarea.completa)throw new Error('La asignación no está pendiente.');
            const loc=String(tarea.requiereLocalizacion?localizaEncontrada:tarea.localiza??'').trim().toUpperCase();
            if(!loc||loc.length>15||(tarea.requiereLocalizacion&&loc==='999'))
                throw new Error('Indique una localización física válida de hasta 15 caracteres, distinta de 999.');
            if(!tarea.requiereLocalizacion&&localizaEncontrada&&String(localizaEncontrada).trim().toUpperCase()!==loc)
                throw new Error('No se puede cambiar la ubicación asignada.');
            if(!/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(String(cantidad))||Number(cantidad)>=10000000000)
                throw new Error('Cantidad inválida.');
            if(cajas!==''&&!/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(String(cajas)))
                throw new Error('Cantidad de cajas inválida.');
            if(unidadesSueltas!==''&&!/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(String(unidadesSueltas)))
                throw new Error('Unidades sueltas inválidas.');
            const key=k+'|RECONTEO|'+idAsignacion;
            const anterior=await request(store.index('por_fila').get(key));
            if(anterior&&!['pendiente','error'].includes(anterior.estado))
                throw new Error('La asignación ya fue enviada o requiere revisión.');
            const row={clave:k,claveFila:key,idOperacion:anterior?.idOperacion||nuevoId(),idAsignacion,
                tipoOperacion:'RECONTEO',secuencia:prep.secuencia,modo:String(tarea.modo??prep.modo),
                localiza:loc,codigoArticulo:tarea.articulo,cantidad:String(cantidad),cajas:String(cajas),unidadesSueltas:String(unidadesSueltas),origen:'',batch:'',
                estado:'pendiente',guardadoEn:new Date().toISOString(),ultimoError:''};
            store.put(row);await done;return row;
        }catch(e){try{tx.abort()}catch{}await done.catch(()=>{});throw e;}
    }
    async function guardarCorreccion(k, datos) {
        const db=await abrir(), tx=db.transaction(['preparaciones','conteos'],'readwrite'), done=terminado(tx);
        const store=tx.objectStore('conteos');
        try {
            const prep=await request(tx.objectStore('preparaciones').get(k));
            const modo=['2','3'].includes(String(prep?.tipoToma))?'2':['P','1','4'].includes(String(prep?.tipoToma))?'1':'';
            if(!prep||!modo||String(datos.modo)!==modo) throw new Error('Descargue nuevamente la toma.');
            const normal=filaKey(k,datos.localiza,datos.codigoArticulo);
            const original=await request(store.index('por_fila').get(normal));
            if(original && original.estado!=='sincronizado') throw new Error('Hay un conteo local sin confirmar. Sincronícelo primero.');
            const ref=prep.detalles.find(x=>filaKey(k,x.localiza,x.articulo)===normal);
            const anterior=ref?.['conteo'+modo];
            if(anterior==null) throw new Error('No existe un conteo físico confirmado para corregir.');
            if(!/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(String(datos.cantidad))||Number(datos.cantidad)>=10000000000)
                throw new Error('Cantidad inválida.');
            const key=normal+'|CORRECCION';
            const previo=await request(store.index('por_fila').get(key));
            if(previo && !['pendiente','error','sincronizado'].includes(previo.estado))
                throw new Error('Corrección sin resolver. Sincronice o descargue nuevamente la toma.');
            if(previo?.estado==='sincronizado') store.delete(previo.idOperacion);
            const row={...datos,modo,secuencia:prep.secuencia,clave:k,claveFila:key,
                tipoOperacion:'CORRECCION',cantidadAnterior:String(anterior),origen:'',batch:'',
                idOperacion:previo&&previo.estado!=='sincronizado'?previo.idOperacion:nuevoId(),
                estado:'pendiente',guardadoEn:new Date().toISOString(),ultimoError:''};
            store.put(row); await done; return row;
        }catch(e){try{tx.abort()}catch{} await done.catch(()=>{}); throw e;}
    }
    async function marcarParaEnvio(k, ids) {
        const db = await abrir();
        const tx = db.transaction('conteos','readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        try {
            for (const id of ids) {
                const row = await request(store.get(id));
                if (row && row.clave === k && ['pendiente','error'].includes(row.estado)) {
                    row.estado = 'incierto';
                    row.ultimoError = 'Respaldo exportado para sincronización; no editar hasta aplicar el resultado.';
                    store.put(row);
                }
            }
            await done;
        } catch (e) {
            try { tx.abort(); } catch {}
            await done.catch(()=>{});
            throw e;
        }
    }
    // El APK permite reenviar el mismo registro en conflicto sin desbloquear su edición.
    // Esta regla se verifica al listar y también dentro de la transacción de envío.
    function puedeEnviarConteo(row) {
        return ['pendiente','error','incierto'].includes(row.estado) ||
            (row.estado === 'conflicto' && !!window.TomaAndroid &&
                window.location.origin === 'https://appassets.androidplatform.net');
    }
    // Leer y congelar el movimiento en una sola transacción de IndexedDB.
    // No editar un payload cuyo envío puede haber sido recibido por Oracle.
    async function tomarParaEnvio(k,id) {
        const db = await abrir();
        const tx = db.transaction('conteos','readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        const row = await request(store.get(id));
        if (!row || row.clave !== k || !puedeEnviarConteo(row)) {
            await done;
            return null;
        }
        row.estado = 'incierto';
        row.ultimoError = 'Envío en curso o pendiente de confirmación; conservar ID.';
        store.put(row);
        await done;
        return row;
    }
    async function actualizarEstado(id,estado,mensaje) {
        const db = await abrir();
        const tx = db.transaction(['conteos','preparaciones'],'readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        const r = await request(store.get(id));
        if (r) {
            r.estado = estado;
            r.ultimoError = mensaje || '';
            if (estado === 'sincronizado') {
                r.sincronizadoEn = new Date().toISOString();
                if(r.tipoOperacion==='RECONTEO'){
                    const ps=tx.objectStore('preparaciones'), prep=await request(ps.get(r.clave));
                    const tarea=prep?.asignaciones?.find(x=>x.idAsignacion===r.idAsignacion);
                    if(tarea){tarea.localiza=r.localiza;tarea.requiereLocalizacion=false;tarea.completa=true;ps.put(prep);}
                }
                if(r.tipoOperacion==='CORRECCION') {
                    const ps=tx.objectStore('preparaciones'), prep=await request(ps.get(r.clave));
                    const ref=prep?.detalles.find(x=>filaKey(r.clave,x.localiza,x.articulo)===filaKey(r.clave,r.localiza,r.codigoArticulo));
                    if(ref) {
                        ref['conteo'+r.modo]=r.cantidad;
                        ps.put(prep);
                        const normal=await request(store.index('por_fila').get(filaKey(r.clave,r.localiza,r.codigoArticulo)));
                        if(normal?.estado==='sincronizado'&&String(normal.modo)===String(r.modo)) {
                            normal.cantidad=r.cantidad;
                            store.put(normal);
                        }
                    }
                }
            }
            store.put(r);
        }
        await done;
    }
    async function eliminarConteo(id) {
        const db = await abrir();
        const tx = db.transaction('conteos','readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        const row = await request(store.get(id));
        if (row && row.estado !== 'sincronizado' && row.estado !== 'incierto') store.delete(id);
        await done;
    }
    async function restaurarRespaldo(paquete) {
        if (!paquete || paquete.version !== 1 || !paquete.preparacion ||
            !Array.isArray(paquete.conteos)) throw new Error('Formato de respaldo inválido.');
        const s = paquete.preparacion;
        if (s.version !== 1 || !s.usuario || !s.cia || !s.sucursal ||
            !s.secuencia || !['1','2','3'].includes(String(s.modo)) ||
            !Array.isArray(s.articulos) || !Array.isArray(s.localizaciones) ||
            !Array.isArray(s.codigos) || !Array.isArray(s.detalles) ||
            !Array.isArray(s.batches)) throw new Error('La preparación del respaldo está incompleta.');
        const k = clave(s);
        if(paquete.codigosPendientes!=null&&(!Array.isArray(paquete.codigosPendientes)||paquete.codigosPendientes.length>50000))throw new Error('Lista de códigos inválida.');
        const ids = new Set(), filas = new Set();
        for (const r of paquete.conteos) {
            if (r.clave !== k || typeof r.idOperacion !== 'string' ||
                !/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(r.idOperacion) ||
                !['pendiente','error','incierto','conflicto','sincronizado'].includes(r.estado) ||
                r.claveFila !== filaKey(k,r.localiza,r.codigoArticulo) ||
                String(r.secuencia)!==String(s.secuencia) ||
                String(r.modo)!==String(s.modo) ||
                !/^[0-9]{1,10}(?:\.[0-9]{1,4})?$/.test(String(r.cantidad)) ||
                ids.has(r.idOperacion) || filas.has(r.claveFila))
                throw new Error('El respaldo contiene un conteo incorrecto o duplicado.');
            ids.add(r.idOperacion); filas.add(r.claveFila);
        }
        const db = await abrir();
        const tx = db.transaction(['preparaciones','conteos','codigosPendientes'],'readwrite');
        const done = terminado(tx);
        const prepStore = tx.objectStore('preparaciones');
        const countStore = tx.objectStore('conteos');
        const codigoStore=tx.objectStore('codigosPendientes');
        let nuevos = 0, nuevosCodigos=0;
        try {
            const otras=await request(prepStore.getAll());
            if(otras.some(x=>x.clave!==k))
                throw new Error('Solo se admite una toma guardada. Descargue la toma correspondiente después de sincronizar la anterior.');
            const existePrep = await request(prepStore.get(k));
            // Si ya hay una preparación, conservarla; nunca sobrescribir
            // catálogos más recientes por un respaldo antiguo.
            if (!existePrep) {
                prepStore.put({...s,clave:k});
            } else if (Date.parse(s.preparadoEn) > Date.parse(existePrep.preparadoEn)) {
                const previas = await request(countStore.index('por_preparacion').getAll(k));
                if (previas.some(x=>x.estado!=='sincronizado'))
                    throw new Error('Esta toma tiene conteos locales no confirmados. Sincronice o resuelva los pendientes antes de actualizar la preparación.');
                prepStore.put({...s,clave:k});
            }
            for (const r of paquete.conteos) {
                const existente = await request(countStore.index('por_fila').get(r.claveFila));
                if (existente) {
                    // No sobrescribir jamás un registro local más reciente,
                    // sincronizado, o con otro identificador de operación.
                    if (existente.idOperacion !== r.idOperacion) continue;
                    continue;
                }
                countStore.add(r);
                nuevos++;
            }
            for(const r of paquete.codigosPendientes??[]) {
                if(!r||r.clave!==k||Number(r.secuencia)!==Number(s.secuencia)||String(r.modo)!==String(s.modo)||
                    typeof r.idOperacion!=='string'||!/^[0-9a-f-]{36}$/i.test(r.idOperacion)||
                    !['pendiente','error','incierto','conflicto','sincronizado'].includes(r.estado)||
                    typeof r.codigoBarras!=='string'||!r.codigoBarras.trim()||r.codigoBarras.length>25||/[\x00-\x1f\x7f%]/.test(r.codigoBarras)||
                    !s.articulos.some(a=>String(a.codigo).trim().toUpperCase()===r.codigoArticulo))
                    throw new Error('El respaldo contiene códigos de barras incorrectos.');
                const claveCodigo=[s.usuario,s.cia,s.sucursal,r.codigoBarras].map(x=>String(x).trim().toUpperCase()).join('|');
                const existente=await request(codigoStore.index('por_codigo').get(claveCodigo));
                if(existente){if(existente.codigoArticulo!==r.codigoArticulo)throw new Error('Conflicto de código local en el respaldo.');continue;}
                codigoStore.add({...r,codigoBarras:r.codigoBarras.trim().toUpperCase(),claveCodigo,estado:'pendiente'});
                nuevosCodigos++;
            }
            await done;
        } catch(e) {
            try { tx.abort(); } catch { }
            await done.catch(()=>{});
            throw e;
        }
        return {clave:k,nuevos,nuevosCodigos};
    }
    async function aplicarResultado(paquete) {
        if (!paquete || paquete.tipo !== 'resultado-sincronizacion-tomafisica' ||
            paquete.version !== 1 || !Array.isArray(paquete.resultados) ||
            typeof paquete.clave !== 'string')
            throw new Error('El archivo no es un resultado de sincronización válido.');
        const k = clave(paquete);
        if (k !== paquete.clave) throw new Error('El resultado tiene datos de toma inconsistentes.');
        const db = await abrir();
        const preparacion = await obtenerPreparacion(k);
        if (!preparacion) throw new Error('La toma de este resultado no está preparada en esta computadora.');
        const tx = db.transaction('conteos', 'readwrite');
        const done = terminado(tx);
        const store = tx.objectStore('conteos');
        let actualizados = 0;
        const ids = new Set();
        try {
            for (const item of paquete.resultados) {
                const id = String(item.idOperacion || '');
                if (ids.has(id) || !['sincronizado','conflicto','error','incierto'].includes(item.estado))
                    throw new Error('El resultado contiene operaciones repetidas o estados inválidos.');
                ids.add(id);
                const local = await request(store.get(id));
                if (!local || local.clave !== k)
                    throw new Error('El resultado contiene una operación inexistente en esta toma.');
                if (local.estado === 'sincronizado') continue;
                if (local.estado === 'conflicto' && item.estado !== 'conflicto') continue;
                local.estado = item.estado;
                local.ultimoError = String(item.mensaje || '').slice(0, 500);
                if (item.estado === 'sincronizado') local.sincronizadoEn = new Date().toISOString();
                store.put(local);
                actualizados++;
            }
            await done;
        } catch(e) {
            try { tx.abort(); } catch { }
            await done.catch(() => {});
            throw e;
        }
        return actualizados;
    }
    async function listarCodigosPendientes(k) {
        const db=await abrir();
        return request(db.transaction('codigosPendientes','readonly').objectStore('codigosPendientes').index('por_preparacion').getAll(k));
    }
    async function guardarCodigoPendiente(k,articulo,barras) {
        const prep=await obtenerPreparacion(k);
        if(!prep) throw new Error('Seleccione una toma preparada.');
        articulo=String(articulo).trim().toUpperCase(); barras=String(barras).trim().toUpperCase();
        if(!articulo||!barras||barras.length>25||!prep.articulos.some(x=>String(x.codigo).trim().toUpperCase()===articulo))
            throw new Error('Artículo o código de barras inválido.');
        const db=await abrir(), tx=db.transaction('codigosPendientes','readwrite'), done=terminado(tx);
        const store=tx.objectStore('codigosPendientes');
        const claveCodigo=[prep.usuario,prep.cia,prep.sucursal,barras].map(x=>String(x).trim().toUpperCase()).join('|');
        try {
            const anterior=await request(store.index('por_codigo').get(claveCodigo));
            if(anterior && anterior.codigoArticulo!==articulo) throw new Error('El código ya está asociado localmente a otro artículo.');
            if(anterior) {await done; return anterior;}
            const fila={idOperacion:nuevoId(),clave:k,claveCodigo,secuencia:prep.secuencia,modo:String(prep.modo),
                codigoArticulo:articulo,codigoBarras:barras,estado:'pendiente',guardadoEn:new Date().toISOString()};
            store.add(fila);await done;return fila;
        }catch(e){try{tx.abort()}catch{} await done.catch(()=>{});throw e;}
    }
    async function eliminarCodigoPendiente(id) {
        const db=await abrir(),tx=db.transaction('codigosPendientes','readwrite'),done=terminado(tx),store=tx.objectStore('codigosPendientes');
        try {
            const fila=await request(store.get(id));
            if(!fila||fila.estado==='sincronizado')throw new Error('No se puede quitar un código confirmado.');
            store.delete(id);await done;
        }catch(e){try{tx.abort()}catch{}await done.catch(()=>{});throw e;}
    }
    async function estadoCodigoPendiente(id,estado,mensaje) {
        const db=await abrir(),tx=db.transaction('codigosPendientes','readwrite'),done=terminado(tx),store=tx.objectStore('codigosPendientes');
        const fila=await request(store.get(id));
        if(fila){fila.estado=estado;fila.ultimoError=String(mensaje||'').slice(0,500);store.put(fila);}
        await done;
    }
    async function listarCodigosIdentidad(prep) {
        const db=await abrir(), filas=await request(db.transaction('codigosPendientes','readonly').objectStore('codigosPendientes').getAll());
        const prefijo=[prep.usuario,prep.cia,prep.sucursal].map(x=>String(x).trim().toUpperCase()).join('|')+'|';
        return filas.filter(x=>x.claveCodigo.startsWith(prefijo));
    }
    window.TomaOfflineDB = {
        listarCodigosPendientes, guardarCodigoPendiente, eliminarCodigoPendiente, estadoCodigoPendiente, listarCodigosIdentidad,
        abrir, clave, guardarPreparacion, comprobarNuevaDescarga, listarPreparaciones, obtenerPreparacion,
        listarConteos, guardarConteo, guardarCorreccion, guardarReconteo, marcarParaEnvio, puedeEnviarConteo, tomarParaEnvio, actualizarEstado, eliminarConteo, restaurarRespaldo, aplicarResultado
    };
})();