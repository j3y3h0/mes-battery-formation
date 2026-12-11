/*
  개인 프로젝트 / 가상 공장 — MeasurementPoint 월 단위 파티셔닝(23단계, docs/db/PARTITIONING.md).
  EF 마이그레이션 '이후' 운영 스크립트로 적용한다(파티션은 EF 모델 밖의 물리 설계).
  배치 구분자: 줄 단독 'GO' (sqlcmd / 테스트 러너가 나눠 실행).

  - pf_MeasurementMonth : datetimeoffset RANGE RIGHT, 월 경계(UTC 1일 00:00)
  - 클러스터드 PK (Id, At) 와 IX (CellId, At) 를 파티션 스킴에 '정렬' (SWITCH 전제)
  - PAGE 압축 (실측 근거: docs/perf/MEASUREMENT_INGEST.md 의 행당 크기)
  - 보관 정책: SWITCH OUT → 스테이징(아카이브) → TRUNCATE → MERGE (행 단위 DELETE 없음)
*/
CREATE OR ALTER PROCEDURE dbo.usp_MeasurementPartition_Setup
    @FromMonth date,
    @Months    int
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF EXISTS (SELECT 1 FROM sys.partition_functions WHERE name = 'pf_MeasurementMonth') RETURN; -- 멱등

    DECLARE @list nvarchar(max) = N'', @i int = 0;
    WHILE @i < @Months
    BEGIN
        SET @list += CASE WHEN @i > 0 THEN N',' ELSE N'' END
                   + N'''' + CONVERT(nvarchar(10), DATEADD(month, @i, DATEFROMPARTS(YEAR(@FromMonth), MONTH(@FromMonth), 1)), 23) + N'T00:00:00+00:00''';
        SET @i += 1;
    END;
    EXEC (N'CREATE PARTITION FUNCTION pf_MeasurementMonth (datetimeoffset(7)) AS RANGE RIGHT FOR VALUES (' + @list + N')');
    EXEC (N'CREATE PARTITION SCHEME ps_MeasurementMonth AS PARTITION pf_MeasurementMonth ALL TO ([PRIMARY])');

    BEGIN TRAN;
    ALTER TABLE dbo.MeasurementPoint DROP CONSTRAINT PK_MeasurementPoint;
    DROP INDEX IF EXISTS IX_MeasurementPoint_CellId_At ON dbo.MeasurementPoint;
    ALTER TABLE dbo.MeasurementPoint ADD CONSTRAINT PK_MeasurementPoint
        PRIMARY KEY CLUSTERED (Id, [At]) WITH (DATA_COMPRESSION = PAGE) ON ps_MeasurementMonth([At]);
    CREATE INDEX IX_MeasurementPoint_CellId_At ON dbo.MeasurementPoint (CellId, [At])
        WITH (DATA_COMPRESSION = PAGE) ON ps_MeasurementMonth([At]);
    COMMIT;
END
GO

/* 매월 미리 다음 달 경계를 만든다(빈 파티션 분할 = 메타데이터 작업, 데이터 이동 없음). */
CREATE OR ALTER PROCEDURE dbo.usp_MeasurementPartition_SplitMonth
    @Month date
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @b datetimeoffset(7) = CAST(DATEFROMPARTS(YEAR(@Month), MONTH(@Month), 1) AS datetimeoffset(7));
    IF EXISTS (SELECT 1 FROM sys.partition_range_values v JOIN sys.partition_functions f ON f.function_id = v.function_id
               WHERE f.name = 'pf_MeasurementMonth' AND CAST(v.value AS datetimeoffset(7)) = @b) RETURN;
    ALTER PARTITION SCHEME ps_MeasurementMonth NEXT USED [PRIMARY];
    ALTER PARTITION FUNCTION pf_MeasurementMonth() SPLIT RANGE (@b);
END
GO

/*
  한 달치를 스테이징 테이블로 SWITCH OUT(메타데이터 작업, 수 ms) 하고 옮긴 행 수를 돌려준다.
  호출자는 스테이징을 아카이브(FileMeasurementArchive)한 뒤 @Truncate=1 로 다시 호출하거나 직접 TRUNCATE.
  마지막에 그 달의 하한 경계를 MERGE 해 빈 파티션을 없앤다.
*/
CREATE OR ALTER PROCEDURE dbo.usp_MeasurementPartition_SwitchOut
    @Month    date,
    @Truncate bit = 1,
    @Moved    bigint = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @b datetimeoffset(7) = CAST(DATEFROMPARTS(YEAR(@Month), MONTH(@Month), 1) AS datetimeoffset(7));
    DECLARE @p int = $PARTITION.pf_MeasurementMonth(@b);

    IF OBJECT_ID('dbo.MeasurementPoint_Switch') IS NULL
    BEGIN
        CREATE TABLE dbo.MeasurementPoint_Switch (
            Id bigint IDENTITY(1,1) NOT NULL,
            CellId nvarchar(200) NOT NULL,
            EquipmentId nvarchar(200) NOT NULL,
            [At] datetimeoffset(7) NOT NULL,
            VoltageV real NOT NULL,
            CurrentA real NOT NULL,
            TemperatureC real NOT NULL,
            CapacityAh real NOT NULL,
            CONSTRAINT PK_MeasurementPoint_Switch PRIMARY KEY CLUSTERED (Id, [At]) WITH (DATA_COMPRESSION = PAGE)
        ) ON [PRIMARY];
        CREATE INDEX IX_MeasurementPoint_Switch_CellId_At ON dbo.MeasurementPoint_Switch (CellId, [At]) WITH (DATA_COMPRESSION = PAGE);
    END;

    IF EXISTS (SELECT 1 FROM dbo.MeasurementPoint_Switch)
        THROW 50001, N'스테이징에 아카이브되지 않은 데이터가 남아 있다(먼저 아카이브 후 TRUNCATE).', 1;

    BEGIN TRAN;
    ALTER TABLE dbo.MeasurementPoint SWITCH PARTITION @p TO dbo.MeasurementPoint_Switch;
    SELECT @Moved = COUNT_BIG(*) FROM dbo.MeasurementPoint_Switch;
    IF @Truncate = 1 TRUNCATE TABLE dbo.MeasurementPoint_Switch;
    IF EXISTS (SELECT 1 FROM sys.partition_range_values v JOIN sys.partition_functions f ON f.function_id = v.function_id
               WHERE f.name = 'pf_MeasurementMonth' AND CAST(v.value AS datetimeoffset(7)) = @b)
        ALTER PARTITION FUNCTION pf_MeasurementMonth() MERGE RANGE (@b);
    COMMIT;
    SELECT @Moved AS Moved;
END
GO
