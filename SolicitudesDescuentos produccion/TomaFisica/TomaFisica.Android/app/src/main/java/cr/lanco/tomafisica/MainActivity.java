package cr.lanco.tomafisica;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.view.WindowInsets;
import android.webkit.*;
import android.widget.FrameLayout;
import androidx.webkit.WebViewAssetLoader;
import org.json.JSONObject;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** WebView restringida a recursos empaquetados; los datos locales sobreviven a reinicios. */
public final class MainActivity extends Activity {
    private static final String HOST = "appassets.androidplatform.net";
    private static final String INICIO = "https://" + HOST + "/assets/offline/conteos.html";
    private static final int ABRIR = 100, GUARDAR = 101, ESCANEAR = 102;
    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private RemoteToma remote;
    private WebView web;
    private ValueCallback<Uri[]> elegirArchivo;
    private String guardarId, guardarContenido, escanearId;

    private static boolean origenLocal(Uri uri) {
        return uri != null && "https".equals(uri.getScheme()) && HOST.equals(uri.getHost()) &&
                (uri.getPort() == -1 || uri.getPort() == 443);
    }

    @Override public void onCreate(Bundle saved) {
        super.onCreate(saved);
        remote = new RemoteToma();
        web = new WebView(this);
        FrameLayout root = new FrameLayout(this);
        root.addView(web, new FrameLayout.LayoutParams(-1,-1));
        if (android.os.Build.VERSION.SDK_INT >= 35) {
            root.setOnApplyWindowInsetsListener((v,insets) -> {
                android.graphics.Insets edges = insets.getInsets(WindowInsets.Type.systemBars() |
                        WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                v.setPadding(edges.left,edges.top,edges.right,edges.bottom);
                return insets;
            });
        }
        setContentView(root);
        WebSettings config = web.getSettings();
        config.setJavaScriptEnabled(true);
        config.setDomStorageEnabled(true);
        config.setAllowFileAccess(false);
        config.setAllowContentAccess(true); // únicamente selección de respaldos por SAF
        config.setAllowFileAccessFromFileURLs(false);
        config.setAllowUniversalAccessFromFileURLs(false);
        config.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        config.setSupportMultipleWindows(false);
        config.setJavaScriptCanOpenWindowsAutomatically(false);
        config.setSaveFormData(false);
        CookieManager.getInstance().setAcceptThirdPartyCookies(web, false);
        WebView.setWebContentsDebuggingEnabled(false);
        final WebViewAssetLoader loader = new WebViewAssetLoader.Builder()
                .addPathHandler("/assets/", new WebViewAssetLoader.AssetsPathHandler(this)).build();
        web.setWebViewClient(new WebViewClient() {
            @Override public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest req) {
                return !INICIO.equals(req.getUrl().toString());
            }
            @Override public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest req) {
                Uri uri = req.getUrl();
                if (origenLocal(uri) && "GET".equals(req.getMethod())) {
                    String path = uri.getPath();
                    if (path != null && path.startsWith("/api/")) return remote.get(uri);
                    if (path != null && path.startsWith("/assets/")) {
                        WebResourceResponse r = loader.shouldInterceptRequest(uri);
                        if (r != null) return r;
                    }
                }
                // Nunca cargar HTML, scripts ni sitios externos dentro de la WebView.
                return RemoteToma.respuesta(RemoteToma.error(404, "Recurso no disponible."));
            }
        });
        web.setWebChromeClient(new WebChromeClient() {
            @Override public boolean onJsAlert(WebView view, String url, String message, JsResult result) {
                if (!origenLocal(Uri.parse(url))) { result.cancel(); return true; }
                return super.onJsAlert(view,url,message,result);
            }
            @Override public boolean onShowFileChooser(WebView view, ValueCallback<Uri[]> callback,
                                                       FileChooserParams params) {
                if (elegirArchivo != null) elegirArchivo.onReceiveValue(null);
                elegirArchivo = callback;
                Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
                i.addCategory(Intent.CATEGORY_OPENABLE);
                i.setType("application/json");
                // Algunos administradores de archivos asignan MIME genérico a JSON.
                i.putExtra(Intent.EXTRA_MIME_TYPES, new String[]{"application/json","text/plain","application/octet-stream"});
                try { startActivityForResult(i, ABRIR); }
                catch (Exception e) { elegirArchivo = null; callback.onReceiveValue(null); }
                return true;
            }
        });
        web.addJavascriptInterface(new Puente(), "TomaAndroid");
        web.loadUrl(INICIO);
    }

    private void responder(String id, int status, String cuerpo) {
        runOnUiThread(() -> {
            if (web == null || isFinishing() || isDestroyed()) return;
            web.evaluateJavascript("window.TomaAndroidRespuesta(" + JSONObject.quote(id) + "," +
                    status + "," + JSONObject.quote(cuerpo) + ")", null);
        });
    }

    private final class Puente {
        @JavascriptInterface public void post(String id, String ruta, String body) {
            if (id == null || !id.matches("[0-9]{1,16}") ||
                    ruta == null || body == null || body.length() > 100000) return;
            executor.execute(() -> {
                RemoteToma.Reply r = remote.post(ruta,body);
                responder(id,r.status,r.body);
            });
        }

        @JavascriptInterface public void escanear(String id, String campo) {
            if (id == null || !id.matches("[0-9]{1,16}")) return;
            final String titulo;
            if ("localiza".equals(campo) || "consultaLocaliza".equals(campo)) titulo="Escanear localización";
            else if ("codigo".equals(campo) || "consultaCodigo".equals(campo)) titulo="Escanear artículo";
            else if ("batch".equals(campo)) titulo="Escanear batch";
            else { responder(id,400,"Campo de escaneo inválido."); return; }
            runOnUiThread(() -> {
                if (escanearId != null) { responder(id,409,"Ya hay un escaneo en curso."); return; }
                if (isFinishing() || isDestroyed()) return;
                escanearId=id;
                Intent i=new Intent(MainActivity.this,ScannerActivity.class);
                i.putExtra(ScannerActivity.EXTRA_TITULO,titulo);
                try { startActivityForResult(i,ESCANEAR); }
                catch (Exception e) { escanearId=null; responder(id,500,"No se pudo abrir la cámara."); }
            });
        }

        @JavascriptInterface public void guardar(String id, String nombre, String json) {
            if (id == null || !id.matches("[0-9]{1,16}")) return;
            if (nombre == null || !nombre.matches("toma-[0-9]+-conteo-[123]-(respaldo|para-sincronizar)\\.json") ||
                    json == null || json.length() > 100 * 1024 * 1024) {
                responder(id,400,"Nombre o tamaño de respaldo inválido."); return;
            }
            runOnUiThread(() -> {
                if (guardarId != null) { responder(id,409,"Ya hay un respaldo en curso."); return; }
                guardarId=id; guardarContenido=json;
                Intent i = new Intent(Intent.ACTION_CREATE_DOCUMENT);
                i.addCategory(Intent.CATEGORY_OPENABLE);
                i.setType("application/json");
                i.putExtra(Intent.EXTRA_TITLE,nombre);
                try { startActivityForResult(i,GUARDAR); }
                catch (Exception e) {
                    guardarId=null; guardarContenido=null;
                    responder(id,500,"No hay un gestor de archivos disponible.");
                }
            });
        }
    }

    @Override protected void onActivityResult(int req, int result, Intent data) {
        super.onActivityResult(req,result,data);
        Uri uri = result == RESULT_OK && data != null ? data.getData() : null;
        if (req == ESCANEAR) {
            String id=escanearId; escanearId=null;
            if (id == null) return;
            String valor=data==null?null:data.getStringExtra(ScannerActivity.EXTRA_CODIGO);
            String error=data==null?null:data.getStringExtra(ScannerActivity.EXTRA_ERROR);
            if (result == RESULT_OK && valor != null && !valor.isEmpty())
                responder(id,200,valor);
            else responder(id,400,error==null?"":error);
            return;
        }
        if (req == ABRIR) {
            ValueCallback<Uri[]> cb=elegirArchivo; elegirArchivo=null;
            if (cb != null) cb.onReceiveValue(uri != null && "content".equals(uri.getScheme()) ?
                    new Uri[]{uri} : null);
        } else if (req == GUARDAR && guardarId != null) {
            String id=guardarId, contenido=guardarContenido;
            guardarId=null; guardarContenido=null;
            if (uri == null || !"content".equals(uri.getScheme())) {
                responder(id,400,"Guardado cancelado."); return;
            }
            executor.execute(() -> {
                try (OutputStream out=getContentResolver().openOutputStream(uri,"wt")) {
                    if (out == null) throw new java.io.IOException("No se pudo abrir el documento");
                    out.write(contenido.getBytes(StandardCharsets.UTF_8));
                    out.flush();
                } catch (Exception e) {
                    responder(id,500,"No se pudo escribir el respaldo."); return;
                }
                responder(id,200,"");
            });
        }
    }

    @Override public void onBackPressed() {
        // No reiniciar la WebView ni perder el estado por el botón físico.
        // La navegación interna está en la barra inferior de Toma Física.
        new android.app.AlertDialog.Builder(this).setMessage("¿Salir de Toma Física? Los conteos guardados se conservan.")
                .setNegativeButton("Cancelar",null).setPositiveButton("Salir",(d,w)->finish()).show();
    }

    @Override protected void onDestroy() {
        if (elegirArchivo != null) elegirArchivo.onReceiveValue(null);
        elegirArchivo=null;
        guardarId=null; guardarContenido=null; escanearId=null;
        executor.shutdown();
        if (web != null) {
            web.removeJavascriptInterface("TomaAndroid");
            web.destroy(); web=null;
        }
        super.onDestroy();
    }
}
