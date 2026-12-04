-- CreateTable
CREATE TABLE "Sectors" (
    "Id" SERIAL NOT NULL,
    "Name" TEXT NOT NULL,
    "NormalizedName" TEXT NOT NULL,
    "IsAdmin" BOOLEAN NOT NULL,
    "Order" INTEGER NOT NULL,

    CONSTRAINT "Sectors_pkey" PRIMARY KEY ("Id")
);

-- CreateTable
CREATE TABLE "People" (
    "Id" SERIAL NOT NULL,
    "FullName" TEXT NOT NULL,
    "Nickname" TEXT,
    "Extension" TEXT,
    "MachineId" TEXT NOT NULL,
    "MacAddress" TEXT NOT NULL,
    "MachineGuid" TEXT,
    "LastIpAddress" TEXT,
    "HostName" TEXT,
    "LastSeenAt" TIMESTAMPTZ,
    "SectorId" INTEGER NOT NULL,
    "IsManager" BOOLEAN NOT NULL DEFAULT false,
    "ClientUninstalled" BOOLEAN NOT NULL DEFAULT false,
    "IsActive" BOOLEAN NOT NULL DEFAULT true,
    "CreatedAt" TIMESTAMPTZ NOT NULL,
    "UpdatedAt" TIMESTAMPTZ NOT NULL,

    CONSTRAINT "People_pkey" PRIMARY KEY ("Id")
);

-- CreateTable
CREATE TABLE "MessageTemplates" (
    "Id" SERIAL NOT NULL,
    "Code" TEXT NOT NULL,
    "Title" TEXT NOT NULL,
    "Body" TEXT NOT NULL,
    "BackgroundHex" TEXT NOT NULL,
    "ResponsesJson" TEXT NOT NULL,
    "IsActive" BOOLEAN NOT NULL DEFAULT true,

    CONSTRAINT "MessageTemplates_pkey" PRIMARY KEY ("Id")
);

-- CreateTable
CREATE TABLE "Calls" (
    "Id" SERIAL NOT NULL,
    "FromPersonId" INTEGER NOT NULL,
    "ToPersonId" INTEGER NOT NULL,
    "MessageTitle" TEXT NOT NULL,
    "MessageBody" TEXT NOT NULL,
    "BackgroundHex" TEXT NOT NULL,
    "ResponsesJson" TEXT NOT NULL,
    "ResponseText" TEXT,
    "ParentCallId" INTEGER,
    "ResponderPersonId" INTEGER,
    "SentAt" TIMESTAMPTZ NOT NULL,
    "DeliveredAt" TIMESTAMPTZ,
    "SeenAt" TIMESTAMPTZ,

    CONSTRAINT "Calls_pkey" PRIMARY KEY ("Id")
);

-- CreateTable
CREATE TABLE "AppReleases" (
    "Id" SERIAL NOT NULL,
    "App" TEXT NOT NULL,
    "Version" TEXT NOT NULL,
    "PackagePath" TEXT NOT NULL,
    "PackageSha256" TEXT NOT NULL,
    "UpdatedAt" TIMESTAMPTZ NOT NULL,

    CONSTRAINT "AppReleases_pkey" PRIMARY KEY ("Id")
);

-- CreateIndex
CREATE UNIQUE INDEX "IX_Sectors_NormalizedName" ON "Sectors"("NormalizedName");

-- CreateIndex
CREATE UNIQUE INDEX "IX_People_MachineId" ON "People"("MachineId");

-- CreateIndex
CREATE INDEX "IX_People_MacAddress" ON "People"("MacAddress");

-- CreateIndex
CREATE INDEX "IX_People_MachineGuid" ON "People"("MachineGuid");

-- CreateIndex
CREATE UNIQUE INDEX "IX_MessageTemplates_Code" ON "MessageTemplates"("Code");

-- CreateIndex
CREATE INDEX "IX_Calls_FromPersonId" ON "Calls"("FromPersonId");

-- CreateIndex
CREATE INDEX "IX_Calls_ToPersonId" ON "Calls"("ToPersonId");

-- CreateIndex
CREATE INDEX "IX_Calls_ParentCallId" ON "Calls"("ParentCallId");

-- CreateIndex
CREATE UNIQUE INDEX "IX_AppReleases_App" ON "AppReleases"("App");

-- AddForeignKey
ALTER TABLE "People" ADD CONSTRAINT "People_SectorId_fkey" FOREIGN KEY ("SectorId") REFERENCES "Sectors"("Id") ON DELETE CASCADE ON UPDATE CASCADE;

-- AddForeignKey
ALTER TABLE "Calls" ADD CONSTRAINT "Calls_FromPersonId_fkey" FOREIGN KEY ("FromPersonId") REFERENCES "People"("Id") ON DELETE RESTRICT ON UPDATE CASCADE;

-- AddForeignKey
ALTER TABLE "Calls" ADD CONSTRAINT "Calls_ToPersonId_fkey" FOREIGN KEY ("ToPersonId") REFERENCES "People"("Id") ON DELETE RESTRICT ON UPDATE CASCADE;

-- AddForeignKey
ALTER TABLE "Calls" ADD CONSTRAINT "Calls_ParentCallId_fkey" FOREIGN KEY ("ParentCallId") REFERENCES "Calls"("Id") ON DELETE RESTRICT ON UPDATE CASCADE;
