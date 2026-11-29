CREATE TABLE dbo.ReferenceVersion (
    Singleton int NOT NULL CONSTRAINT PK_ReferenceVersion PRIMARY KEY CHECK (Singleton=1),
    SourceHash char(64) NOT NULL,
    AirportCount int NOT NULL CHECK (AirportCount>0),
    ImportedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
);
CREATE TABLE dbo.Airports (
    Id bigint NOT NULL CONSTRAINT PK_Airports PRIMARY KEY,
    Ident varchar(40) NOT NULL,
    AirportType varchar(30) NOT NULL,
    Name nvarchar(400) NOT NULL,
    Country varchar(8) NOT NULL,
    Region varchar(40) NOT NULL,
    Municipality nvarchar(300) NOT NULL,
    Iata varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Icao varchar(40) NOT NULL,
    Latitude decimal(24,18) NOT NULL CHECK (Latitude BETWEEN -90 AND 90),
    Longitude decimal(24,18) NOT NULL CHECK (Longitude BETWEEN -180 AND 180)
);
CREATE INDEX IX_Airports_Iata ON dbo.Airports(Iata) INCLUDE(AirportType,Name,Country,Ident) WHERE Iata<>'';
CREATE TABLE dbo.Interchanges (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_Interchanges PRIMARY KEY,
    Sender varchar(35) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Recipient varchar(35) COLLATE Latin1_General_100_BIN2 NOT NULL,
    ControlReference varchar(14) COLLATE Latin1_General_100_BIN2 NOT NULL,
    CanonicalHash char(64) NOT NULL,
    ReferenceHash char(64) NOT NULL,
    CreatedLocal datetime2 NOT NULL,
    SourceReceiptId uniqueidentifier NOT NULL,
    CONSTRAINT UQ_Interchanges_Control UNIQUE(Sender,ControlReference)
);
CREATE TABLE dbo.Shipments (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_Shipments PRIMARY KEY,
    InterchangeId uniqueidentifier NOT NULL REFERENCES dbo.Interchanges(Id),
    Ordinal int NOT NULL CHECK (Ordinal BETWEEN 0 AND 63),
    MessageReference varchar(14) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Document varchar(35) NOT NULL,
    IssuedLocal datetime2 NOT NULL,
    OriginId bigint NOT NULL REFERENCES dbo.Airports(Id),
    DestinationId bigint NOT NULL REFERENCES dbo.Airports(Id),
    Consignor nvarchar(70) NOT NULL,
    Consignee nvarchar(70) NOT NULL,
    DeclaredPackages int NOT NULL CHECK (DeclaredPackages BETWEEN 1 AND 3200000),
    CONSTRAINT UQ_Shipments_Ordinal UNIQUE(InterchangeId,Ordinal),
    CONSTRAINT UQ_Shipments_Reference UNIQUE(InterchangeId,MessageReference),
    CONSTRAINT CK_Shipments_Endpoints CHECK (OriginId<>DestinationId)
);
CREATE TABLE dbo.Goods (
    ShipmentId uniqueidentifier NOT NULL REFERENCES dbo.Shipments(Id),
    Ordinal int NOT NULL CHECK (Ordinal BETWEEN 0 AND 31),
    ItemNumber int NOT NULL CHECK (ItemNumber BETWEEN 1 AND 9999),
    Packages int NOT NULL CHECK (Packages BETWEEN 1 AND 100000),
    Packaging varchar(2) NOT NULL CHECK (Packaging='CT'),
    Description nvarchar(70) NOT NULL,
    GrossKg decimal(12,3) NOT NULL CHECK (GrossKg>0 AND GrossKg<=999999999),
    CONSTRAINT PK_Goods PRIMARY KEY(ShipmentId,Ordinal),
    CONSTRAINT UQ_Goods_Number UNIQUE(ShipmentId,ItemNumber)
);
CREATE TABLE dbo.Receipts (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_Receipts PRIMARY KEY,
    RequestKey varchar(80) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT UQ_Receipts_RequestKey UNIQUE,
    Format varchar(8) NOT NULL CHECK (Format IN ('edifact','json')),
    WireHash char(64) NOT NULL,
    RawPayload varbinary(max) NOT NULL CHECK (DATALENGTH(RawPayload)<=131072),
    CanonicalHash char(64) NULL,
    CanonicalJson nvarchar(max) NULL CHECK (CanonicalJson IS NULL OR ISJSON(CanonicalJson)=1),
    DiagnosticsJson nvarchar(max) NOT NULL CHECK (ISJSON(DiagnosticsJson)=1),
    State varchar(16) NOT NULL CHECK (State IN ('Accepted','Duplicate','Quarantined')),
    InterchangeId uniqueidentifier NULL REFERENCES dbo.Interchanges(Id),
    RecordedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    ReviewState varchar(16) NOT NULL DEFAULT 'Unreviewed' CHECK (ReviewState IN ('Unreviewed','Acknowledged')),
    ReviewedBy varchar(40) NULL,
    ReviewNote nvarchar(200) NULL,
    Version rowversion NOT NULL,
    CONSTRAINT CK_Receipts_Outcome CHECK ((State='Quarantined' AND InterchangeId IS NULL) OR (State IN ('Accepted','Duplicate') AND InterchangeId IS NOT NULL))
);
CREATE INDEX IX_Receipts_Recorded ON dbo.Receipts(RecordedAt DESC,Id) INCLUDE(State,RequestKey,WireHash,ReviewState);
CREATE TABLE dbo.Audit (
    Sequence bigint IDENTITY NOT NULL CONSTRAINT PK_Audit PRIMARY KEY,
    ReceiptId uniqueidentifier NOT NULL REFERENCES dbo.Receipts(Id),
    Action varchar(40) NOT NULL,
    Actor varchar(40) NOT NULL,
    Detail nvarchar(300) NOT NULL,
    RecordedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
);
CREATE TABLE dbo.SchemaVersion (Version int NOT NULL PRIMARY KEY CHECK(Version=1),ScriptHash char(64) NOT NULL);
GO
CREATE PROCEDURE dbo.RecordReceipt
    @Id uniqueidentifier,
    @RequestKey varchar(80),
    @Format varchar(8),
    @WireHash char(64),
    @RawPayload varbinary(max),
    @CanonicalHash char(64)=NULL,
    @CanonicalJson nvarchar(max)=NULL,
    @DiagnosticsJson nvarchar(max),
    @Valid bit,
    @ReferenceHash char(64)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @RequestKey='' OR @RequestKey COLLATE Latin1_General_100_BIN2 LIKE '%[^A-Za-z0-9_.:-]%'
        THROW 51000,'Invalid request key',1;
    IF @Format NOT IN ('edifact','json') OR DATALENGTH(@RawPayload)>131072
        THROW 51000,'Invalid wire envelope',1;
    IF LOWER(CONVERT(char(64),HASHBYTES('SHA2_256',@RawPayload),2))<>@WireHash
        THROW 51000,'Raw payload hash mismatch',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.ReferenceVersion WHERE SourceHash=@ReferenceHash)
        THROW 51000,'Reference snapshot differs from database',1;
    IF ISJSON(@DiagnosticsJson)<>1 THROW 51000,'Invalid diagnostics JSON',1;
    IF @CanonicalJson IS NOT NULL AND
        (ISJSON(@CanonicalJson)<>1 OR LOWER(CONVERT(char(64),HASHBYTES('SHA2_256',CONVERT(varchar(max),@CanonicalJson COLLATE Latin1_General_100_BIN2_UTF8)),2))<>@CanonicalHash)
        THROW 51000,'Canonical payload hash mismatch',1;
    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @lockResult int;
        DECLARE @resource nvarchar(255)='freight-request:'+CONVERT(char(64),HASHBYTES('SHA2_256',@RequestKey),2);
        EXEC @lockResult=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
        IF @lockResult<0 THROW 51003,'Request lock unavailable; retry the same key',1;
        DECLARE @existing uniqueidentifier,@existingHash char(64),@existingFormat varchar(8);
        SELECT @existing=Id,@existingHash=WireHash,@existingFormat=Format FROM dbo.Receipts WHERE RequestKey=@RequestKey;
        IF @existing IS NOT NULL
        BEGIN
            IF @existingHash<>@WireHash OR @existingFormat<>@Format THROW 51001,'Request key already identifies different wire content',1;
            COMMIT;
            SELECT @existing AS Id,CAST(1 AS bit) AS Replayed;
            RETURN;
        END;
        DECLARE @interchange uniqueidentifier=NULL,@state varchar(16)='Quarantined';
        IF @Valid=1
        BEGIN
            IF @CanonicalJson IS NULL OR JSON_VALUE(@CanonicalJson,'$.profile')<>'air-freight-iftmin-01b-v1'
                THROW 51000,'Missing canonical profile',1;
            DECLARE @sender varchar(35)=JSON_VALUE(@CanonicalJson,'$.sender');
            DECLARE @reference varchar(14)=JSON_VALUE(@CanonicalJson,'$.controlReference');
            DECLARE @businessHash char(64);
            SET @resource='freight-control:'+CONVERT(char(64),HASHBYTES('SHA2_256',@sender+':'+@reference),2);
            EXEC @lockResult=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
            IF @lockResult<0 THROW 51003,'Control reference lock unavailable; retry the same key',1;
            SELECT @interchange=Id,@businessHash=CanonicalHash FROM dbo.Interchanges WHERE Sender=@sender AND ControlReference=@reference;
            IF @interchange IS NOT NULL
            BEGIN
                IF @businessHash=@CanonicalHash SET @state='Duplicate';
                ELSE BEGIN
                    SET @interchange=NULL;
                    SET @DiagnosticsJson=N'[{"code":"CONTROL_REFERENCE_REUSE","message":"Sender/control reference already identifies different canonical content; use a new control reference after review","offset":0,"length":1,"segment":"UNB"}]';
                END;
            END
            ELSE
            BEGIN
                SET @interchange=NEWID(); SET @state='Accepted';
                INSERT dbo.Interchanges(Id,Sender,Recipient,ControlReference,CanonicalHash,ReferenceHash,CreatedLocal,SourceReceiptId)
                VALUES(@interchange,@sender,JSON_VALUE(@CanonicalJson,'$.recipient'),@reference,@CanonicalHash,@ReferenceHash,
                    CONVERT(datetime2,JSON_VALUE(@CanonicalJson,'$.created')+':00',126),@Id);
                DECLARE @messages TABLE(Ordinal int,Id uniqueidentifier,Body nvarchar(max),OriginId bigint,DestinationId bigint);
                INSERT @messages(Ordinal,Id,Body,OriginId,DestinationId)
                SELECT CONVERT(int,j.[key]),NEWID(),j.value,
                    (SELECT MIN(Id) FROM dbo.Airports WHERE Iata=JSON_VALUE(j.value,'$.origin') AND Iata<>'' HAVING COUNT(*)=1 AND MIN(AirportType) IN ('small_airport','medium_airport','large_airport')),
                    (SELECT MIN(Id) FROM dbo.Airports WHERE Iata=JSON_VALUE(j.value,'$.destination') AND Iata<>'' HAVING COUNT(*)=1 AND MIN(AirportType) IN ('small_airport','medium_airport','large_airport'))
                FROM OPENJSON(@CanonicalJson,'$.messages') j;
                IF (SELECT COUNT(*) FROM @messages) NOT BETWEEN 1 AND 64 OR EXISTS(SELECT 1 FROM @messages WHERE OriginId IS NULL OR DestinationId IS NULL)
                    THROW 51000,'Canonical message count or airport references invalid',1;
                INSERT dbo.Shipments(Id,InterchangeId,Ordinal,MessageReference,Document,IssuedLocal,OriginId,DestinationId,Consignor,Consignee,DeclaredPackages)
                SELECT Id,@interchange,Ordinal,JSON_VALUE(Body,'$.reference'),JSON_VALUE(Body,'$.document'),
                    CONVERT(datetime2,JSON_VALUE(Body,'$.issued')+':00',126),OriginId,DestinationId,
                    JSON_VALUE(Body,'$.consignor'),JSON_VALUE(Body,'$.consignee'),CONVERT(int,JSON_VALUE(Body,'$.declaredPackages')) FROM @messages;
                INSERT dbo.Goods(ShipmentId,Ordinal,ItemNumber,Packages,Packaging,Description,GrossKg)
                SELECT m.Id,CONVERT(int,g.[key]),CONVERT(int,JSON_VALUE(g.value,'$.number')),CONVERT(int,JSON_VALUE(g.value,'$.packages')),
                    JSON_VALUE(g.value,'$.packaging'),JSON_VALUE(g.value,'$.description'),CONVERT(decimal(12,3),JSON_VALUE(g.value,'$.grossKg'))
                FROM @messages m CROSS APPLY OPENJSON(m.Body,'$.goods') g;
                IF EXISTS(SELECT 1 FROM dbo.Shipments s WHERE s.InterchangeId=@interchange AND
                    (NOT EXISTS(SELECT 1 FROM dbo.Goods WHERE ShipmentId=s.Id) OR s.DeclaredPackages<>(SELECT SUM(Packages) FROM dbo.Goods WHERE ShipmentId=s.Id)))
                    THROW 51000,'Goods items do not reconcile with declared package count',1;
            END;
        END;
        INSERT dbo.Receipts(Id,RequestKey,Format,WireHash,RawPayload,CanonicalHash,CanonicalJson,DiagnosticsJson,State,InterchangeId)
        VALUES(@Id,@RequestKey,@Format,@WireHash,@RawPayload,@CanonicalHash,@CanonicalJson,@DiagnosticsJson,@state,@interchange);
        INSERT dbo.Audit(ReceiptId,Action,Actor,Detail) VALUES(@Id,'ReceiptRecorded','LOCAL_TEST_INGRESS',@state);
        COMMIT;
        SELECT @Id AS Id,CAST(0 AS bit) AS Replayed;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK;
        THROW;
    END CATCH;
END;
GO
CREATE PROCEDURE dbo.GetReceipt @Id uniqueidentifier AS
BEGIN
    SET NOCOUNT ON;
    SET TRANSACTION ISOLATION LEVEL SNAPSHOT;
    BEGIN TRANSACTION;
    SELECT * FROM dbo.Receipts WHERE Id=@Id;
    SELECT Sequence,Action,Actor,Detail,RecordedAt FROM dbo.Audit WHERE ReceiptId=@Id ORDER BY Sequence;
    COMMIT;
END;
GO
CREATE PROCEDURE dbo.ListReceipts AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) Id,RequestKey,Format,WireHash,CanonicalHash,State,InterchangeId,RecordedAt,ReviewState,ReviewedBy,ReviewNote,Version
    FROM dbo.Receipts ORDER BY RecordedAt DESC,Id;
END;
GO
CREATE PROCEDURE dbo.AcknowledgeQuarantine @Id uniqueidentifier,@ExpectedVersion binary(8),@Actor varchar(40),@Note nvarchar(200) AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @Actor NOT LIKE 'LOCAL[_]TEST[_]%' OR @Actor COLLATE Latin1_General_100_BIN2 LIKE '%[^A-Z0-9_]%' OR LEN(TRIM(@Note))=0
        THROW 51000,'A local test actor and nonempty note are required',1;
    BEGIN TRY
        BEGIN TRANSACTION;
        UPDATE dbo.Receipts SET ReviewState='Acknowledged',ReviewedBy=@Actor,ReviewNote=@Note
        WHERE Id=@Id AND Version=@ExpectedVersion AND State='Quarantined' AND ReviewState='Unreviewed';
        IF @@ROWCOUNT<>1 THROW 51002,'Quarantine version changed or receipt cannot be acknowledged',1;
        INSERT dbo.Audit(ReceiptId,Action,Actor,Detail) VALUES(@Id,'ReviewAcknowledged',@Actor,@Note);
        COMMIT;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK;
        THROW;
    END CATCH;
END;
GO
CREATE PROCEDURE dbo.FindAirport @Iata varchar(20) AS
BEGIN
    SET NOCOUNT ON;
    SELECT Id,Ident,AirportType,Name,Country,Region,Municipality,Iata,Icao,Latitude,Longitude
    FROM dbo.Airports WHERE Iata=@Iata AND Iata<>'' ORDER BY Id;
END;
GO
CREATE PROCEDURE dbo.ReadControlTotals AS
BEGIN
    SET NOCOUNT ON;
    SELECT (SELECT COUNT(*) FROM dbo.Receipts) AS Receipts,
           (SELECT COUNT(*) FROM dbo.Interchanges) AS Interchanges,
           (SELECT COUNT(*) FROM dbo.Shipments) AS Shipments,
           (SELECT COUNT(*) FROM dbo.Goods) AS Goods,
           (SELECT COUNT(*) FROM dbo.Receipts WHERE State='Quarantined') AS Quarantined,
           (SELECT COUNT(*) FROM dbo.Receipts WHERE State='Duplicate') AS Duplicates,
           (SELECT COUNT(*) FROM dbo.Airports) AS Airports,
           (SELECT SourceHash FROM dbo.ReferenceVersion) AS ReferenceHash;
END;
