// Ejecutar desde TomaFisica: node --test tests/cantidades.test.cjs
// Ejecuta la misma función usada en la captura web y en Windows/Android.
const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');
const {test}=require('node:test');

function cargarCalculo(archivo,fin){
    const fuente=readFileSync(join(__dirname,'..',archivo),'utf8');
    const inicio=fuente.indexOf('    const cantidadValida =');
    const final=fuente.indexOf(fin,inicio);
    assert.ok(inicio>=0&&final>inicio,'No se encontró el cálculo de cantidades');
    return vm.runInNewContext(fuente.slice(inicio,final)+'\ncalcularCantidadTotal;');
}
for(const [nombre,archivo,fin] of [
    ['Web','Views/ConteoTomaFisica/Index.cshtml','    function actualizarCantidadTotal'],
    ['Windows y Android','wwwroot/js/toma-offline-ui.js','    // Las operaciones antiguas']
]){
    const calcular=cargarCalculo(archivo,fin);
    test(nombre+': cajas, sueltas, cero y decimales',()=>{
        assert.equal(calcular('3','5',12),'41');
        assert.equal(calcular('3','',12),'36');
        assert.equal(calcular('','5',null),'5');
        assert.equal(calcular('0','0',null),'0');
        assert.equal(calcular('1,5','0,25','2,5'),'4');
        assert.equal(calcular('0.3333','0.0001','0.3333'),'0.1112');
        assert.equal(calcular('0.0001','0','0.5'),'0.0001');
        assert.equal(calcular('','9999999999.9999',0),'9999999999.9999');
    });
    test(nombre+': rechaza vacíos, negativos, precisión y desbordamientos',()=>{
        for(const args of [['','',12],['-1','2',12],['1','-2',12],['1.00001','0',12],
            ['1','0',null],['1','0',0],['9999999999','1',2],['9999999999','1',1]]){
            assert.throws(()=>calcular(...args));
        }
    });
}
