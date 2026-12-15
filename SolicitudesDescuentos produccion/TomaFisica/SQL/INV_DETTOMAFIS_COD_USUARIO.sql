-- Ejecutar en TOMAFIS antes de publicar la web.
-- El usuario es opcional: un registro importado exclusivamente desde Excel no tiene autor de conteo.
-- No rellenar autores históricos con el usuario del encabezado, pues no acredita quién contó.
DECLARE
    v_existe NUMBER;
    v_nullable VARCHAR2(1);
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS
    WHERE OWNER = 'TOMAFIS' AND TABLE_NAME = 'INV_DETTOMAFIS'
      AND COLUMN_NAME = 'COD_USUARIO';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TOMAFIS.INV_DETTOMAFIS ADD (COD_USUARIO VARCHAR2(30 BYTE))';
    ELSE
        SELECT NULLABLE INTO v_nullable
        FROM ALL_TAB_COLUMNS
        WHERE OWNER = 'TOMAFIS' AND TABLE_NAME = 'INV_DETTOMAFIS'
          AND COLUMN_NAME = 'COD_USUARIO';
        IF v_nullable = 'N' THEN
            EXECUTE IMMEDIATE 'ALTER TABLE TOMAFIS.INV_DETTOMAFIS MODIFY (COD_USUARIO NULL)';
        END IF;
    END IF;
END;
/
