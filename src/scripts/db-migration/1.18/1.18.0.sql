-- Provider-side file ids (OpenAI/Azure Responses, Anthropic, DeepSeek Files APIs).
IF OBJECT_ID(N'dbo.ProviderFileMapping', N'U') IS NULL
BEGIN
    PRINT N'[ProviderFileMapping] 创建 dbo.ProviderFileMapping';
    CREATE TABLE dbo.ProviderFileMapping
    (
        Id              BIGINT NOT NULL IDENTITY(1,1),
        FileId          INT NOT NULL,
        ModelKeyId      SMALLINT NOT NULL,
        -- Provider protocol family used for upload, e.g. openai, anthropic.
        Protocol        VARCHAR(32) NOT NULL,
        Purpose         VARCHAR(64) NOT NULL,
        RemoteFileId    VARCHAR(256) NOT NULL,
        -- 1=active, 2=expired, 3=invalid, 4=deleted
        Status          TINYINT NOT NULL CONSTRAINT DF_ProviderFileMapping_Status DEFAULT (1),
        UploadedAt      DATETIME2(7) NOT NULL CONSTRAINT DF_ProviderFileMapping_UploadedAt DEFAULT (SYSUTCDATETIME()),
        ExpiresAt       DATETIME2(7) NULL,
        LastUsedAt      DATETIME2(7) NULL,
        CONSTRAINT PK_ProviderFileMapping PRIMARY KEY CLUSTERED (Id),
        CONSTRAINT FK_ProviderFileMapping_File FOREIGN KEY (FileId) REFERENCES dbo.[File](Id) ON DELETE CASCADE,
        CONSTRAINT FK_ProviderFileMapping_ModelKey FOREIGN KEY (ModelKeyId) REFERENCES dbo.ModelKey(Id) ON DELETE CASCADE,
        CONSTRAINT CK_ProviderFileMapping_Status CHECK (Status IN (1, 2, 3, 4))
    );
END;
ELSE
    PRINT N'    -> ProviderFileMapping 表已存在，跳过创建';
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ProviderFileMapping') AND name = N'UX_ProviderFileMapping_Active')
    CREATE UNIQUE INDEX UX_ProviderFileMapping_Active ON dbo.ProviderFileMapping (FileId, ModelKeyId, Protocol, Purpose) WHERE Status = 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ProviderFileMapping') AND name = N'IX_ProviderFileMapping_ExpiresAt')
    CREATE INDEX IX_ProviderFileMapping_ExpiresAt ON dbo.ProviderFileMapping (Status, ExpiresAt);
GO

-- Responses API WebSocket mode per-model opt-in (default false; enable per model in admin).
IF OBJECT_ID(N'dbo.ModelSnapshot', N'U') IS NULL
BEGIN
    THROW 51800, N'[ModelSnapshot] dbo.ModelSnapshot 不存在，无法迁移', 1;
END
IF COL_LENGTH(N'dbo.ModelSnapshot', N'SupportsWebSockets') IS NULL
BEGIN
    PRINT N'[ModelSnapshot] 新增 SupportsWebSockets 列';
    ALTER TABLE dbo.ModelSnapshot ADD SupportsWebSockets BIT NOT NULL CONSTRAINT DF_ModelSnapshot_SupportsWebSockets DEFAULT (0);
    PRINT N'    -> 已新增 dbo.ModelSnapshot.SupportsWebSockets（默认 false）';
END
ELSE
BEGIN
    PRINT N'    -> dbo.ModelSnapshot.SupportsWebSockets 已存在，跳过';
END
GO

-- Provider Files API per-model-key opt-in (default false; enable per model key in admin).
IF OBJECT_ID(N'dbo.ModelKeySnapshot', N'U') IS NULL
BEGIN
    THROW 51801, N'[ModelKeySnapshot] dbo.ModelKeySnapshot 不存在，无法迁移', 1;
END
IF COL_LENGTH(N'dbo.ModelKeySnapshot', N'SupportsFilesApi') IS NULL
BEGIN
    PRINT N'[ModelKeySnapshot] 新增 SupportsFilesApi 列';
    ALTER TABLE dbo.ModelKeySnapshot ADD SupportsFilesApi BIT NOT NULL CONSTRAINT DF_ModelKeySnapshot_SupportsFilesApi DEFAULT (0);
    PRINT N'    -> 已新增 dbo.ModelKeySnapshot.SupportsFilesApi（默认 false）';
END
ELSE
BEGIN
    PRINT N'    -> dbo.ModelKeySnapshot.SupportsFilesApi 已存在，跳过';
END
GO
