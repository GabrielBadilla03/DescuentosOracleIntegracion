using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);
// Sólo se expone en esta computadora. No abrir puertos públicos ni conectarse a Oracle.
builder.WebHost.UseUrls("http://127.0.0.1:5080");

var app = builder.Build();
app.UseStaticFiles();
app.MapGet("/", () => Results.Redirect("/offline/conteos.html"));
app.MapGet("/health", () => Results.Ok(new { ok = true, modo = "local" }));
app.Lifetime.ApplicationStarted.Register(() =>
{
    try
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("http://localhost:5080/offline/conteos.html") { UseShellExecute = true });
    }
    catch { /* Puede abrirse manualmente en el navegador. */ }
});
app.Run();
