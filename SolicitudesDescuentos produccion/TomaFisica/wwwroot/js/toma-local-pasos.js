/* Navegación por pasos para handheld. No altera validaciones ni almacenamiento. */
(async () => {
'use strict';
const $ = id => document.getElementById(id);
const DB = window.TomaOfflineDB;
const titulos = {acceso:'1 · Iniciar sesión', tomas:'2 · Seleccionar toma', captura:'3 · Conteo', consulta:'4 · Consultar', sync:'5 · Sincronizar'};
let actual = 'acceso';
let sesion = false;
let rutaPendiente = null;
let preparada = false;
function activar(nombre) {
    if (!(nombre in titulos)) return;
    if (!preparada && ['captura','consulta','sync'].includes(nombre)) {
        nombre = sesion ? 'tomas' : 'acceso';
    }
    if (nombre === 'tomas' && !sesion && !preparada) nombre='acceso';
    if(nombre==='captura'&&document.documentElement.classList.contains('reconteo-ciego'))nombre='consulta';
    actual=nombre;
    // Los pasos de conteo/consulta usan el ancho y la retícula del reporte web,
    // mientras que acceso y descarga conservan las pantallas compactas.
    document.querySelector('.handheld-main')?.classList.toggle(
        'conteo-activo', nombre==='captura' || nombre==='consulta');
    if (nombre==='acceso') {
        // Con sesión caducada o no iniciada siempre presentar acceso de verdad.
        $('formLoginIis').hidden = false;
        $('usuarioIis').focus({preventScroll:true});
    }
    document.querySelectorAll('[data-paso]').forEach(x=>{x.hidden=x.dataset.paso!==nombre;});
    $('tituloPaso').textContent=titulos[nombre];
    const menu=$('navegacionInferior');
    menu.hidden = !preparada || nombre==='acceso';
    menu.querySelectorAll('[data-ir]').forEach(x=>{
        const selected = x.dataset.ir === nombre;
        x.classList.toggle('activo',selected);
        x.setAttribute('aria-current',selected?'page':'false');
    });
    // Reiniciar el desplazamiento antes de enfocar, no después. El campo
    // activo de Android ajustará la posición cuando aparezca el teclado.
    window.scrollTo({top:0,behavior:'instant'});
    if (nombre==='captura') {
        $('tabCapturar').click();
        if (preparada) ($('localiza').value?$('codigo'):$('localiza')).focus({preventScroll:true});
    }
    if (nombre==='consulta') $('tabConsultar').click();
}
async function detectarPreparaciones() {
    let usuario='';try{usuario=localStorage.getItem('toma-identidad-activa')||'';}catch{}
    const rows=(await DB.listarPreparaciones()).filter(x=>!usuario||String(x.usuario).trim().toUpperCase()===usuario);
    preparada=rows.length>0;
    $('continuarOffline').hidden=!preparada;
    $('abrirTomaLocal').disabled=!preparada;
    return preparada;
}
document.addEventListener('tomafisica:sesion',async()=>{
    sesion=true;
    await detectarPreparaciones();
    activar(rutaPendiente || 'tomas');
    rutaPendiente=null;
});
document.addEventListener('tomafisica:sesion-cerrada',()=>{
    sesion=false;
    rutaPendiente=null;
    activar('acceso');
});
document.addEventListener('tomafisica:sesion-recuperada',async()=>{
    sesion=true;
    await detectarPreparaciones();
    if (!preparada) activar('tomas');
});
document.addEventListener('tomafisica:preparada',async ev=>{
    preparada=await detectarPreparaciones();
    if(!ev.detail?.permanecer) activar(ev.detail?.reconteoCiego?'consulta':'captura');
});
document.addEventListener('tomafisica:sync-fin',()=>{activar('sync');});
$('continuarOffline').addEventListener('click',()=>activar('captura'));
$('irLoginTomas').addEventListener('click',()=>activar('acceso'));
$('abrirTomaLocal').addEventListener('click',async()=>{
    if(await detectarPreparaciones()) activar('captura');
});
$('cambiarToma').addEventListener('click',()=>activar('tomas'));
$('btnCapturaWeb').addEventListener('click',()=>activar('captura'));
$('btnConsultaWeb').addEventListener('click',()=>activar('consulta'));
$('btnCapturaDesdeConsulta').addEventListener('click',()=>activar('captura'));
$('btnTomaDesdeConsulta').addEventListener('click',()=>activar('tomas'));
$('irLoginSync').addEventListener('click',()=>{
    rutaPendiente='sync';
    activar('acceso');
});
document.querySelectorAll('[data-ir]').forEach(b=>b.addEventListener('click',()=>activar(b.dataset.ir)));
$('tabCapturar').addEventListener('click',()=>{if(actual==='consulta')activar('captura');});
$('tabConsultar').addEventListener('click',()=>{if(actual==='captura')activar('consulta');});
try {
    await DB.abrir();
    preparada=await detectarPreparaciones();
    const response=await fetch('/api/estado',{cache:'no-store'});
    const info=await response.json();
    sesion=Boolean(info.ok&&info.usuario);
    // Al abrir el ejecutable siempre mostrar login si no existe sesión remota.
    // Los conteos locales se abren sin conexión con «Continuar con toma descargada».
    activar(sesion?'tomas':'acceso');
} catch {
    activar('acceso');
}
})();
