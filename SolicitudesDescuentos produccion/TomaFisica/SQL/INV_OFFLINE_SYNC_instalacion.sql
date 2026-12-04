-- INSTALACION OFFLINE TOMA FISICA - Oracle 11g+
-- Ejecutar en la base de datos utilizada por el IIS TOMAFIS.
-- No ejecutar en la computadora TomaFisica.Local.
--
-- 1) Comprobar existencia desde el usuario conectado:
SELECT OWNER, TABLE_NAME
  FROM ALL_TABLES
 WHERE OWNER = 'TOMAFIS'
   AND TABLE_NAME = 'INV_OFFLINE_SYNC';

-- 2) Comprobar acceso efectivo: conectar con EL MISMO USUARIO Oracle
--    configurado en el connection string del IIS TOMAFIS:
SELECT COUNT(*) AS TOTAL_ENVIOS
  FROM TOMAFIS.INV_OFFLINE_SYNC;

-- Si el paso 1 devuelve 0 filas y se confirmó que falta crear la tabla:
-- Conectarse como TOMAFIS y ejecutar este DDL UNA SOLA VEZ.
-- Si existe, NO volver a crearla ni eliminarla: podría contener envíos reales.
--
-- CREATE TABLE TOMAFIS.INV_OFFLINE_SYNC
-- (
--   ID_OPERACION   VARCHAR2(36 BYTE) NOT NULL,
--   USUARIO        VARCHAR2(80 BYTE) NOT NULL,
--   COD_CIA        VARCHAR2(3 BYTE)  NOT NULL,
--   COD_SUCURSAL   VARCHAR2(3 BYTE)  NOT NULL,
--   SECUENCIA      NUMBER(10)        NOT NULL,
--   MODO           VARCHAR2(1 BYTE)  NOT NULL,
--   LOCALIZA       VARCHAR2(15 BYTE) NOT NULL,
--   COD_ARTICULO   VARCHAR2(25 BYTE) NOT NULL,
--   CANTIDAD       NUMBER(14,4)      NOT NULL,
--   ORIGEN         NUMBER(3),
--   BATCH          VARCHAR2(30 BYTE),
--   FECHA_ENVIO    DATE DEFAULT SYSDATE NOT NULL,
--   CONSTRAINT PK_INV_OFFLINE_SYNC PRIMARY KEY (ID_OPERACION),
--   CONSTRAINT CK_INV_OFFLINE_SYNC_MODO CHECK (MODO IN ('1','2','3'))
-- );
--
-- CREATE INDEX TOMAFIS.IX_INV_OFFLINE_SYNC_TOMA
--   ON TOMAFIS.INV_OFFLINE_SYNC (SECUENCIA, MODO);
--
-- Si la aplicación IIS NO inicia sesión en Oracle como TOMAFIS,
-- conceder al usuario REAL de conexión los privilegios necesarios.
-- Reemplazar USUARIO_REAL_IIS por ese nombre (sin corchetes).
--
-- GRANT SELECT, INSERT ON TOMAFIS.INV_OFFLINE_SYNC TO USUARIO_REAL_IIS;
--
-- Comprobar concesiones (desde el propietario o DBA):
SELECT GRANTEE, PRIVILEGE
  FROM DBA_TAB_PRIVS
 WHERE OWNER = 'TOMAFIS'
   AND TABLE_NAME = 'INV_OFFLINE_SYNC'
 ORDER BY GRANTEE, PRIVILEGE;

-- NOTAS:
-- * No ejecutar DELETE/TRUNCATE sobre INV_OFFLINE_SYNC. La PK permite reintentar
--   el mismo idOperacion sin duplicar ni sobrescribir conteos.
-- * Si la tabla existe y la cuenta IIS la puede leer, revisar en el log IIS
--   el ORA-00942 completo: puede provenir de otro objeto usado en la transacción.
-- * Si no tiene acceso a DBA_TAB_PRIVS, consultar ALL_TAB_PRIVS con mismo filtro.
