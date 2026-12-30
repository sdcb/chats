-- Run once on a 1.17.x database. Stop on the first error and roll back.
BEGIN IMMEDIATE;

-- Provider-side file ids (OpenAI/Azure Responses, Anthropic, DeepSeek Files APIs).
CREATE TABLE IF NOT EXISTS "ProviderFileMapping" (
    "Id"           INTEGER NOT NULL CONSTRAINT "PK_ProviderFileMapping" PRIMARY KEY AUTOINCREMENT,
    "FileId"       INTEGER NOT NULL,
    "ModelKeyId"   INTEGER NOT NULL,
    "Protocol"     TEXT NOT NULL,
    "Purpose"      TEXT NOT NULL,
    "RemoteFileId" TEXT NOT NULL,
    "Status"       INTEGER NOT NULL CONSTRAINT "DF_ProviderFileMapping_Status" DEFAULT 1,
    "UploadedAt"   TEXT NOT NULL CONSTRAINT "DF_ProviderFileMapping_UploadedAt" DEFAULT (strftime('%Y-%m-%d %H:%M:%f', 'now')),
    "ExpiresAt"    TEXT NULL,
    "LastUsedAt"   TEXT NULL,
    CONSTRAINT "FK_ProviderFileMapping_File" FOREIGN KEY ("FileId") REFERENCES "File" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_ProviderFileMapping_ModelKey" FOREIGN KEY ("ModelKeyId") REFERENCES "ModelKey" ("Id") ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS "UX_ProviderFileMapping_Active"
    ON "ProviderFileMapping" ("FileId", "ModelKeyId", "Protocol", "Purpose")
    WHERE "Status" = 1;

CREATE INDEX IF NOT EXISTS "IX_ProviderFileMapping_ExpiresAt"
    ON "ProviderFileMapping" ("Status", "ExpiresAt");

-- Responses API WebSocket mode per-model opt-in (default false; enable per model in admin).
ALTER TABLE "ModelSnapshot"
ADD COLUMN "SupportsWebSockets" INTEGER NOT NULL DEFAULT 0;

-- Provider Files API per-model-key opt-in (default false; enable per model key in admin).
ALTER TABLE "ModelKeySnapshot"
ADD COLUMN "SupportsFilesApi" INTEGER NOT NULL DEFAULT 0;

COMMIT;
