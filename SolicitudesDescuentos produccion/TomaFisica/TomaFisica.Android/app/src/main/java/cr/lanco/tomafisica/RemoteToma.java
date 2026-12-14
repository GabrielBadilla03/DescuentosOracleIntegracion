package cr.lanco.tomafisica;

import android.net.Uri;
import android.text.Html;
import android.webkit.WebResourceResponse;
import org.json.JSONObject;
import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Cliente IIS nativo. No guarda contraseñas ni abre conexiones Oracle. */
final class RemoteToma {
    private final URL base;
    private final CookieManager cookies = new CookieManager(null, CookiePolicy.ACCEPT_ORIGINAL_SERVER);
    private String usuario, cia, sucursal;
    private static final String JSON = "application/json";

    RemoteToma() {
        try { base = new URL(BuildConfig.SERVIDOR_WEB); }
        catch (MalformedURLException e) { throw new IllegalStateException("Servidor IIS inválido", e); }
    }

    static final class Reply {
        final int status;
        final String body;
        Reply(int status, String body) { this.status = status; this.body = body; }
    }

    static Reply error(int status, String mensaje) {
        JSONObject j = new JSONObject();
        try { j.put("ok", false); j.put("mensaje", mensaje); }
        catch (Exception ignored) {}
        return new Reply(status, j.toString());
    }

    private Reply estado() throws Exception {
        JSONObject j = new JSONObject();
        j.put("ok", usuario != null);
        j.put("usuario", usuario == null ? JSONObject.NULL : usuario);
        j.put("cia", cia == null ? JSONObject.NULL : cia);
        j.put("sucursal", sucursal == null ? JSONObject.NULL : sucursal);
        return new Reply(200, j.toString());
    }

    private void limpiar() {
        cookies.getCookieStore().removeAll();
        usuario = cia = sucursal = null;
    }

    private HttpURLConnection enviar(String ruta, String metodo, String body,
                                       String contentType, String token) throws Exception {
        URL url = new URL(base, ruta);
        // Las rutas son constantes de esta clase, nunca una URL de JavaScript.
        if (!url.getHost().equalsIgnoreCase(base.getHost()) ||
                !url.getProtocol().equals(base.getProtocol()) ||
                url.getPort() != base.getPort())
            throw new IOException("Destino no permitido");
        HttpURLConnection c = (HttpURLConnection) url.openConnection();
        try {
            c.setInstanceFollowRedirects(false);
            c.setConnectTimeout(15000);
            c.setReadTimeout(100000);
            c.setUseCaches(false);
            c.setRequestMethod(metodo);
            c.setRequestProperty("Accept", JSON + ", text/html");
            c.setRequestProperty("Accept-Encoding", "identity");
            c.setRequestProperty("Cache-Control", "no-store");
            for (Map.Entry<String, List<String>> h : cookies.get(url.toURI(), Collections.emptyMap()).entrySet()) {
                for (String v : h.getValue()) c.addRequestProperty(h.getKey(), v);
            }
            if (token != null) c.setRequestProperty("RequestVerificationToken", token);
            if (body != null) {
                byte[] bytes = body.getBytes(StandardCharsets.UTF_8);
                c.setDoOutput(true);
                c.setRequestProperty("Content-Type", contentType);
                c.setFixedLengthStreamingMode(bytes.length);
                try (OutputStream out = c.getOutputStream()) { out.write(bytes); }
            }
            c.getResponseCode();
            cookies.put(url.toURI(), c.getHeaderFields());
            return c;
        } catch (Exception e) { c.disconnect(); throw e; }
    }

    private static boolean esJson(HttpURLConnection c) {
        String ct = c.getContentType();
        return ct != null && (ct.toLowerCase(Locale.ROOT).contains("application/json") ||
            ct.toLowerCase(Locale.ROOT).contains("+json"));
    }

    private static InputStream cuerpo(HttpURLConnection c) throws IOException {
        InputStream in = c.getResponseCode() >= 400 ? c.getErrorStream() : c.getInputStream();
        return in == null ? new ByteArrayInputStream(new byte[0]) : in;
    }

    private static String leerPequeno(HttpURLConnection c) throws IOException {
        try (InputStream in = cuerpo(c); ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            byte[] buf = new byte[8192];
            int n;
            while ((n = in.read(buf)) != -1) {
                if (out.size() + n > 4 * 1024 * 1024) throw new IOException("Respuesta de control demasiado grande");
                out.write(buf, 0, n);
            }
            return new String(out.toByteArray(), StandardCharsets.UTF_8);
        } finally { c.disconnect(); }
    }

    private static String encode(String value) throws UnsupportedEncodingException {
        return URLEncoder.encode(value, "UTF-8");
    }

    private static String tokenFormulario(String html) {
        Matcher tags = Pattern.compile("<input\\b[^>]*>", Pattern.CASE_INSENSITIVE).matcher(html);
        Pattern nombre = Pattern.compile("\\bname\\s*=\\s*(['\"])__RequestVerificationToken\\1", Pattern.CASE_INSENSITIVE);
        Pattern valor = Pattern.compile("\\bvalue\\s*=\\s*(['\"])(.*?)\\1", Pattern.CASE_INSENSITIVE);
        while (tags.find()) {
            String tag = tags.group();
            if (!nombre.matcher(tag).find()) continue;
            Matcher m = valor.matcher(tag);
            if (m.find()) return Html.fromHtml(m.group(2), Html.FROM_HTML_MODE_LEGACY).toString();
        }
        return null;
    }

    private JSONObject identidad() throws Exception {
        HttpURLConnection c = enviar("ConteoTomaFisica/OfflineIdentidad", "GET", null, null, null);
        if (c.getResponseCode() != 200 || !esJson(c)) { c.disconnect(); return null; }
        JSONObject j = new JSONObject(leerPequeno(c));
        return j.optBoolean("ok") ? j : null;
    }

    private Reply login(JSONObject datos) throws Exception {
        String user = datos.optString("usuario", "").trim();
        String pass = datos.optString("password", "");
        limpiar();
        if (user.isEmpty() || pass.isEmpty()) return error(400, "Ingrese usuario y contraseña.");
        HttpURLConnection page = enviar("Account/Login", "GET", null, null, null);
        if (page.getResponseCode() != 200) { page.disconnect(); return error(502, "No se pudo abrir el acceso de IIS."); }
        String token = tokenFormulario(leerPequeno(page));
        if (token == null) return error(502, "No se encontró el token del formulario de IIS.");
        String form = "CodUsuario=" + encode(user) + "&Password=" + encode(pass) +
                "&__RequestVerificationToken=" + encode(token);
        HttpURLConnection login = enviar("Account/Login", "POST", form,
                "application/x-www-form-urlencoded; charset=UTF-8", null);
        int status = login.getResponseCode();
        login.disconnect();
        if (status != 302 && status != 303) {
            limpiar();
            return error(401, "Usuario o contraseña inválidos, o acceso no autorizado en IIS.");
        }
        JSONObject j = identidad();
        if (j == null || j.optString("usuario").isEmpty() || j.optString("cia").isEmpty() ||
                j.optString("sucursal").isEmpty() || j.optString("token").isEmpty()) {
            limpiar();
            return error(401, "IIS no autorizó los conteos.");
        }
        usuario = j.getString("usuario");
        cia = j.getString("cia");
        sucursal = j.getString("sucursal");
        return estado();
    }

    synchronized Reply post(String ruta, String body) {
        try {
            switch (ruta) {
                case "login": return login(new JSONObject(body));
                case "salir": limpiar(); return new Reply(200, "{\"ok\":true}");
                case "sincronizar":
                    if (usuario == null) return error(401, "Inicie sesión nuevamente.");
                    JSONObject j = identidad();
                    if (j == null || !usuario.equals(j.optString("usuario")) ||
                            !cia.equals(j.optString("cia")) || !sucursal.equals(j.optString("sucursal")) ||
                            j.optString("token").isEmpty()) {
                        limpiar(); return error(401, "La sesión de IIS cambió. Inicie sesión nuevamente.");
                    }
                    // El payload y su UUID se transmiten exactamente como los generó IndexedDB.
                    HttpURLConnection c = enviar("ConteoTomaFisica/OfflineSincronizar", "POST",
                            body, JSON + "; charset=UTF-8", j.getString("token"));
                    int status = c.getResponseCode();
                    if (status >= 300 && status < 400 || status == 401 || status == 403) {
                        c.disconnect(); limpiar(); return error(401, "Sesión de IIS expirada.");
                    }
                    if (!esJson(c)) { c.disconnect(); return error(502, "IIS no devolvió JSON. El conteo no está confirmado."); }
                    return new Reply(status, leerPequeno(c));
                default: return error(404, "Operación no disponible.");
            }
        } catch (Exception e) {
            if ("login".equals(ruta)) limpiar();
            return error(502, "No se pudo comunicar con IIS. Los conteos locales se conservan.");
        }
    }

    private static String razon(int status) {
        switch (status) {
            case 200: return "OK";
            case 400: return "Bad Request";
            case 401: return "Unauthorized";
            case 403: return "Forbidden";
            case 404: return "Not Found";
            case 409: return "Conflict";
            case 500: return "Internal Server Error";
            case 503: return "Service Unavailable";
            default: return "HTTP response";
        }
    }

    static WebResourceResponse respuesta(Reply r) {
        return new WebResourceResponse(JSON, "UTF-8", r.status, razon(r.status),
                Collections.singletonMap("Cache-Control", "no-store"),
                new ByteArrayInputStream(r.body.getBytes(StandardCharsets.UTF_8)));
    }

    synchronized WebResourceResponse get(Uri uri) {
        try {
            String path = uri.getPath();
            if ("/api/estado".equals(path)) return respuesta(estado());
            if (usuario == null) return respuesta(error(401, "Inicie sesión con IIS."));
            String modo = uri.getQueryParameter("modo");
            if (!Arrays.asList("1", "2", "3").contains(modo))
                return respuesta(error(400, "Etapa inválida."));
            String ruta;
            if ("/api/tomas".equals(path)) {
                ruta = "ConteoTomaFisica/ListarTomas?modo=" + modo;
            } else if ("/api/preparar".equals(path)) {
                int secuencia;
                try { secuencia = Integer.parseInt(uri.getQueryParameter("secuencia")); }
                catch (Exception e) { return respuesta(error(400, "Consecutivo inválido.")); }
                if (secuencia <= 0) return respuesta(error(400, "Consecutivo inválido."));
                ruta = "ConteoTomaFisica/OfflinePreparar?secuencia=" + secuencia + "&modo=" + modo;
            } else {
                return respuesta(error(404, "Operación no disponible."));
            }
            final HttpURLConnection c = enviar(ruta, "GET", null, null, null);
            int status = c.getResponseCode();
            if (status >= 300 && status < 400 || status == 401 || status == 403) {
                c.disconnect(); limpiar(); return respuesta(error(401, "Sesión de IIS expirada."));
            }
            if (!esJson(c)) { c.disconnect(); return respuesta(error(502, "IIS no devolvió los datos esperados.")); }
            // Preparaciones grandes se entregan por stream a WebView, no por evaluateJavascript.
            InputStream in;
            try { in = cuerpo(c); }
            catch (IOException e) { c.disconnect(); throw e; }
            return new WebResourceResponse(JSON, "UTF-8", status, razon(status),
                    Collections.singletonMap("Cache-Control", "no-store"),
                    new FilterInputStream(in) {
                        @Override public void close() throws IOException {
                            try { super.close(); } finally { c.disconnect(); }
                        }
                    });
        } catch (Exception e) {
            return respuesta(error(502, "No se pudo descargar desde IIS. Verifique la conexión."));
        }
    }
}
