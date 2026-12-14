package cr.lanco.tomafisica;

import android.Manifest;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.media.Image;
import android.os.Build;
import android.os.Bundle;
import android.util.Size;
import android.view.Gravity;
import android.view.WindowInsets;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import androidx.activity.ComponentActivity;
import androidx.annotation.OptIn;
import androidx.camera.core.Camera;
import androidx.camera.core.CameraSelector;
import androidx.camera.core.ExperimentalGetImage;
import androidx.camera.core.ImageAnalysis;
import androidx.camera.core.ImageProxy;
import androidx.camera.core.Preview;
import androidx.camera.lifecycle.ProcessCameraProvider;
import androidx.camera.view.PreviewView;
import androidx.core.content.ContextCompat;

import com.google.common.util.concurrent.ListenableFuture;
import com.google.mlkit.vision.barcode.BarcodeScanner;
import com.google.mlkit.vision.barcode.BarcodeScanning;
import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.common.InputImage;

import java.util.LinkedHashSet;
import java.util.Set;
import java.util.concurrent.Executor;

/** Escaneo local: nunca guarda imágenes ni envía fotogramas al servidor. */
public final class ScannerActivity extends ComponentActivity {
    static final String EXTRA_TITULO = "titulo";
    static final String EXTRA_CODIGO = "codigo";
    static final String EXTRA_ERROR = "error";
    private static final int PERMISO_CAMARA = 201;
    private PreviewView visor;
    private TextView estado;
    private Button linterna;
    private ProcessCameraProvider proveedor;
    private Preview preview;
    private ImageAnalysis analisis;
    private Camera camera;
    private BarcodeScanner scanner;
    private Executor main;
    // El estado y las devoluciones de ML Kit se manejan en el hilo principal.
    private boolean enCurso, terminado, destruido, activo, iniciando, luz;
    private String candidato;
    private int coincidencias;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        main = ContextCompat.getMainExecutor(this);
        setResult(RESULT_CANCELED);

        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        layout.setBackgroundColor(Color.rgb(24,24,24));
        if (Build.VERSION.SDK_INT >= 35) {
            layout.setOnApplyWindowInsetsListener((v,insets) -> {
                android.graphics.Insets b = insets.getInsets(WindowInsets.Type.systemBars() |
                        WindowInsets.Type.displayCutout());
                v.setPadding(b.left,b.top,b.right,b.bottom);
                return insets;
            });
        }

        TextView titulo = texto(getIntent().getStringExtra(EXTRA_TITULO), 21);
        titulo.setPadding(dp(12),dp(14),dp(12),dp(10));
        layout.addView(titulo, new LinearLayout.LayoutParams(-1,-2));
        visor = new PreviewView(this);
        visor.setImplementationMode(PreviewView.ImplementationMode.COMPATIBLE);
        // FIT_CENTER evita reconocer un código que haya quedado fuera del visor.
        visor.setScaleType(PreviewView.ScaleType.FIT_CENTER);
        layout.addView(visor, new LinearLayout.LayoutParams(-1,0,1));
        estado = texto("Coloque un solo código de barras dentro del visor.",16);
        estado.setPadding(dp(12),dp(8),dp(12),dp(8));
        layout.addView(estado, new LinearLayout.LayoutParams(-1,-2));
        LinearLayout botones = new LinearLayout(this);
        botones.setPadding(dp(8),0,dp(8),dp(8));
        Button cancelar = new Button(this);
        cancelar.setText("Cancelar");
        cancelar.setOnClickListener(v -> finish());
        botones.addView(cancelar,new LinearLayout.LayoutParams(0,-2,1));
        linterna = new Button(this);
        linterna.setText("Linterna");
        linterna.setEnabled(false);
        linterna.setOnClickListener(v -> alternarLinterna());
        botones.addView(linterna,new LinearLayout.LayoutParams(0,-2,1));
        layout.addView(botones,new LinearLayout.LayoutParams(-1,-2));
        setContentView(layout);

        if (!getPackageManager().hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)) {
            fallar("Este dispositivo no dispone de cámara. Puede digitar o usar el lector físico.");
        } else if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA)
                != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, PERMISO_CAMARA);
        } else iniciarCamara();
    }

    private int dp(int n) { return Math.round(n * getResources().getDisplayMetrics().density); }
    private TextView texto(String valor,int sp) {
        TextView t = new TextView(this);
        t.setText(valor == null ? "Escanear código" : valor);
        t.setTextColor(Color.WHITE);
        t.setTextSize(sp);
        t.setGravity(Gravity.CENTER);
        return t;
    }

    @Override public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(requestCode,permissions,results);
        if (requestCode != PERMISO_CAMARA) return;
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) iniciarCamara();
        else fallar("Permiso de cámara denegado. Habilítelo en Ajustes de Android o digite el código.");
    }

    private void iniciarCamara() {
        if (iniciando || terminado || destruido) return;
        iniciando = true;
        estado.setText("Abriendo cámara...");
        // Cliente ML Kit empaquetado (no usa el modelo descargable de Play Services).
        scanner = BarcodeScanning.getClient();
        ListenableFuture<ProcessCameraProvider> future = ProcessCameraProvider.getInstance(this);
        future.addListener(() -> {
            if (destruido || terminado || isFinishing()) return;
            try {
                proveedor = future.get();
                CameraSelector selector = CameraSelector.DEFAULT_BACK_CAMERA;
                if (!proveedor.hasCamera(selector)) selector = CameraSelector.DEFAULT_FRONT_CAMERA;
                if (!proveedor.hasCamera(selector)) {
                    fallar("No se encontró una cámara compatible."); return;
                }
                preview = new Preview.Builder().build();
                preview.setSurfaceProvider(visor.getSurfaceProvider());
                analisis = new ImageAnalysis.Builder()
                        .setTargetResolution(new Size(1280,720))
                        .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                        .build();
                analisis.setAnalyzer(main, this::analizar);
                camera = proveedor.bindToLifecycle(this, selector, preview, analisis);
                linterna.setEnabled(camera.getCameraInfo().hasFlashUnit());
                estado.setText("Coloque un solo código de barras dentro del visor.");
            } catch (Exception e) {
                fallar("No fue posible iniciar la cámara. Puede usar el teclado o el lector físico.");
            }
        },main);
    }

    private void alternarLinterna() {
        if (camera == null || !camera.getCameraInfo().hasFlashUnit() || terminado) return;
        final boolean nuevo = !luz;
        linterna.setEnabled(false);
        ListenableFuture<Void> cambio = camera.getCameraControl().enableTorch(nuevo);
        cambio.addListener(() -> {
            if (destruido || terminado || isFinishing()) return;
            try {
                cambio.get(); luz=nuevo;
                linterna.setText(luz?"Apagar linterna":"Linterna");
            } catch (Exception e) { estado.setText("No se pudo cambiar la linterna."); }
            finally { linterna.setEnabled(true); }
        },main);
    }

    @OptIn(markerClass = ExperimentalGetImage.class)
    private void analizar(ImageProxy frame) {
        if (!activo || terminado || destruido || enCurso || scanner == null) {
            frame.close(); return;
        }
        Image image = frame.getImage();
        if (image == null) { frame.close(); return; }
        enCurso = true;
        try {
            InputImage input = InputImage.fromMediaImage(image,frame.getImageInfo().getRotationDegrees());
            scanner.process(input).addOnCompleteListener(main, task -> {
                String lectura = null;
                try {
                    if (!activo || terminado || destruido || isFinishing()) return;
                    if (!task.isSuccessful()) {
                        candidato=null; coincidencias=0;
                        estado.setText("No se pudo leer. Acerque el código o mejore la iluminación.");
                        return;
                    }
                    Set<String> valores = new LinkedHashSet<>();
                    for (Barcode b : task.getResult()) {
                        String raw = b.getRawValue();
                        if (raw != null && !raw.trim().isEmpty()) valores.add(raw);
                    }
                    if (valores.size() != 1) {
                        candidato=null; coincidencias=0;
                        estado.setText(valores.size()>1 ?
                                "Hay varios códigos. Encuadre únicamente el que desea leer." :
                                "Coloque un solo código de barras dentro del visor.");
                        return;
                    }
                    String raw = valores.iterator().next();
                    // Evitar duplicados y lecturas fugaces: dos imágenes consecutivas.
                    coincidencias = raw.equals(candidato) ? coincidencias+1 : 1;
                    candidato=raw;
                    if (coincidencias>=2) lectura=raw;
                } finally {
                    // ImageProxy es propiedad de CameraX: cerrar siempre, no cerrar media.Image.
                    frame.close();
                    enCurso=false;
                    if (destruido) cerrarScanner();
                }
                if (lectura != null && activo && !terminado && !destruido) {
                    if (lectura.length()>100 || lectura.matches("(?s).*[\\x00-\\x1F\\x7F].*")) {
                        candidato=null; coincidencias=0;
                        estado.setText("Código demasiado largo o con caracteres de control. Escanee otro.");
                        return;
                    }
                    terminado=true;
                    if (analisis != null) analisis.clearAnalyzer();
                    Intent data = new Intent().putExtra(EXTRA_CODIGO,lectura);
                    setResult(RESULT_OK,data);
                    finish();
                }
            });
        } catch (RuntimeException e) {
            frame.close(); enCurso=false;
            candidato=null; coincidencias=0;
            estado.setText("No se pudo procesar la imagen. Inténtelo nuevamente.");
        }
    }

    private void fallar(String mensaje) {
        if (terminado || destruido) return;
        terminado=true;
        setResult(RESULT_CANCELED,new Intent().putExtra(EXTRA_ERROR,mensaje));
        finish();
    }

    @Override protected void onResume() {
        super.onResume();
        activo=true; candidato=null; coincidencias=0;
    }
    @Override protected void onPause() {
        activo=false; candidato=null; coincidencias=0;
        super.onPause();
    }
    private void cerrarScanner() {
        if (scanner != null) { scanner.close(); scanner=null; }
    }
    @Override protected void onDestroy() {
        destruido=true; activo=false;
        if (analisis != null) analisis.clearAnalyzer();
        if (proveedor != null && preview != null && analisis != null)
            proveedor.unbind(preview,analisis);
        if (!enCurso) cerrarScanner();
        super.onDestroy();
    }
}
