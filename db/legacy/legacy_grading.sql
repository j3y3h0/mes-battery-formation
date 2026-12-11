/*
  ============================================================================
  [AS-IS 재현용] 레거시 등급 판정 모듈 — 개인 프로젝트 / 가상 공장
  ============================================================================
  이 스크립트는 25단계 '레거시 마이그레이션' 실습을 위해 **일부러 레거시 스타일로 작성**한 것이다.
  실제 회사 코드가 아니며, AS_IS.md AS-09(업무 규칙이 SP 에 흩어져 테스트 불가)의 전형적인 모습을 재현한다.

  흩어진 규칙(→ docs/MIGRATION.md 규칙 목록 R1~R7):
   - 용량 기준: SP_GRADE_CELL 안에 숫자로 박혀 있음
   - IR 기준: 별도 함수 FN_IR_LIMIT (그리고 '<' 로 비교)
   - 자가방전 K: 문자열 날짜 → DATEDIFF(day) 정수 일수, float 그대로 비교
   - OCV 범위: 하한만 검사(상한 검사 누락)
   - 작업지시 실적: SP_WO_RESULT 에서 C 등급을 불량으로 집계(재고는 FG-C 로 입고 → 실적과 재고 불일치)
   - 일보: 날짜를 문자열로 바꿔 비교(인덱스 무력화, 24단계 Q4 패턴)
  ============================================================================
*/
IF SCHEMA_ID('legacy') IS NULL EXEC ('CREATE SCHEMA legacy');
GO
IF OBJECT_ID('legacy.TB_CELL_MEAS') IS NULL
CREATE TABLE legacy.TB_CELL_MEAS (
    CELL_ID   varchar(20)  NOT NULL PRIMARY KEY,
    TRAY_ID   varchar(10)  NOT NULL,
    WO_NO     varchar(20)  NOT NULL,
    CAP       float        NULL,
    OCV0      float        NULL,
    OCV1      float        NULL,
    IR        float        NULL,
    OCV0_DT   varchar(19)  NULL,   -- 'yyyy-MM-dd HH:mm:ss' (KST, 설비 PC 시각)
    OCV1_DT   varchar(19)  NULL
);
GO
IF OBJECT_ID('legacy.TB_CELL') IS NULL
CREATE TABLE legacy.TB_CELL (
    CELL_ID   varchar(20)  NOT NULL PRIMARY KEY,
    WO_NO     varchar(20)  NOT NULL,
    GRADE     varchar(2)   NULL,
    NG_CODE   varchar(10)  NULL,
    GRADE_DT  varchar(19)  NULL
);
GO
IF OBJECT_ID('legacy.TB_WO') IS NULL
CREATE TABLE legacy.TB_WO (
    WO_NO     varchar(20)  NOT NULL PRIMARY KEY,
    GOOD_QTY  int          NOT NULL DEFAULT 0,
    NG_QTY    int          NOT NULL DEFAULT 0
);
GO
IF OBJECT_ID('legacy.TB_STOCK') IS NULL
CREATE TABLE legacy.TB_STOCK (
    LOC       varchar(10)  NOT NULL PRIMARY KEY,
    QTY       int          NOT NULL DEFAULT 0
);
GO

-- IR 상한(등급별). v1.2 에서 B 를 1.2 로 완화했다는 주석만 남아 있음.
CREATE OR ALTER FUNCTION legacy.FN_IR_LIMIT (@GRADE varchar(2))
RETURNS float
AS
BEGIN
    RETURN CASE @GRADE WHEN 'A' THEN 1.0 WHEN 'B' THEN 1.2 WHEN 'C' THEN 1.5 ELSE 0 END;
END
GO

-- 작업지시 실적 반영. (C 는 '양품 아님'으로 집계 — 그레이딩 SP 의 재고 처리와 다름)
CREATE OR ALTER PROCEDURE legacy.SP_WO_RESULT
    @WO_NO varchar(20),
    @GRADE varchar(2)
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM legacy.TB_WO WHERE WO_NO = @WO_NO)
        INSERT INTO legacy.TB_WO (WO_NO) VALUES (@WO_NO);
    IF @GRADE IN ('A', 'B')
        UPDATE legacy.TB_WO SET GOOD_QTY = GOOD_QTY + 1 WHERE WO_NO = @WO_NO;
    ELSE
        UPDATE legacy.TB_WO SET NG_QTY = NG_QTY + 1 WHERE WO_NO = @WO_NO;
END
GO

-- 셀 1개 등급 판정 + 재고 + 실적
CREATE OR ALTER PROCEDURE legacy.SP_GRADE_CELL
    @CELL_ID varchar(20)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @CAP float, @OCV0 float, @OCV1 float, @IR float, @D0 varchar(19), @D1 varchar(19), @WO varchar(20);
    DECLARE @DAYS int, @K float, @GRADE varchar(2), @NG varchar(10);

    SELECT @CAP = CAP, @OCV0 = OCV0, @OCV1 = OCV1, @IR = IR, @D0 = OCV0_DT, @D1 = OCV1_DT, @WO = WO_NO
    FROM legacy.TB_CELL_MEAS WHERE CELL_ID = @CELL_ID;

    IF @CAP IS NULL OR @OCV0 IS NULL OR @OCV1 IS NULL OR @IR IS NULL
    BEGIN
        SET @GRADE = 'NG'; SET @NG = 'NO_DATA';
    END
    ELSE IF @OCV1 < 3.60   -- 상한(3.75) 검사는 없음
    BEGIN
        SET @GRADE = 'NG'; SET @NG = 'OCV';
    END
    ELSE
    BEGIN
        SET @DAYS = DATEDIFF(day, CONVERT(datetime, @D0, 120), CONVERT(datetime, @D1, 120));
        IF @DAYS <= 0 SET @DAYS = 1;
        SET @K = (@OCV0 - @OCV1) * 1000.0 / @DAYS;

        IF @CAP >= 55.0 AND @IR < legacy.FN_IR_LIMIT('A') AND @K <= 1.0
            SET @GRADE = 'A';
        ELSE IF @CAP >= 54.0 AND @IR < legacy.FN_IR_LIMIT('B') AND @K <= 2.0
            SET @GRADE = 'B';
        ELSE IF @CAP >= 53.0 AND @IR < legacy.FN_IR_LIMIT('C') AND @K <= 3.0
            SET @GRADE = 'C';
        ELSE
        BEGIN
            SET @GRADE = 'NG'; SET @NG = 'GRADE';
        END
    END

    IF EXISTS (SELECT 1 FROM legacy.TB_CELL WHERE CELL_ID = @CELL_ID)
        UPDATE legacy.TB_CELL SET GRADE = @GRADE, NG_CODE = @NG, GRADE_DT = @D1 WHERE CELL_ID = @CELL_ID;
    ELSE
        INSERT INTO legacy.TB_CELL (CELL_ID, WO_NO, GRADE, NG_CODE, GRADE_DT) VALUES (@CELL_ID, @WO, @GRADE, @NG, @D1);

    DECLARE @LOC varchar(10) = CASE WHEN @GRADE = 'NG' THEN 'SCRAP' ELSE 'FG-' + @GRADE END;
    IF NOT EXISTS (SELECT 1 FROM legacy.TB_STOCK WHERE LOC = @LOC) INSERT INTO legacy.TB_STOCK (LOC) VALUES (@LOC);
    UPDATE legacy.TB_STOCK SET QTY = QTY + 1 WHERE LOC = @LOC;

    EXEC legacy.SP_WO_RESULT @WO, @GRADE;
END
GO

-- 트레이 단위 판정(커서)
CREATE OR ALTER PROCEDURE legacy.SP_GRADE_TRAY
    @TRAY_ID varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @CELL varchar(20);
    DECLARE C CURSOR LOCAL FAST_FORWARD FOR SELECT CELL_ID FROM legacy.TB_CELL_MEAS WHERE TRAY_ID = @TRAY_ID ORDER BY CELL_ID;
    OPEN C;
    FETCH NEXT FROM C INTO @CELL;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        EXEC legacy.SP_GRADE_CELL @CELL;
        FETCH NEXT FROM C INTO @CELL;
    END
    CLOSE C;
    DEALLOCATE C;
END
GO

-- 일보(등급별 수량). @YMD = 'yyyyMMdd'. 날짜 문자열 비교.
CREATE OR ALTER PROCEDURE legacy.SP_GRADE_DAILY_RPT
    @YMD varchar(8)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT GRADE, COUNT(*) AS QTY
    FROM legacy.TB_CELL
    WHERE CONVERT(varchar(8), CONVERT(datetime, GRADE_DT, 120), 112) = @YMD
    GROUP BY GRADE
    ORDER BY GRADE;
END
GO
