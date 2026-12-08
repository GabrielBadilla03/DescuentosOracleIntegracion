using System;
using System.Collections.Generic;

namespace TomaFisica.ModelsTomaFis
{
    public partial class INV_ARTICULO
    {
        public INV_ARTICULO()
        {
            INV_ARTIC_CODBARs = new HashSet<INV_ARTIC_CODBAR>();
        }

        public string COD_ARTICULO { get; set; } = null!;
        public byte? UNIDADNEGOCIO { get; set; }
        public decimal MULTIPLOCAJA { get; set; }
        public string MEDIDA { get; set; } = null!;
        public string DESCRIPCION { get; set; } = null!;
        public string TIPOINVENTARIO { get; set; } = null!;
        public string SUBCATEGORIA { get; set; } = null!;
        public string CATEGORIA { get; set; } = null!;
        public byte? ORIGEN { get; set; }
        public string REQUIEREBATCH { get; set; } = null!;
        public string IND_CONTROL_EXPIRA { get; set; } = null!;

        public virtual ICollection<INV_ARTIC_CODBAR> INV_ARTIC_CODBARs { get; set; }
    }
}
