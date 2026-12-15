namespace TomaFisica.Models;

public sealed class MantenimientoUsuariosViewModel
{
    public List<FilaUsuario> Usuarios { get; set; } = new();
    public string Buscar { get; set; } = "";
    public string Codigo { get; set; } = "";
    public string Descripcion { get; set; } = "";
    public string Grupo { get; set; } = "EMP";
    public bool Editando { get; set; }
    public string UsuarioActual { get; set; } = "";
    public sealed record FilaUsuario(string Codigo, string Descripcion, string Grupo);
}
