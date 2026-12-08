using System;
using System.Collections.Generic;

namespace TomaFisica.ModelsTomaFis
{
    public partial class INV_ARTIC_EXPIRACION
    {
        public string COD_CIA { get; set; } = null!;
        public string COD_ARTICULO { get; set; } = null!;
        public string TIPO_ARTICULO { get; set; } = null!;
        public string LOTE_FUSION { get; set; } = null!;
        public short? DIAS_EXPIRA_WMS { get; set; }
        public string LOTE_WMS { get; set; } = null!;
        public short? DIAS_VIDA_WMS { get; set; }
        public string IND_CONTROL_EXPIRA { get; set; } = null!;
    }
}
