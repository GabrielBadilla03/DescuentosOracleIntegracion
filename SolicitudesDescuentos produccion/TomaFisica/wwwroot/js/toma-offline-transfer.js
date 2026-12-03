/* Puente por archivos JSON para la aplicación local localhost.
   Las operaciones se validan de nuevo en Oracle; jamás se sobrescriben conteos existentes. */
(() => {
    'use strict';
    const botonPreparar = document.getElementById('btnPrepararOffline');
    const select = document.getElementById('selectToma');
    if (!botonPreparar || !select) return;
    const raiz = new URL(select.dataset.baseUrl || '../', location.href);
    // La aplicación puede publicarse bajo /TOMAFIS/, no asumir raíz del host.
    const endpoint = nombre => new URL('ConteoTomaFisica/' + nombre, raiz).toString();
    const contenedor = botonPreparar.parentElement;
    const descargar = document.createElement('button');
    descargar.type = 'button';
    descargar.className = 'btn btn-sm btn-outline-primary';
    descargar.textContent = 'Descargar para app local';
    const subir = document.createElement('button');
    subir.type = 'button';
    subir.className = 'btn btn-sm btn-outline-success';
    subir.textContent = 'Sincronizar archivo local';
    const archivo = document.createElement('input');
    archivo.type = 'file';
    archivo.accept = '.json,application/json';
    archivo.hidden = true;
    const aviso = document.createElement('div');
    aviso.setAttribute('role', 'status');
    aviso.className = 'small w-100';
    contenedor.append(descargar, subir, archivo, aviso);
    if (!window.isSecureContext) {
        botonPreparar.hidden = true;
        const enlace = document.getElementById('enlaceOffline');
        if (enlace) enlace.hidden = true;
    }

    function descargarJson(datos, nombre) {
        const url = URL.createObjectURL(new Blob([JSON.stringify(datos, null, 2)], {type:'application/json'}));
        const a = document.createElement('a');
        a.href = url;
        a.download = nombre;
        document.body.append(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 5000);
    }
    const normal = x => String(x ?? '').trim().toUpperCase();
    function texto(t, error = false) {
        aviso.textContent = t;
        aviso.className = 'small w-100 ' + (error ? 'text-danger' : 'text-success');
    }
    async function leerRespuesta(resp) {
        const d = await resp.json().catch(() => null);
        if (resp.redirected || !d || d.ok !== true)
            throw new Error(d?.mensaje || 'La sesión expiró o el servidor no respondió correctamente.');
        return d;
    }
    async function preparar() {
        const modo = document.querySelector('[data-modo].activo')?.dataset.modo;
        const secuencia = Number(select.value || document.getElementById('inputConsecutivoToma')?.value);
        if (!secuencia || !['1','2','3'].includes(modo)) throw new Error('Seleccione una toma y etapa válidas.');
        texto('Consultando Oracle para preparar la toma...');
        const url = new URL(endpoint('OfflinePreparar'));
        url.searchParams.set('secuencia', String(secuencia));
        url.searchParams.set('modo', modo);
        const datos = await leerRespuesta(await fetch(url, {credentials:'same-origin',cache:'no-store'}));
        descargarJson({version:1, preparacion:datos, conteos:[]},
            'tomafisica-' + secuencia + '-conteo-' + modo + '-preparacion.json');
        texto('Preparación descargada. Abra la app local en localhost e importe el archivo JSON.');
    }
    descargar.addEventListener('click', async () => {
        descargar.disabled = true;
        try { await preparar(); } catch(e) { texto(e.message, true); }
        finally { descargar.disabled = false; }
    });
    subir.addEventListener('click', () => archivo.click());
    archivo.addEventListener('change', async () => {
        const f = archivo.files?.[0];
        archivo.value = '';
        if (!f) return;
        subir.disabled = true;
        try {
            if (f.size > 100 * 1024 * 1024) throw new Error('El archivo supera 100 MB.');
            const respaldo = JSON.parse(await f.text());
            const p = respaldo.preparacion;
            if (respaldo.version !== 1 || !p || p.version !== 1 || !p.usuario || !p.cia ||
                !p.sucursal || !Number.isInteger(Number(p.secuencia)) ||
                !['1','2','3'].includes(String(p.modo)) || !Array.isArray(respaldo.conteos))
                throw new Error('Archivo de respaldo incompatible.');
            const clave = [p.usuario,p.cia,p.sucursal,p.secuencia,p.modo].map(normal).join('|');
            const identity = await leerRespuesta(await fetch(endpoint('OfflineIdentidad'), {
                credentials:'same-origin',cache:'no-store'
            }));
            if (!identity.token || normal(identity.usuario) !== normal(p.usuario) ||
                normal(identity.cia) !== normal(p.cia) ||
                normal(identity.sucursal) !== normal(p.sucursal))
                throw new Error('El usuario, compañía o sucursal de la sesión difiere de la preparación. No se envió nada.');

            const pendientes = respaldo.conteos.filter(x => ['pendiente','error','incierto'].includes(x.estado));
            const ids = new Set();
            const filas = new Set();
            for (const x of respaldo.conteos) {
                const id = String(x.idOperacion || '');
                const key = normal(x.claveFila);
                if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(id) ||
                    x.clave !== clave || x.claveFila !== [clave, normal(x.localiza), normal(x.codigoArticulo)].join('|') ||
                    String(x.secuencia) !== String(p.secuencia) || String(x.modo) !== String(p.modo) ||
                    !['pendiente','error','incierto','conflicto','sincronizado'].includes(x.estado) ||
                    ids.has(id) || filas.has(key))
                    throw new Error('El archivo tiene operaciones duplicadas o no corresponde a la toma.');
                ids.add(id);
                filas.add(key);
            }
            if (!pendientes.length) throw new Error('No existen conteos pendientes para sincronizar.');
            if (!confirm('¿Enviar ' + pendientes.length + ' conteos al servidor Oracle? Los existentes no se sobrescribirán.'))
                return;
            const resultados = [];
            let interrumpido = false;
            for (let i=0; i<pendientes.length; i++) {
                const x = pendientes[i];
                texto('Sincronizando ' + (i+1) + ' de ' + pendientes.length + '...');
                let resp, data;
                try {
                    resp = await fetch(endpoint('OfflineSincronizar'), {
                        method:'POST', credentials:'same-origin',cache:'no-store',
                        headers:{'Content-Type':'application/json','Accept':'application/json',
                            'RequestVerificationToken':identity.token},
                        body:JSON.stringify({
                            idOperacion:x.idOperacion,secuencia:x.secuencia,modo:x.modo,
                            localiza:x.localiza,codigoArticulo:x.codigoArticulo,
                            cantidad:x.cantidad,origen:x.origen,batch:x.batch
                        })
                    });
                    data = await resp.json().catch(() => null);
                } catch {
                    resultados.push({idOperacion:x.idOperacion,estado:'incierto',
                        mensaje:'Se interrumpió la conexión; reintentar con el mismo ID.'});
                    interrumpido = true;
                    break;
                }
                let estado;
                if (resp.ok && data?.ok === true) estado='sincronizado';
                else if (resp.status === 409 || resp.status === 404) estado='conflicto';
                else if (resp.status === 400) estado='error';
                else { estado='incierto'; interrumpido=true; }
                resultados.push({idOperacion:x.idOperacion,estado,
                    mensaje:data?.mensaje || ('HTTP ' + resp.status)});
                if (interrumpido) break;
            }
            descargarJson({
                tipo:'resultado-sincronizacion-tomafisica',version:1,clave,
                usuario:p.usuario,cia:p.cia,sucursal:p.sucursal,
                secuencia:p.secuencia,modo:p.modo,resultados
            },'tomafisica-' + p.secuencia + '-conteo-' + p.modo + '-resultado.json');
            texto('Resultado descargado: ' + resultados.length + ' de ' + pendientes.length +
                '. Importe este resultado en la app local.' +
                (interrumpido ? ' Envío interrumpido: los restantes siguen pendientes.' : ''));
        } catch(e) { texto('Sincronización no completada: ' + e.message, true); }
        finally { subir.disabled = false; }
    });
})();
