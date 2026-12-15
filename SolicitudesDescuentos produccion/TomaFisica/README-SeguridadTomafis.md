# Seguridad en TOMAFIS

La web utiliza exclusivamente ConnectionStrings:TOMAFIS para SeguridadDbContext y TomaFisDbContext. El esquema de ambos contextos es TOMAFIS. El login consulta TOMAFIS.SEG_USUARIO, TOMAFIS.SEG_GRUPO y TOMAFIS.SEG_GRPUSUARIO. El usuario Oracle configurado debe tener acceso de lectura a las tres tablas. No se requiere usuario NUEVO ni sinónimos hacia ese esquema.

La autenticación de usuarios finales, los filtros COD_CIA y COD_SUCURSAL y los grupos se mantienen sin cambios. Windows local y Android autentican a través de IIS y no necesitan credenciales Oracle ni recompilación por este ajuste.

Al publicar, conservar la configuración de producción de ConnectionStrings:TOMAFIS, las carpetas de descarga y otros parámetros de IIS. ConnectionStrings:LANCO ya no se utiliza. Verificar en la base de destino que existan las tres tablas de seguridad y sus registros y que la sesión Oracle sea TOMAFIS. No se crean, migran ni eliminan usuarios o tablas desde la aplicación.
