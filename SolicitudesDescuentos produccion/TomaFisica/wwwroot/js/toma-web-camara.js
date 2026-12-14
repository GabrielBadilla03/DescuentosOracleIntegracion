/* Cámara exclusivamente web. Los fotogramas se decodifican localmente, sin subir imágenes. */
(() => {
    'use strict';
    let sesion=null;
    const detener=stream=>stream?.getTracks().forEach(t=>t.stop());

    function errorCamara(e) {
        switch(e?.name) {
            case 'NotAllowedError': case 'SecurityError':
                return 'Permiso de cámara denegado. Permita el acceso en los ajustes del navegador.';
            case 'NotFoundError': case 'DevicesNotFoundError':
                return 'No se encontró una cámara en este dispositivo.';
            case 'NotReadableError': case 'TrackStartError':
                return 'No se pudo abrir la cámara. Cierre otras aplicaciones que la estén utilizando.';
            default: return 'No se pudo iniciar la cámara. Intente nuevamente o digite el código.';
        }
    }

    function escanear(titulo) {
        if (sesion) return Promise.reject(new Error('Ya hay un escaneo en curso.'));
        if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia)
            return Promise.reject(new Error('El navegador requiere HTTPS válido para utilizar la cámara.'));
        const Reader=window.ZXingBrowser?.BrowserMultiFormatReader;
        if (typeof Reader!=='function')
            return Promise.reject(new Error('No está disponible ZXing. Revise que wwwroot/lib/zxing/umd/zxing-browser.min.js esté publicado.'));
        const dialog=document.createElement('dialog');
        if (typeof dialog.showModal!=='function')
            return Promise.reject(new Error('Actualice Chrome, Edge o Safari para utilizar la cámara.'));
        dialog.className='toma-camara-dialog';
        dialog.setAttribute('aria-label',titulo);
        const encabezado=document.createElement('h2');
        encabezado.className='h5'; encabezado.textContent=titulo;
        const video=document.createElement('video');
        video.autoplay=true; video.muted=true; video.playsInline=true;
        video.setAttribute('playsinline','');
        const estado=document.createElement('p');
        estado.className='small mb-1 mt-2'; estado.setAttribute('role','status');
        estado.textContent='Solicitando permiso de cámara...';
        const acciones=document.createElement('div'); acciones.className='toma-camara-acciones';
        const cancelar=document.createElement('button');
        cancelar.type='button'; cancelar.className='btn btn-light'; cancelar.textContent='Cancelar';
        const luz=document.createElement('button');
        luz.type='button'; luz.className='btn btn-outline-light'; luz.textContent='Linterna'; luz.hidden=true;
        acciones.append(cancelar,luz); dialog.append(encabezado,video,estado,acciones);
        const canvas=document.createElement('canvas');
        const ctx=canvas.getContext('2d',{willReadFrequently:true});
        if (!ctx) return Promise.reject(new Error('El navegador no admite el reconocimiento de imágenes.'));
        const lector=new Reader();

        return new Promise((resolve,reject)=>{
            let stream=null, timer=null, cerrada=false, encendida=false;
            let candidato=null, repeticiones=0;
            function finalizar(valor,error) {
                if (cerrada) return;
                cerrada=true; clearTimeout(timer);
                detener(stream);
                video.pause(); video.srcObject=null;
                window.removeEventListener('pagehide',ocultar);
                document.removeEventListener('visibilitychange',visibilidad);
                if (dialog.open) dialog.close();
                dialog.remove(); canvas.width=0; canvas.height=0;
                sesion=null;
                if (error) reject(new Error(error)); else resolve(valor);
            }
            const ocultar=()=>finalizar(null);
            const visibilidad=()=>{if(document.hidden) finalizar(null);};
            sesion={cancelar:ocultar};
            cancelar.addEventListener('click',ocultar);
            dialog.addEventListener('cancel',e=>{e.preventDefault(); ocultar();});
            dialog.addEventListener('close',ocultar);
            window.addEventListener('pagehide',ocultar);
            document.addEventListener('visibilitychange',visibilidad);
            luz.addEventListener('click',async ()=>{
                const track=stream?.getVideoTracks()[0];
                if (!track || cerrada) return;
                luz.disabled=true;
                try {
                    await track.applyConstraints({advanced:[{torch:!encendida}]});
                    if(cerrada) return;
                    encendida=!encendida; luz.textContent=encendida?'Apagar linterna':'Linterna';
                } catch {if(!cerrada) estado.textContent='La linterna no está disponible.';}
                finally {luz.disabled=false;}
            });
            function leer() {
                if (cerrada) return;
                if (video.readyState>=2 && video.videoWidth>0 && video.videoHeight>0) {
                    const escala=Math.min(1,1280/Math.max(video.videoWidth,video.videoHeight));
                    const ancho=Math.max(1,Math.round(video.videoWidth*escala));
                    const alto=Math.max(1,Math.round(video.videoHeight*escala));
                    if(canvas.width!==ancho||canvas.height!==alto) {canvas.width=ancho;canvas.height=alto;}
                    try {
                        ctx.drawImage(video,0,0,ancho,alto);
                        const valor=lector.decodeFromCanvas(canvas)?.getText();
                        if(typeof valor==='string' && valor.trim()) {
                            repeticiones=valor===candidato?repeticiones+1:1; candidato=valor;
                            if(repeticiones>=2) {
                                if(valor.length<=100 && !/[\x00-\x1f\x7f]/.test(valor)) {finalizar(valor); return;}
                                estado.textContent='Código demasiado largo o con caracteres inválidos.';
                                candidato=null; repeticiones=0;
                            }
                        } else {candidato=null;repeticiones=0;}
                    } catch(e) {
                        candidato=null; repeticiones=0;
                        // ZXing lanza NotFound/Checksum/Format mientras no reconoce una imagen.
                        estado.textContent='Encuadre un solo código y mantenga el celular quieto.';
                    }
                }
                if(!cerrada) timer=setTimeout(leer,180);
            }
            async function iniciar() {
                try {
                    document.body.append(dialog); dialog.showModal();
                    const recibido=await navigator.mediaDevices.getUserMedia({
                        audio:false,video:{facingMode:{ideal:'environment'},width:{ideal:1280},height:{ideal:720}}
                    });
                    // Una autorización tardía nunca deja la cámara encendida después de cancelar.
                    if(cerrada) {detener(recibido);return;}
                    stream=recibido; video.srcObject=stream;
                    await video.play();
                    if(cerrada) return;
                    const track=stream.getVideoTracks()[0];
                    if(!track) {finalizar(null,'No se encontró una cámara compatible.');return;}
                    luz.hidden=track.getCapabilities?.().torch!==true;
                    track.addEventListener('ended',()=>finalizar(null,'La cámara se desconectó.'),{once:true});
                    estado.textContent='Encuadre un solo código de barras o QR.';
                    leer();
                } catch(e) {if(!cerrada) finalizar(null,errorCamara(e));}
            }
            void iniciar();
        });
    }
    window.TomaWebCamara=Object.freeze({escanear});
})();
