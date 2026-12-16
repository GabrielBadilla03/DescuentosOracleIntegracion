using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TomaFisica.ModelsTomaFis;

namespace TomaFisica.Data
{
    public partial class TomaFisDbContext : DbContext
    {
        public TomaFisDbContext()
        {
        }

        public TomaFisDbContext(DbContextOptions<TomaFisDbContext> options)
            : base(options)
        {
        }

        public virtual DbSet<AUD_INV_ARTICULO> AUD_INV_ARTICULOs { get; set; } = null!;
        public virtual DbSet<INV_ARTICULO> INV_ARTICULOs { get; set; } = null!;
        public virtual DbSet<INV_ARTIC_CODBAR> INV_ARTIC_CODBARs { get; set; } = null!;
        public virtual DbSet<INV_ARTIC_EXPIRACION> INV_ARTIC_EXPIRACIONs { get; set; } = null!;
        public virtual DbSet<INV_BODEGA> INV_BODEGAs { get; set; } = null!;
        public virtual DbSet<INV_CATEGORIA> INV_CATEGORIAs { get; set; } = null!;
        public virtual DbSet<INV_DETTOMAFI> INV_DETTOMAFIs { get; set; } = null!;
        public virtual DbSet<INV_LOC> INV_LOCs { get; set; } = null!;
        public virtual DbSet<INV_MEDIDA> INV_MEDIDAs { get; set; } = null!;
        public virtual DbSet<INV_ORIGEN> INV_ORIGENs { get; set; } = null!;
        public virtual DbSet<INV_SUBCATEGORIA> INV_SUBCATEGORIAs { get; set; } = null!;
        public virtual DbSet<INV_TIPOINV> INV_TIPOINVs { get; set; } = null!;
        public virtual DbSet<INV_TIPOSINV> INV_TIPOSINVs { get; set; } = null!;
        public virtual DbSet<INV_TOMAFI> INV_TOMAFIs { get; set; } = null!;
        public virtual DbSet<LOCALIZARD> LOCALIZARDs { get; set; } = null!;
        public virtual DbSet<PRDBATCH> PRDBATCHes { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema("TOMAFIS");

            modelBuilder.Entity<INV_TOMA_USUARIO>(e =>
            {
                e.ToTable("INV_TOMA_USUARIO");
                e.HasKey(x => new { x.SECUENCIA, x.COD_USUARIO });
                e.Property(x => x.COD_USUARIO).HasMaxLength(30).IsUnicode(false);
                e.Property(x => x.ACTIVO).HasMaxLength(1).IsUnicode(false);
            });
            modelBuilder.Entity<INV_TOMA_DIF_ASIG>(e =>
            {
                e.ToTable("INV_TOMA_DIF_ASIG");
                e.HasKey(x => x.ID_ASIGNACION);
                e.Property(x => x.ID_ASIGNACION).HasMaxLength(36).IsUnicode(false).ValueGeneratedNever();
                e.Property(x => x.COD_LOTE).HasMaxLength(15).IsUnicode(false);
                e.Property(x => x.COD_ARTICULO).HasMaxLength(25).IsUnicode(false);
                e.Property(x => x.LOCALIZA).HasMaxLength(15).IsUnicode(false);
                e.Property(x => x.LOCALIZA_RESULTADO).HasMaxLength(15).IsUnicode(false);
                e.Property(x => x.COD_USUARIO).HasMaxLength(30).IsUnicode(false);
                e.Property(x => x.USUARIO_ORIGINAL).HasMaxLength(30).IsUnicode(false);
                e.Property(x => x.MODO).HasMaxLength(1).IsUnicode(false);
                e.Property(x => x.ID_OPERACION).HasMaxLength(36).IsUnicode(false);
                e.Property(x => x.T1_ORIGINAL).HasPrecision(14,4);
                e.Property(x => x.T2_ORIGINAL).HasPrecision(14,4);
                e.Property(x => x.T3_ORIGINAL).HasPrecision(14,4);
                e.Property(x => x.CANTIDAD).HasPrecision(14,4);
                e.Property(x => x.FECHA_ASIG).HasColumnType("DATE");
                e.Property(x => x.FECHA_CONTEO).HasColumnType("DATE");
            });
            modelBuilder.Entity<AutorConteoAuditado>(e =>
            {
                e.HasNoKey().ToView("INV_OFFLINE_SYNC");
                e.Property(x => x.USUARIO).HasMaxLength(80).IsUnicode(false);
                e.Property(x => x.MODO).HasMaxLength(1).IsUnicode(false);
                e.Property(x => x.LOCALIZA).HasMaxLength(15).IsUnicode(false);
                e.Property(x => x.COD_ARTICULO).HasMaxLength(25).IsUnicode(false);
                e.Property(x => x.TIPO_OPERACION).HasMaxLength(12).IsUnicode(false);
            });

            modelBuilder.Entity<AUD_INV_ARTICULO>(entity =>
            {
                entity.HasKey(e => e.ID_AUDITORIA);

                entity.ToTable("AUD_INV_ARTICULO");

                entity.Property(e => e.ID_AUDITORIA)
                    .HasPrecision(18)
                    .ValueGeneratedNever();

                entity.Property(e => e.COD_ARTICULO)
                    .HasMaxLength(20)
                    .IsUnicode(false);

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(10)
                    .IsUnicode(false);

                entity.Property(e => e.COD_SUCURSAL)
                    .HasMaxLength(10)
                    .IsUnicode(false);

                entity.Property(e => e.COD_USUARIO)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.DESCRIPCION).HasColumnType("CLOB");

                entity.Property(e => e.FECHA_CAMBIO)
                    .HasColumnType("DATE")
                    .HasDefaultValueSql("SYSDATE ");

                entity.Property(e => e.NOMBRE_USUARIO)
                    .HasMaxLength(100)
                    .IsUnicode(false);

                entity.Property(e => e.TIPO_ACCION)
                    .HasMaxLength(20)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'MODIFICACION' ");
            });

            modelBuilder.Entity<INV_ARTICULO>(entity =>
            {
                entity.HasKey(e => e.COD_ARTICULO);

                entity.ToTable("INV_ARTICULO");

                entity.Property(e => e.COD_ARTICULO)
                    .HasMaxLength(20)
                    .IsUnicode(false);

                entity.Property(e => e.CATEGORIA)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.DESCRIPCION)
                    .HasMaxLength(100)
                    .IsUnicode(false);

                entity.Property(e => e.IND_CONTROL_EXPIRA)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'N' ")
                    .IsFixedLength();

                entity.Property(e => e.MEDIDA)
                    .HasMaxLength(10)
                    .IsUnicode(false);

                entity.Property(e => e.MULTIPLOCAJA).HasColumnType("NUMBER(8,2)");

                entity.Property(e => e.ORIGEN).HasPrecision(2);

                entity.Property(e => e.REQUIEREBATCH)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ")
                    .IsFixedLength();

                entity.Property(e => e.SUBCATEGORIA)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.TIPOINVENTARIO)
                    .HasMaxLength(30)
                    .IsUnicode(false);

                entity.Property(e => e.UNIDADNEGOCIO).HasPrecision(1);
            });

            modelBuilder.Entity<INV_ARTIC_CODBAR>(entity =>
            {
                entity.HasKey(e => new { e.COD_CIA, e.COD_ARTICULO, e.COD_BARRAS })
                    .HasName("INV_ARTIC_CODBAR_PK");

                entity.ToTable("INV_ARTIC_CODBAR");

                entity.HasIndex(e => new { e.COD_CIA, e.COD_ARTICULO }, "INVARTICULO_ARTICCODBAR_FK1");

                entity.HasIndex(e => new { e.COD_CIA, e.COD_BARRAS }, "INV_ARTIC_CODBAR_IDX1")
                    .IsUnique();

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.COD_ARTICULO)
                    .HasMaxLength(25)
                    .IsUnicode(false);

                entity.Property(e => e.COD_BARRAS)
                    .HasMaxLength(25)
                    .IsUnicode(false);

                entity.Property(e => e.CLASE)
                    .HasMaxLength(5)
                    .IsUnicode(false);

                entity.Property(e => e.LOCAL1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S'                   ");

                entity.Property(e => e.REPLICA1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S'                   ");

                entity.Property(e => e.TITULAR)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.HasOne(d => d.COD_ARTICULONavigation)
                    .WithMany(p => p.INV_ARTIC_CODBARs)
                    .HasForeignKey(d => d.COD_ARTICULO)
                    .OnDelete(DeleteBehavior.ClientSetNull)
                    .HasConstraintName("INVARTICULO_ARTICCODBAR_FK");
            });

            modelBuilder.Entity<INV_ARTIC_EXPIRACION>(entity =>
            {
                entity.HasKey(e => new { e.COD_CIA, e.COD_ARTICULO });

                entity.ToTable("INV_ARTIC_EXPIRACION");

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'001' ");

                entity.Property(e => e.COD_ARTICULO)
                    .HasMaxLength(20)
                    .IsUnicode(false);

                entity.Property(e => e.DIAS_EXPIRA_WMS).HasPrecision(5);

                entity.Property(e => e.DIAS_VIDA_WMS).HasPrecision(5);

                entity.Property(e => e.IND_CONTROL_EXPIRA)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.LOTE_FUSION)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.LOTE_WMS)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.TIPO_ARTICULO)
                    .HasMaxLength(30)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_BODEGA>(entity =>
            {
                entity.HasKey(e => new { e.COD_CIA, e.COD_BODEGA })
                    .HasName("INV_BODEGA_PK");

                entity.ToTable("INV_BODEGA");

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.COD_BODEGA)
                    .HasMaxLength(5)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.DES_BODEGA)
                    .HasMaxLength(30)
                    .IsUnicode(false);

                entity.Property(e => e.SUCURSAL)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .IsFixedLength();
            });

            modelBuilder.Entity<INV_CATEGORIA>(entity =>
            {
                entity.HasNoKey();

                entity.ToView("INV_CATEGORIA");

                entity.Property(e => e.CATEGORIA)
                    .HasMaxLength(50)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_DETTOMAFI>(entity =>
            {
                entity.HasKey(e => new { e.SECUENCIA, e.COD_LOTE, e.COD_ARTICULO, e.LOCALIZA })
                    .HasName("INV_DETTOMAFIS_PK");

                entity.ToTable("INV_DETTOMAFIS");

                entity.Property(e => e.COD_USUARIO)
                    .HasColumnType("VARCHAR2(30 BYTE)")
                    .HasMaxLength(30)
                    .IsUnicode(false)
                    .IsRequired(false);

                entity.HasIndex(e => e.SECUENCIA, "INVTOMAFIS_DET_FK");

                entity.HasIndex(e => new { e.SECUENCIA, e.COD_LOTE, e.LOCALIZA, e.COD_ARTICULO }, "INV_DETTOMAFIS_LOC");

                entity.HasIndex(e => new { e.SECUENCIA, e.LOCALIZA, e.COD_ARTICULO }, "INV_DETTOMAFIS_LOC1");

                entity.HasIndex(e => e.LOCALIZA, "INV_DETTOMAFIS_LOC2");

                entity.Property(e => e.SECUENCIA).HasPrecision(10);

                entity.Property(e => e.COD_LOTE)
                    .HasMaxLength(15)
                    .IsUnicode(false);

                entity.Property(e => e.COD_ARTICULO)
                    .HasMaxLength(25)
                    .IsUnicode(false);

                entity.Property(e => e.LOCALIZA)
                    .HasMaxLength(15)
                    .IsUnicode(false);

                entity.Property(e => e.BATCH)
                    .HasMaxLength(30)
                    .IsUnicode(false);

                entity.Property(e => e.CAN_EXISTE).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.CONTEO1).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.CONTEO2).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.CONTEO3).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.COSTO).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.FECHALOTE).HasColumnType("DATE");

                entity.Property(e => e.LOCAL1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.Property(e => e.ORIGEN).HasPrecision(2);

                entity.Property(e => e.REPLICA1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.Property(e => e.RESERVA)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'N'\n")
                    .IsFixedLength();

                entity.HasOne(d => d.SECUENCIANavigation)
                    .WithMany(p => p.INV_DETTOMAFIs)
                    .HasForeignKey(d => d.SECUENCIA)
                    .OnDelete(DeleteBehavior.ClientSetNull)
                    .HasConstraintName("INVTOMAFIS_DET_FK");
            });

            modelBuilder.Entity<INV_LOC>(entity =>
            {
                entity.HasKey(e => new { e.COD_CIA, e.COD_BODEGA, e.LOCALIZA })
                    .HasName("INV_LOC_PK");

                entity.ToTable("INV_LOC");

                entity.HasIndex(e => new { e.COD_CIA, e.COD_BODEGA }, "INVBODEGA_LOC_FK");

                entity.HasIndex(e => new { e.COD_BODEGA, e.COD_CIA }, "INVBODEGA_LOC_FK1");

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.COD_BODEGA)
                    .HasMaxLength(5)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.LOCALIZA)
                    .HasMaxLength(15)
                    .IsUnicode(false);

                entity.Property(e => e.DES_LOCALIZA)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.LOCAL1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.Property(e => e.REPLICA1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.HasOne(d => d.COD_)
                    .WithMany(p => p.INV_LOCs)
                    .HasForeignKey(d => new { d.COD_CIA, d.COD_BODEGA })
                    .OnDelete(DeleteBehavior.ClientSetNull)
                    .HasConstraintName("INVBODEGA_LOC_FK");
            });

            modelBuilder.Entity<INV_MEDIDA>(entity =>
            {
                entity.HasNoKey();

                entity.ToTable("INV_MEDIDA");

                entity.Property(e => e.DES_MEDIDA)
                    .HasMaxLength(10)
                    .IsUnicode(false);

                entity.Property(e => e.MEDIDA)
                    .HasMaxLength(10)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_ORIGEN>(entity =>
            {
                entity.HasNoKey();

                entity.ToTable("INV_ORIGEN");

                entity.HasIndex(e => e.ORIGEN, "INV_ORIGEN_UQ")
                    .IsUnique();

                entity.Property(e => e.DESCRIPCION)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.ORIGEN).HasPrecision(2);
            });

            modelBuilder.Entity<INV_SUBCATEGORIA>(entity =>
            {
                entity.HasNoKey();

                entity.ToView("INV_SUBCATEGORIA");

                entity.Property(e => e.CATEGORIA)
                    .HasMaxLength(50)
                    .IsUnicode(false);

                entity.Property(e => e.SUBCATEGORIA)
                    .HasMaxLength(50)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_TIPOINV>(entity =>
            {
                entity.HasNoKey();

                entity.ToView("INV_TIPOINV");

                entity.Property(e => e.TIPOINVENTARIO)
                    .HasMaxLength(30)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_TIPOSINV>(entity =>
            {
                entity.HasNoKey();

                entity.ToTable("INV_TIPOSINV");

                entity.Property(e => e.TIPOINVENTARIO)
                    .HasMaxLength(30)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<INV_TOMAFI>(entity =>
            {
                entity.HasKey(e => e.SECUENCIA)
                    .HasName("INV_TOMAFIS_PK");

                entity.ToTable("INV_TOMAFIS");

                entity.Property(e => e.SECUENCIA)
                    .HasPrecision(10)
                    .ValueGeneratedNever();

                entity.Property(e => e.COD_BODEGA)
                    .HasMaxLength(5)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.COD_CIA)
                    .HasMaxLength(3)
                    .IsUnicode(false)
                    .IsFixedLength();

                entity.Property(e => e.ESTADO)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'P' ")
                    .IsFixedLength();

                entity.Property(e => e.FEC_APLICA).HasColumnType("DATE");

                entity.Property(e => e.FEC_MOVTO).HasColumnType("DATE");

                entity.Property(e => e.LOCAL1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.Property(e => e.OBSERVACION)
                    .HasMaxLength(100)
                    .IsUnicode(false);

                entity.Property(e => e.REPLICA1)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'S' ");

                entity.Property(e => e.TIPO)
                    .HasMaxLength(1)
                    .IsUnicode(false)
                    .HasDefaultValueSql("'1' ")
                    .IsFixedLength();

                entity.Property(e => e.USUARIO)
                    .HasMaxLength(30)
                    .IsUnicode(false)
                    .HasDefaultValueSql("USER ");
            });

            modelBuilder.Entity<LOCALIZARD>(entity =>
            {
                entity.HasKey(e => e.LOCALIZACION);

                entity.ToTable("LOCALIZARD");

                entity.Property(e => e.LOCALIZACION)
                    .HasMaxLength(15)
                    .IsUnicode(false);

                entity.Property(e => e.BODEGA)
                    .HasMaxLength(10)
                    .IsUnicode(false);
            });

            modelBuilder.Entity<PRDBATCH>(entity =>
            {
                entity.HasNoKey();

                entity.ToTable("PRDBATCH");

                entity.HasIndex(e => new { e.BATCH, e.ARTICULO }, "PRDBATCH_IDX");

                entity.Property(e => e.ARTICULO)
                    .HasMaxLength(40)
                    .IsUnicode(false);

                entity.Property(e => e.BATCH)
                    .HasMaxLength(30)
                    .IsUnicode(false);

                entity.Property(e => e.CANTIDAD).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.COSTOTOTAL).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.DESCRIPCION)
                    .HasMaxLength(200)
                    .IsUnicode(false);

                entity.Property(e => e.FECHA).HasColumnType("DATE");

                entity.Property(e => e.PESO).HasColumnType("NUMBER(14,4)");

                entity.Property(e => e.VOLUMENORDER).HasColumnType("NUMBER(14,4)");
            });

            modelBuilder.HasSequence("SEQ_AUD_INV_ARTICULO");

            OnModelCreatingPartial(modelBuilder);
        }

        partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
    }
}
