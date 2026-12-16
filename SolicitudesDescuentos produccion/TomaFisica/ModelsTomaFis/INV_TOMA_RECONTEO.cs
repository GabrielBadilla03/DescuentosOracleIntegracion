namespace TomaFisica.ModelsTomaFis;

public sealed class INV_TOMA_USUARIO
{
    public int SECUENCIA { get; set; }
    public string COD_USUARIO { get; set; } = null!;
    public string ACTIVO { get; set; } = "S";
}

public sealed class INV_TOMA_DIF_ASIG
{
    public string ID_ASIGNACION { get; set; } = null!;
    public int SECUENCIA { get; set; }
    public string COD_LOTE { get; set; } = null!;
    public string COD_ARTICULO { get; set; } = null!;
    public string LOCALIZA { get; set; } = null!;
    public string? LOCALIZA_RESULTADO { get; set; }
    public string COD_USUARIO { get; set; } = null!;
    public string? USUARIO_ORIGINAL { get; set; }
    public string MODO { get; set; } = null!;
    public decimal? T1_ORIGINAL { get; set; }
    public decimal? T2_ORIGINAL { get; set; }
    public decimal? T3_ORIGINAL { get; set; }
    public decimal? CANTIDAD { get; set; }
    public string? ID_OPERACION { get; set; }
    public DateTime FECHA_ASIG { get; set; }
    public DateTime? FECHA_CONTEO { get; set; }
}

// Proyección de solo lectura: participantes de conteos ya auditados.
public sealed class AutorConteoAuditado
{
    public int SECUENCIA { get; set; }
    public string USUARIO { get; set; } = null!;
    public string MODO { get; set; } = null!;
    public string LOCALIZA { get; set; } = null!;
    public string COD_ARTICULO { get; set; } = null!;
    public string? TIPO_OPERACION { get; set; }
}
