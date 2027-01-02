-- Vetoable's tables on SQLite at schema version 8, as the host creates them (ADR 0034 §4).
-- Generated from a real database; EvidenceSchemaFileTests keeps it so. SQLite has no schemas: the tables have their bare names.

CREATE TABLE "Schema" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Schema" PRIMARY KEY,
    "Version" INTEGER NOT NULL
);

CREATE TABLE "ChangeSets" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ChangeSets" PRIMARY KEY,
    "Version" INTEGER NOT NULL,
    "Status" TEXT NOT NULL,
    "Json" TEXT NOT NULL,
    "CreatedAtTicks" INTEGER NOT NULL,
    "ExpiresAtTicks" INTEGER NOT NULL,
    "ApplyDueAtTicks" INTEGER NULL,
    "AuthorId" TEXT NOT NULL,
    "AuthorKind" TEXT NOT NULL,
    "AgentId" TEXT NULL,
    "ActionName" TEXT NOT NULL,
    "IsTrial" INTEGER NOT NULL
);

CREATE INDEX "IX_ChangeSets_ActionName_CreatedAtTicks" ON "ChangeSets" ("ActionName", "CreatedAtTicks");

CREATE INDEX "IX_ChangeSets_AgentId_CreatedAtTicks" ON "ChangeSets" ("AgentId", "CreatedAtTicks");

CREATE INDEX "IX_ChangeSets_AuthorId_CreatedAtTicks" ON "ChangeSets" ("AuthorId", "CreatedAtTicks");

CREATE INDEX "IX_ChangeSets_Status" ON "ChangeSets" ("Status");

CREATE INDEX "IX_ChangeSets_Status_CreatedAtTicks" ON "ChangeSets" ("Status", "CreatedAtTicks");

CREATE INDEX "IX_ChangeSets_Status_ExpiresAtTicks" ON "ChangeSets" ("Status", "ExpiresAtTicks");

CREATE TABLE "ChangeSetRecords" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ChangeSetRecords" PRIMARY KEY AUTOINCREMENT,
    "ChangeSetId" TEXT NOT NULL,
    "Entity" TEXT NOT NULL,
    "Key" TEXT NOT NULL
);

CREATE UNIQUE INDEX "IX_ChangeSetRecords_ChangeSetId_Entity_Key" ON "ChangeSetRecords" ("ChangeSetId", "Entity", "Key");

CREATE INDEX "IX_ChangeSetRecords_Entity_Key" ON "ChangeSetRecords" ("Entity", "Key");

CREATE TABLE "ChangeSetInstructions" (
    "ChangeSetId" TEXT NOT NULL,
    "Source" TEXT NOT NULL,
    "InstructionId" TEXT NOT NULL,
    "Version" INTEGER NOT NULL,
    CONSTRAINT "PK_ChangeSetInstructions" PRIMARY KEY ("ChangeSetId", "Source", "InstructionId", "Version")
);

CREATE INDEX "IX_ChangeSetInstructions_Source_InstructionId" ON "ChangeSetInstructions" ("Source", "InstructionId");

CREATE TABLE "Audit" (
    "Seq" INTEGER NOT NULL CONSTRAINT "PK_Audit" PRIMARY KEY AUTOINCREMENT,
    "ChangeSetId" TEXT NOT NULL,
    "Event" TEXT NOT NULL,
    "ActorId" TEXT NOT NULL,
    "AtUtc" TEXT NOT NULL,
    "AtTicks" INTEGER NOT NULL,
    "PayloadJson" TEXT NOT NULL,
    "PrevHash" TEXT NOT NULL,
    "Hash" TEXT NOT NULL,
    "HashVersion" INTEGER NOT NULL DEFAULT 1
);

CREATE INDEX "IX_Audit_ActorId" ON "Audit" ("ActorId");

CREATE INDEX "IX_Audit_AtTicks" ON "Audit" ("AtTicks");

CREATE INDEX "IX_Audit_ChangeSetId_Seq" ON "Audit" ("ChangeSetId", "Seq");

CREATE TABLE "AuditHeads" (
    "ChainId" TEXT NOT NULL CONSTRAINT "PK_AuditHeads" PRIMARY KEY,
    "Entries" INTEGER NOT NULL,
    "LastSeq" INTEGER NOT NULL
);

CREATE INDEX "IX_AuditHeads_LastSeq" ON "AuditHeads" ("LastSeq");

CREATE TABLE "Outbox" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Outbox" PRIMARY KEY,
    "ChangeSetId" TEXT NOT NULL,
    "Kind" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "PayloadJson" TEXT NOT NULL,
    "DispatchedAtUtc" TEXT NULL,
    "Version" INTEGER NOT NULL,
    "Position" INTEGER NOT NULL,
    "State" TEXT NOT NULL,
    "Attempts" INTEGER NOT NULL,
    "NextAttemptAtUtc" INTEGER NULL,
    "ClaimedUntilUtc" INTEGER NULL,
    "LastError" TEXT NULL
);

CREATE INDEX "IX_Outbox_DispatchedAtUtc" ON "Outbox" ("DispatchedAtUtc");

CREATE TABLE "Packages" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Packages" PRIMARY KEY,
    "Version" INTEGER NOT NULL
);

CREATE TABLE "Questions" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Questions" PRIMARY KEY,
    "ChangeSetId" TEXT NOT NULL,
    "Seq" INTEGER NOT NULL,
    "AskedBy" TEXT NOT NULL,
    "AskedAtTicks" INTEGER NOT NULL,
    "StatusAtAsk" TEXT NOT NULL,
    "Text" TEXT NOT NULL,
    "AnswerText" TEXT NULL,
    "AnswerError" TEXT NULL,
    "Model" TEXT NULL,
    "AnswerJson" TEXT NULL
);

CREATE UNIQUE INDEX "IX_Questions_ChangeSetId_Seq" ON "Questions" ("ChangeSetId", "Seq");

INSERT INTO "Schema" ("Id", "Version") VALUES (1, 8);
