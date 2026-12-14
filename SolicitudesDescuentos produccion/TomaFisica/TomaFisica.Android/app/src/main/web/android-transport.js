/* Adaptador exclusivo del APK. Los GET se interceptan como recursos locales;
   los POST viajan por el puente nativo, sin CORS ni servidor localhost. */
(() => {
    'use strict';
    if (location.origin !== 'https://appassets.androidplatform.net' || !window.TomaAndroid)
        throw new Error('El transporte Android no está disponible.');
    const originalFetch = window.fetch.bind(window);
    let secuencia = 0;
    const pendientes = new Map();
    window.TomaAndroidRespuesta = (id, status, cuerpo) => {
        const p = pendientes.get(id);
        if (!p) return;
        pendientes.delete(id);
        clearTimeout(p.timeout);
        if (p.tipo === 'archivo') {
            if (status === 200) p.resolve();
            else p.reject(new Error(cuerpo || 'No se pudo guardar el respaldo.'));
        } else if (p.tipo === 'escaneo') {
            if (status === 200) p.resolve(cuerpo);
            else if (status === 400 && !cuerpo) p.resolve(null); // cancelado por el usuario
            else p.reject(new Error(cuerpo || 'No se pudo escanear.'));
        } else {
            p.resolve(new Response(cuerpo, {status, headers:{'Content-Type':'application/json'}}));
        }
    };
    function solicitar(tipo, ejecutar) {
        return new Promise((resolve,reject) => {
            const id=String(++secuencia);
            // Los documentos SAF pueden permanecer abiertos hasta que el usuario decida.
            const timeout=tipo!=='api'?null:setTimeout(()=>{
                pendientes.delete(id);
                reject(new Error('Sin confirmación del servidor. Conserve la operación y reintente.'));
            },180000);
            pendientes.set(id,{tipo,resolve,reject,timeout});
            try { ejecutar(id); }
            catch(e) { clearTimeout(timeout); pendientes.delete(id); reject(e); }
        });
    }
    window.fetch = (input, options={}) => {
        const url=new URL(typeof input==='string'?input:input.url||String(input),location.href);
        const method=String(options.method||'GET').toUpperCase();
        if(url.origin!==location.origin||!url.pathname.startsWith('/api/')||method!=='POST')
            return originalFetch(input,options);
        const path=url.pathname.substring(5);
        return solicitar('api',id=>window.TomaAndroid.post(id,path,String(options.body||'')));
    };
    window.TomaAndroidGuardar=(nombre,json)=>solicitar('archivo',id=>window.TomaAndroid.guardar(id,nombre,json));
    window.TomaAndroidEscanear=campo=>solicitar('escaneo',id=>window.TomaAndroid.escanear(id,campo));
})();
