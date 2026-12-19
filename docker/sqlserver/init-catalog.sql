-- Idempotent SQL Server initialization for NorthStarRebuilt.
-- Creates the Catalog database (if missing), ensures the dedicated application login exists,
-- and grants db_owner within that database so EF Core migrations and runtime queries succeed
-- without granting server-level sysadmin privileges.
--
-- Expected sqlcmd variables:
--   DB_NAME       - Target database name (default: Catalog)
--   APP_USER      - Application SQL login / database user name
--   APP_PASSWORD  - Application SQL login password

SET NOCOUNT ON;
GO

DECLARE @dbName sysname = N'$(DB_NAME)';
DECLARE @appUser sysname = N'$(APP_USER)';
DECLARE @appPassword nvarchar(256) = N'$(APP_PASSWORD)';
DECLARE @sql nvarchar(max);

IF @dbName IS NULL OR LTRIM(RTRIM(@dbName)) = N''
BEGIN
    RAISERROR(N'DB_NAME sqlcmd variable must be provided.', 16, 1);
    RETURN;
END;

IF @appUser IS NULL OR LTRIM(RTRIM(@appUser)) = N''
BEGIN
    RAISERROR(N'APP_USER sqlcmd variable must be provided.', 16, 1);
    RETURN;
END;

IF @appPassword IS NULL OR LTRIM(RTRIM(@appPassword)) = N''
BEGIN
    RAISERROR(N'APP_PASSWORD sqlcmd variable must be provided.', 16, 1);
    RETURN;
END;

-- 1. Create database only if it does not already exist (never destructive).
IF DB_ID(@dbName) IS NULL
BEGIN
    SET @sql = N'CREATE DATABASE ' + QUOTENAME(@dbName) + N';';
    EXEC sp_executesql @sql;
    PRINT N'Created database ' + QUOTENAME(@dbName) + N'.';
END
ELSE
BEGIN
    PRINT N'Database ' + QUOTENAME(@dbName) + N' already exists; preserving schema and data.';
END;

-- 2. Create or synchronize server login (non-SA dedicated application account).
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = @appUser AND type = 'S')
BEGIN
    SET @sql = N'CREATE LOGIN ' + QUOTENAME(@appUser)
        + N' WITH PASSWORD = ' + QUOTENAME(@appPassword, '''')
        + N', DEFAULT_DATABASE = ' + QUOTENAME(@dbName)
        + N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;';
    EXEC sp_executesql @sql;
    PRINT N'Created SQL login ' + QUOTENAME(@appUser) + N'.';
END
ELSE
BEGIN
    SET @sql = N'ALTER LOGIN ' + QUOTENAME(@appUser)
        + N' WITH PASSWORD = ' + QUOTENAME(@appPassword, '''')
        + N', DEFAULT_DATABASE = ' + QUOTENAME(@dbName)
        + N', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;';
    EXEC sp_executesql @sql;

    SET @sql = N'ALTER LOGIN ' + QUOTENAME(@appUser) + N' ENABLE;';
    EXEC sp_executesql @sql;
    PRINT N'Verified existing SQL login ' + QUOTENAME(@appUser) + N'.';
END;

-- 3. Create or re-link database user inside target DB and assign db_owner.
SET @sql = N'USE ' + QUOTENAME(@dbName) + N';
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @user)
BEGIN
    DECLARE @createUserSql nvarchar(max) = N''CREATE USER '' + QUOTENAME(@user) + N'' FOR LOGIN '' + QUOTENAME(@user) + N'';'';
    EXEC sp_executesql @createUserSql;
END
ELSE
BEGIN
    DECLARE @relinkUserSql nvarchar(max) = N''ALTER USER '' + QUOTENAME(@user) + N'' WITH LOGIN = '' + QUOTENAME(@user) + N'';'';
    EXEC sp_executesql @relinkUserSql;
END;

IF IS_ROLEMEMBER(N''db_owner'', @user) <> 1
BEGIN
    DECLARE @grantRoleSql nvarchar(max) = N''ALTER ROLE [db_owner] ADD MEMBER '' + QUOTENAME(@user) + N'';'';
    EXEC sp_executesql @grantRoleSql;
END;';

EXEC sp_executesql @sql, N'@user sysname', @user = @appUser;
PRINT N'Configured database user ' + QUOTENAME(@appUser) + N' with db_owner in ' + QUOTENAME(@dbName) + N'.';
GO
