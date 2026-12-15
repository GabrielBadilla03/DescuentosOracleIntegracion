using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using TomaFisica.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using TomaFisica.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews();

// Seguridad e inventario comparten la base y el esquema TOMAFIS.
var conexionTomafis = builder.Configuration.GetConnectionString("TOMAFIS");
if (string.IsNullOrWhiteSpace(conexionTomafis))
    throw new InvalidOperationException("Debe configurar ConnectionStrings:TOMAFIS.");

builder.Services.AddDbContext<SeguridadDbContext>(options =>
{
    options.UseOracle(conexionTomafis, oracleOptions =>
    {
        oracleOptions.UseOracleSQLCompatibility("11");
    });
});

builder.Services.AddDbContext<TomaFisDbContext>(options =>
{
    options.UseOracle(conexionTomafis, oracleOptions =>
    {
        oracleOptions.UseOracleSQLCompatibility("11");
    });
});

builder.Services
    .AddAuthentication(
        CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";

        options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        options.SlidingExpiration = true;

        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

        // Revalidar permisos contra Oracle incluso para cookies anteriores a un cambio de grupo.
        options.Events.OnValidatePrincipal = async context =>
        {
            var principal = context.Principal;
            var usuario = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var cia = principal?.FindFirst("CodCia")?.Value;
            var sucursal = principal?.FindFirst("CodSucursal")?.Value;
            var db = context.HttpContext.RequestServices.GetRequiredService<SeguridadDbContext>();
            var grupos = await PermisosTomaFisica.GruposVigentesAsync(db, usuario, cia, sucursal,
                context.HttpContext.RequestAborted);
            if (grupos.Count == 0 || principal?.Identity is not ClaimsIdentity identity)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }
            var anteriores = identity.FindAll(PermisosTomaFisica.ClaimGrupo).Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
            if (!anteriores.SetEquals(grupos))
            {
                foreach (var claim in identity.FindAll(PermisosTomaFisica.ClaimGrupo).ToList())
                    identity.RemoveClaim(claim);
                foreach (var grupo in grupos)
                    identity.AddClaim(new Claim(PermisosTomaFisica.ClaimGrupo, grupo));
                context.ReplacePrincipal(principal);
                context.ShouldRenew = true;
            }
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (context.Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return context.Response.WriteAsJsonAsync(new { ok = false, mensaje = "No tiene permiso para esta opción." });
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization(options =>
{
    var acceso = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireClaim(PermisosTomaFisica.ClaimGrupo, PermisosTomaFisica.Admin, PermisosTomaFisica.Empleado)
        .Build();
    options.DefaultPolicy = acceso;
    options.FallbackPolicy = acceso;
    options.AddPolicy(PermisosTomaFisica.SoloAdmin, policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim(PermisosTomaFisica.ClaimGrupo, PermisosTomaFisica.Admin));
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}");

app.Run();
