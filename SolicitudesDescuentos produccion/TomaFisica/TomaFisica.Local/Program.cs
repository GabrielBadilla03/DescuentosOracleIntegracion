using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5080");
builder.Services.AddSingleton<RemoteTomaService>();
var app = builder.Build();

// Solo navegadores originados en la propia app pueden realizar POST.
// El servidor localhost nunca recibe ni almacena conexiones/credenciales Oracle.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") &&
        context.Request.Method is "POST")
    {
        var origin = context.Request.Headers.Origin.ToString();
        if ((origin.Length > 0 &&
             !string.Equals(origin, "http://localhost:5080", StringComparison.OrdinalIgnoreCase)) ||
            context.Request.Headers["X-Toma-Local"].ToString() != "1")
        {
            context.Response.StatusCode = 403;
            return;
        }
    }
    await next();
});
app.UseStaticFiles();
app.MapGet("/", () => Results.Redirect("/offline/conteos.html"));
app.MapGet("/health", () => Results.Ok(new { ok = true, modo = "local", backend = "IIS TOMAFIS (sin Oracle local)" }));
app.MapGet("/api/estado", (RemoteTomaService service) =>
    Results.Ok(new { ok = service.Conectado, usuario = service.Usuario, servidor = service.Servidor }));
app.MapPost("/api/login", async (RemoteTomaService service, LoginData body, CancellationToken ct) =>
{
    try { return await service.LoginAsync(body.Usuario, body.Password, ct); }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
    { return Results.Problem("No se pudo contactar TOMAFIS en IIS: " + ex.Message, statusCode: 502); }
});
app.MapPost("/api/salir", (RemoteTomaService service) => { service.Salir(); return Results.Ok(new { ok = true }); });
app.MapGet("/api/tomas", async (RemoteTomaService service, string modo, CancellationToken ct) =>
    await service.PasarAsync("ConteoTomaFisica/ListarTomas?modo=" + Uri.EscapeDataString(modo), ct));
app.MapGet("/api/preparar", async (RemoteTomaService service, int secuencia, string modo, CancellationToken ct) =>
    await service.PasarAsync("ConteoTomaFisica/OfflinePreparar?secuencia=" + secuencia +
        "&modo=" + Uri.EscapeDataString(modo), ct));
app.MapPost("/api/sincronizar", async (RemoteTomaService service, JsonElement movimiento, CancellationToken ct) =>
    await service.SincronizarAsync(movimiento, ct));
app.Lifetime.ApplicationStarted.Register(() =>
{
    try
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("http://localhost:5080/offline/conteos.html") { UseShellExecute = true });
    }
    catch { }
});
app.Run();

public sealed record LoginData(string? Usuario, string? Password);

// Proxy servidor-a-servidor: la app local solo habla HTTP(S) con IIS.
// La sesión de TOMAFIS y su token antifalsificación se conservan en RAM.
public sealed class RemoteTomaService : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Uri _backend;
    private HttpClient? _cliente;
    private string? _token;
    private string? _usuario;
    private string? _cia;
    private string? _sucursal;
    public string Servidor => _backend.ToString();
    public bool Conectado => _cliente != null && !string.IsNullOrEmpty(_token);
    public string? Usuario => _usuario;

    public RemoteTomaService(IConfiguration config)
    {
        var address = config["TomaFisica:ServidorWeb"] ?? "http://190.61.84.124:84/TOMAFIS/";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) ||
            url.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("TomaFisica:ServidorWeb debe ser una URL HTTP(S) válida.");
        _backend = new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
    }
    private HttpClient NuevoCliente()
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler) { BaseAddress = _backend, Timeout = TimeSpan.FromSeconds(100) };
    }
    private static string? TokenFormulario(string html)
    {
        var tag = Regex.Match(html, @"<input\b[^>]*\bname\s*=\s*[""']__RequestVerificationToken[""'][^>]*>", RegexOptions.IgnoreCase);
        var match = Regex.Match(tag.Value, @"\bvalue\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }
    private void Limpiar()
    {
        _cliente?.Dispose(); _cliente = null; _token = null;
        _usuario = null; _cia = null; _sucursal = null;
    }
    public void Salir() { _gate.Wait(); try { Limpiar(); } finally { _gate.Release(); } }

    public async Task<IResult> LoginAsync(string? user, string? pass, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pass))
            return Results.BadRequest(new { ok = false, mensaje = "Ingrese usuario y contraseña." });
        await _gate.WaitAsync(ct);
        try
        {
            Limpiar();
            var client = NuevoCliente();
            using var pagina = await client.GetAsync("Account/Login", ct);
            if (!pagina.IsSuccessStatusCode)
                return Results.Json(new { ok = false, mensaje = "No se pudo acceder a Account/Login en IIS." }, statusCode: 502);
            var anti = TokenFormulario(await pagina.Content.ReadAsStringAsync(ct));
            if (anti is null)
                return Results.Json(new { ok = false, mensaje = "No se encontró el token del formulario remoto." }, statusCode: 502);
            using var formulario = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["CodUsuario"] = user.Trim(), ["Password"] = pass,
                ["__RequestVerificationToken"] = anti
            });
            using var login = await client.PostAsync("Account/Login", formulario, ct);
            // El login válido redirige a TomaFisica/Menu; un login incorrecto devuelve el formulario 200.
            if (login.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.SeeOther) ||
                !((login.Headers.Location?.ToString() ?? "").Contains("TomaFisica", StringComparison.OrdinalIgnoreCase)))
                return Results.Json(new { ok = false, mensaje = "Usuario o contraseña inválidos en TomaFisica del servidor." }, statusCode: 401);
            using var identidad = await client.GetAsync("ConteoTomaFisica/OfflineIdentidad", ct);
            if (!identidad.IsSuccessStatusCode)
                return Results.Json(new { ok = false, mensaje = "La sesión de IIS no autorizó el acceso a los conteos." }, statusCode: 401);
            var json = await identidad.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                return Results.Unauthorized();
            var root = doc.RootElement;
            _usuario = root.GetProperty("usuario").GetString();
            _cia = root.GetProperty("cia").GetString();
            _sucursal = root.GetProperty("sucursal").GetString();
            _token = root.GetProperty("token").GetString();
            // HttpClient no es thread-safe respecto a cookies mutables en paralelo:
            // el gate serializa todas las llamadas al proxy.
            _cliente = NuevoClienteTransferido(client);
            return Results.Ok(new { ok = true, usuario = _usuario, cia = _cia, sucursal = _sucursal });
        }
        catch (JsonException)
        {
            Limpiar();
            return Results.Json(new { ok = false, mensaje = "Respuesta inesperada del servidor IIS." }, statusCode: 502);
        }
        finally { _gate.Release(); }
    }

    private static HttpClient NuevoClienteTransferido(HttpClient client) => client;

    public async Task<IResult> PasarAsync(string path, CancellationToken ct)
    {
        if (!Conectado) return Results.Unauthorized();
        await _gate.WaitAsync(ct);
        try
        {
            if (_cliente is null) return Results.Unauthorized();
            using var response = await _cliente.GetAsync(path, ct);
            return await RespuestaAsync(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Results.Json(new { ok = false, mensaje = "No se pudo conectar al servidor IIS: " + ex.Message }, statusCode: 502);
        }
        finally { _gate.Release(); }
    }
    public async Task<IResult> SincronizarAsync(JsonElement dato, CancellationToken ct)
    {
        if (!Conectado) return Results.Unauthorized();
        await _gate.WaitAsync(ct);
        try
        {
            if (_cliente is null || _token is null) return Results.Unauthorized();
            // Comprobar la identidad antes de aceptar una operación de otro usuario.
            using var identidad = await _cliente.GetAsync("ConteoTomaFisica/OfflineIdentidad", ct);
            if (!identidad.IsSuccessStatusCode) return Results.Unauthorized();
            using var identity = JsonDocument.Parse(await identidad.Content.ReadAsStringAsync(ct));
            var root = identity.RootElement;
            if (!root.GetProperty("ok").GetBoolean() ||
                root.GetProperty("usuario").GetString() != _usuario ||
                root.GetProperty("cia").GetString() != _cia ||
                root.GetProperty("sucursal").GetString() != _sucursal)
                return Results.Unauthorized();
            _token = root.GetProperty("token").GetString();
            using var payload = new StringContent(dato.GetRawText(), System.Text.Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, "ConteoTomaFisica/OfflineSincronizar") { Content = payload };
            request.Headers.Add("RequestVerificationToken", _token);
            using var response = await _cliente.SendAsync(request, ct);
            return await RespuestaAsync(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Results.Json(new { ok = false, mensaje = "No se confirmó en Oracle; conserve el ID y reintente: " + ex.Message }, statusCode: 502);
        }
        finally { _gate.Release(); }
    }
    private static async Task<IResult> RespuestaAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if ((int)response.StatusCode is >= 300 and < 400)
            return Results.Json(new { ok = false, mensaje = "Sesión en IIS expirada. Vuelva a iniciar sesión." }, statusCode: 401);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (body.TrimStart().StartsWith("<", StringComparison.Ordinal))
            return Results.Json(new { ok = false, mensaje = "IIS devolvió HTML en lugar de JSON. Compruebe login y URL." }, statusCode: 502);
        return Results.Content(body, "application/json", statusCode: (int)response.StatusCode);
    }
    public void Dispose() { Limpiar(); _gate.Dispose(); }
}
