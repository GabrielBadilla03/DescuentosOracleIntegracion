using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TomaFisica.Data;
using TomaFisica.Models;
using TomaFisica.ModelsSeguridad;
using TomaFisica.Security;

namespace TomaFisica.Controllers;

[Authorize(Policy = PermisosTomaFisica.SoloAdmin)]
public sealed class MantenimientoUsuariosController : Controller
{
    private readonly SeguridadDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<MantenimientoUsuariosController> _logger;

    public MantenimientoUsuariosController(SeguridadDbContext db, IConfiguration config,
        ILogger<MantenimientoUsuariosController> logger)
    {
        _db = db; _config = config; _logger = logger;
    }

    private static string N(string? v) => PermisosTomaFisica.Normalizar(v);
    private string Cia => N(_config["TomaFisica:COD_CIA"]);
    private string Sucursal => N(_config["TomaFisica:COD_SUCURSAL"]);
    private string Actor => N(User.FindFirst(ClaimTypes.NameIdentifier)?.Value);

    private IQueryable<SEG_USUARIO> UsuariosAmbito() => _db.SEG_USUARIOs.Where(x =>
        x.COD_CIA != null && x.COD_CIA.Trim().ToUpper() == Cia &&
        x.SUCURSAL != null && x.SUCURSAL.Trim().ToUpper() == Sucursal);

    [HttpGet]
    public async Task<IActionResult> Index(string? buscar, string? editar, CancellationToken ct)
    {
        var filtro = N(buscar);
        var consulta = UsuariosAmbito().AsNoTracking();
        if (filtro.Length > 0)
            consulta = consulta.Where(x => x.COD_USUARIO.ToUpper().Contains(filtro) ||
                x.DES_USUARIO.ToUpper().Contains(filtro));
        var usuarios = await consulta.OrderBy(x => x.COD_USUARIO)
            .Select(x => new { x.COD_USUARIO, x.DES_USUARIO }).ToListAsync(ct);
        var grupos = await _db.SEG_GRPUSUARIOs.AsNoTracking()
            .Select(x => new { x.COD_USUARIO, x.COD_GRUPO }).ToListAsync(ct);
        var porUsuario = grupos.GroupBy(x => N(x.COD_USUARIO)).ToDictionary(g => g.Key,
            g => string.Join(", ", g.Select(x => N(x.COD_GRUPO)).Distinct().OrderBy(x => x)));
        var vm = new MantenimientoUsuariosViewModel { Buscar = buscar?.Trim() ?? "", UsuarioActual = Actor };
        vm.Usuarios = usuarios.Select(x => new MantenimientoUsuariosViewModel.FilaUsuario(
            x.COD_USUARIO.Trim(), x.DES_USUARIO?.Trim() ?? "",
            porUsuario.TryGetValue(N(x.COD_USUARIO), out var g) ? g : "")).ToList();
        var key = N(editar);
        if (key.Length > 0)
        {
            var encontrados = await UsuariosAmbito().AsNoTracking().Where(x => x.COD_USUARIO.Trim().ToUpper() == key)
                .Select(x => new { x.COD_USUARIO, x.DES_USUARIO }).Take(2).ToListAsync(ct);
            if (encontrados.Count != 1) return NotFound();
            vm.Editando = true;
            vm.Codigo = encontrados[0].COD_USUARIO.Trim();
            vm.Descripcion = encontrados[0].DES_USUARIO?.Trim() ?? "";
            var asignados = grupos.Where(x => N(x.COD_USUARIO) == key).Select(x => N(x.COD_GRUPO)).ToList();
            vm.Grupo = asignados.Contains(PermisosTomaFisica.Admin) ? PermisosTomaFisica.Admin : PermisosTomaFisica.Empleado;
        }
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Guardar(string? codigo, string? descripcion, string? password,
        string? grupo, bool editando, CancellationToken ct)
    {
        var key = N(codigo);
        var nombre = descripcion?.Trim() ?? "";
        var clave = N(password); // Mantener compatibilidad con la autenticación existente.
        var rol = N(grupo);
        IActionResult Error(string mensaje)
        {
            TempData["ErrorUsuario"] = mensaje;
            return RedirectToAction(nameof(Index), new { editar = editando ? key : null });
        }
        if (key.Length == 0 || key.Length > 30 || nombre.Length == 0 || nombre.Length > 30 ||
            key.Any(char.IsControl) || nombre.Any(char.IsControl))
            return Error("Código y descripción son obligatorios (máximo 30 caracteres).");
        if ((!editando && clave.Length == 0) || clave.Length > 30 || clave.Any(char.IsControl))
            return Error("Indique una contraseña válida de hasta 30 caracteres.");
        if (rol is not (PermisosTomaFisica.Admin or PermisosTomaFisica.Empleado))
            return Error("Seleccione Administrador o Empleado.");
        if (Cia.Length != 3 || Sucursal.Length != 3)
            return Error("La compañía y sucursal no están configuradas correctamente.");
        if (key == Actor && rol != PermisosTomaFisica.Admin)
            return Error("No puede quitarse su propio permiso de administrador.");

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            // Serializar cambios de membresía y volver a comprobar al administrador bajo el bloqueo.
            await _db.Database.ExecuteSqlRawAsync("LOCK TABLE TOMAFIS.SEG_GRPUSUARIO IN SHARE ROW EXCLUSIVE MODE", ct);
            var vigentes = await PermisosTomaFisica.GruposVigentesAsync(_db, Actor, Cia, Sucursal, ct);
            if (!vigentes.Contains(PermisosTomaFisica.Admin)) return Forbid();
            var catalogo = await _db.SEG_GRUPOs.AsNoTracking()
                .Where(x => x.COD_GRUPO.Trim().ToUpper() == rol)
                .Select(x => x.COD_GRUPO).Take(2).ToListAsync(ct);
            if (catalogo.Count != 1) return Error("El grupo seleccionado no existe o está duplicado en SEG_GRUPO.");
            var existentes = await _db.SEG_USUARIOs.Where(x => x.COD_USUARIO.Trim().ToUpper() == key)
                .Take(2).ToListAsync(ct);
            if (existentes.Count > 1) return Error("Hay códigos de usuario duplicados. Revise la base de datos.");
            var usuario = existentes.SingleOrDefault();
            if (editando)
            {
                if (usuario == null || N(usuario.COD_CIA) != Cia || N(usuario.SUCURSAL) != Sucursal)
                    return Error("El usuario no existe en esta compañía y sucursal.");
                usuario.DES_USUARIO = nombre;
                if (clave.Length > 0) usuario.PASSWORD = clave;
            }
            else
            {
                if (usuario != null) return Error("El código de usuario ya existe.");
                usuario = new SEG_USUARIO
                {
                    COD_USUARIO = key, DES_USUARIO = nombre, PASSWORD = clave,
                    TIPO = "OT", CIA = Cia, COD_CIA = Cia, SUCURSAL = Sucursal,
                    IDIOMA = "ESP", CAJA = "001", CAMBIOCLAVE = null,
                    COD_CLIENTE = null, CLAVE_USUARIO = null
                };
                _db.SEG_USUARIOs.Add(usuario);
                await _db.SaveChangesAsync(ct);
            }
            var membresias = await _db.SEG_GRPUSUARIOs
                .Where(x => x.COD_USUARIO.Trim().ToUpper() == key).ToListAsync(ct);
            var conservar = membresias.FirstOrDefault(x => x.COD_USUARIO == usuario.COD_USUARIO &&
                x.COD_GRUPO == catalogo[0]);
            _db.SEG_GRPUSUARIOs.RemoveRange(membresias.Where(x => !ReferenceEquals(x, conservar)));
            if (conservar == null)
                _db.SEG_GRPUSUARIOs.Add(new SEG_GRPUSUARIO
                {
                    COD_USUARIO = usuario.COD_USUARIO, COD_GRUPO = catalogo[0]
                });
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            TempData["ExitoUsuario"] = editando ? "Usuario actualizado." : "Usuario creado correctamente.";
            return RedirectToAction(nameof(Index));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await tx.RollbackAsync(CancellationToken.None);
            _db.ChangeTracker.Clear();
            _logger.LogError("Error guardando usuario de Toma Física: {Tipo}", ex.GetType().Name);
            return Error("No fue posible guardar el usuario. Verifique las restricciones de Oracle.");
        }
    }
}
