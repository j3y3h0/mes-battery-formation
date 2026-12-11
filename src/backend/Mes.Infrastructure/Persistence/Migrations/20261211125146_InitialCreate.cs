using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Alarm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RaisedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastOccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Count = table.Column<int>(type: "int", nullable: false),
                    ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    AcknowledgedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ClearedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ActionBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ActionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alarm", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmDefinition",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Severity = table.Column<int>(type: "int", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsRootCause = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmDefinition", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "AuditLog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Actor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EntityType = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EntityKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    BeforeJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    AfterJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CorrelationId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ChangedFields = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Cell",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    WorkOrderNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RoutingCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LotNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    IsOnHold = table.Column<bool>(type: "bit", nullable: false),
                    HoldReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NextOperation = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastCompletedOperation = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReworkCount = table.Column<int>(type: "int", nullable: false),
                    Grade = table.Column<int>(type: "int", nullable: true),
                    GradingCriteriaVersion = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CurrentTrayId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Cell", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CellMeasurement",
                columns: table => new
                {
                    CellId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CapacityAh = table.Column<double>(type: "float", nullable: true),
                    Ocv0V = table.Column<double>(type: "float", nullable: true),
                    Ocv1V = table.Column<double>(type: "float", nullable: true),
                    IrMilliOhm = table.Column<double>(type: "float", nullable: true),
                    FormationEndAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OcvMeasuredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    PointCount = table.Column<int>(type: "int", nullable: false),
                    MaxTemperatureC = table.Column<float>(type: "real", nullable: true),
                    MinVoltageV = table.Column<float>(type: "real", nullable: true),
                    MaxVoltageV = table.Column<float>(type: "real", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CellMeasurement", x => x.CellId);
                });

            migrationBuilder.CreateTable(
                name: "DailyProductionSummary",
                columns: table => new
                {
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Cycles = table.Column<int>(type: "int", nullable: false),
                    GoodCycles = table.Column<int>(type: "int", nullable: false),
                    DowntimeEvents = table.Column<int>(type: "int", nullable: false),
                    DowntimeSeconds = table.Column<int>(type: "int", nullable: false),
                    NoReasonDowntimeSeconds = table.Column<int>(type: "int", nullable: false),
                    BuiltAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DailyProductionSummary", x => new { x.Day, x.EquipmentId });
                });

            migrationBuilder.CreateTable(
                name: "DowntimeEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Cause = table.Column<int>(type: "int", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    IsPlanned = table.Column<bool>(type: "bit", nullable: false),
                    IsUnclassifiedReason = table.Column<bool>(type: "bit", nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Comment = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsMicroStop = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DowntimeEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Equipment",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    LineCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Capacity = table.Column<int>(type: "int", nullable: false),
                    IdealCycleTime = table.Column<long>(type: "bigint", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Equipment", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EquipmentStatus",
                columns: table => new
                {
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Since = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastEventAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LoadedRecipeCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LoadedRecipeVersion = table.Column<int>(type: "int", nullable: true),
                    CycleCount = table.Column<long>(type: "bigint", nullable: false),
                    ActiveAlarmCount = table.Column<int>(type: "int", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentStatus", x => x.EquipmentId);
                });

            migrationBuilder.CreateTable(
                name: "GradingCriteria",
                columns: table => new
                {
                    Version = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EffectiveFrom = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    MinOcvV = table.Column<double>(type: "float", nullable: false),
                    MaxOcvV = table.Column<double>(type: "float", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Bands = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GradingCriteria", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "HoldRecommendation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CharacteristicCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Rule = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    FirstAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    DecidedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AffectedCells = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoldRecommendation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InventoryTransaction",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MovementKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WorkOrderNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReasonCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Actor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryTransaction", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Item",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    RoutingCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Item", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "MeasurementPoint",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CellId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VoltageV = table.Column<float>(type: "real", nullable: false),
                    CurrentA = table.Column<float>(type: "real", nullable: false),
                    TemperatureC = table.Column<float>(type: "real", nullable: false),
                    CapacityAh = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MeasurementPoint", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMessage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    MessageKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMessage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProcessedEquipmentEvent",
                columns: table => new
                {
                    IdempotencyKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedEquipmentEvent", x => x.IdempotencyKey);
                });

            migrationBuilder.CreateTable(
                name: "ProductionCount",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Total = table.Column<int>(type: "int", nullable: false),
                    Good = table.Column<int>(type: "int", nullable: false),
                    TrayId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductionCount", x => x.EventId);
                });

            migrationBuilder.CreateTable(
                name: "ReasonCode",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    GroupCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Category = table.Column<int>(type: "int", nullable: false),
                    IsPlanned = table.Column<bool>(type: "bit", nullable: false),
                    IsUnclassified = table.Column<bool>(type: "bit", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReasonCode", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "Recipe",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OperationCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recipe", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "Routing",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ReworkPaths = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Steps = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Routing", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "SpcCharacteristic",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Measure = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SubgroupSize = table.Column<int>(type: "int", nullable: false),
                    CenterX = table.Column<double>(type: "float", nullable: true),
                    UclX = table.Column<double>(type: "float", nullable: true),
                    LclX = table.Column<double>(type: "float", nullable: true),
                    CenterR = table.Column<double>(type: "float", nullable: true),
                    UclR = table.Column<double>(type: "float", nullable: true),
                    LclR = table.Column<double>(type: "float", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcCharacteristic", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "SpcSample",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CharacteristicCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ValuesCsv = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Mean = table.Column<double>(type: "float", nullable: false),
                    Range = table.Column<double>(type: "float", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Signals = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpcSample", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StockBalance",
                columns: table => new
                {
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockBalance", x => new { x.ItemCode, x.Location });
                });

            migrationBuilder.CreateTable(
                name: "TerminalRelease",
                columns: table => new
                {
                    Version = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsMinimum = table.Column<bool>(type: "bit", nullable: false),
                    IsLatest = table.Column<bool>(type: "bit", nullable: false),
                    DownloadUrl = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ReleaseNotes = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ReleasedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalRelease", x => x.Version);
                });

            migrationBuilder.CreateTable(
                name: "Tray",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Capacity = table.Column<int>(type: "int", nullable: false),
                    Location = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tray", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkOrder",
                columns: table => new
                {
                    No = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    ErpOrderNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ParentNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RoutingCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LineCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    PlannedQty = table.Column<int>(type: "int", nullable: false),
                    GoodQty = table.Column<int>(type: "int", nullable: false),
                    DefectQty = table.Column<int>(type: "int", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkOrder", x => x.No);
                });

            migrationBuilder.CreateTable(
                name: "CellHistory",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CellId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Seq = table.Column<int>(type: "int", nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    OperationCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TrayId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Slot = table.Column<int>(type: "int", nullable: true),
                    RecipeCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RecipeVersion = table.Column<int>(type: "int", nullable: true),
                    Actor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CellHistory", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CellHistory_Cell_CellId",
                        column: x => x.CellId,
                        principalTable: "Cell",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RecipeVersion",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RecipeCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ChangeNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ApprovedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RejectReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Parameters = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecipeVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecipeVersion_Recipe_RecipeCode",
                        column: x => x.RecipeCode,
                        principalTable: "Recipe",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TrayLoad",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TrayId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CellId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Slot = table.Column<int>(type: "int", nullable: false),
                    LoadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UnloadedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrayLoad", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TrayLoad_Tray_TrayId",
                        column: x => x.TrayId,
                        principalTable: "Tray",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Alarm_EquipmentId_Code_State",
                table: "Alarm",
                columns: new[] { "EquipmentId", "Code", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_Alarm_RaisedAt",
                table: "Alarm",
                column: "RaisedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_Actor",
                table: "AuditLog",
                column: "Actor");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_At",
                table: "AuditLog",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_EntityType_EntityKey",
                table: "AuditLog",
                columns: new[] { "EntityType", "EntityKey" });

            migrationBuilder.CreateIndex(
                name: "IX_Cell_Status_NextOperation",
                table: "Cell",
                columns: new[] { "Status", "NextOperation" });

            migrationBuilder.CreateIndex(
                name: "IX_Cell_WorkOrderNo",
                table: "Cell",
                column: "WorkOrderNo");

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_CellId_Seq",
                table: "CellHistory",
                columns: new[] { "CellId", "Seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_EquipmentId_At",
                table: "CellHistory",
                columns: new[] { "EquipmentId", "At" })
                .Annotation("SqlServer:Include", new[] { "CellId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_RecipeCode_RecipeVersion",
                table: "CellHistory",
                columns: new[] { "RecipeCode", "RecipeVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_TrayId_At",
                table: "CellHistory",
                columns: new[] { "TrayId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeEvent_EquipmentId_StartedAt",
                table: "DowntimeEvent",
                columns: new[] { "EquipmentId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DowntimeEvent_ReasonCode_IsMicroStop",
                table: "DowntimeEvent",
                columns: new[] { "ReasonCode", "IsMicroStop" });

            migrationBuilder.CreateIndex(
                name: "IX_GradingCriteria_ItemCode_EffectiveFrom",
                table: "GradingCriteria",
                columns: new[] { "ItemCode", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_HoldRecommendation_Status",
                table: "HoldRecommendation",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransaction_At",
                table: "InventoryTransaction",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransaction_ItemCode_Location",
                table: "InventoryTransaction",
                columns: new[] { "ItemCode", "Location" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryTransaction_MovementKey",
                table: "InventoryTransaction",
                column: "MovementKey");

            migrationBuilder.CreateIndex(
                name: "IX_MeasurementPoint_CellId_At",
                table: "MeasurementPoint",
                columns: new[] { "CellId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_MessageKey",
                table: "OutboxMessage",
                column: "MessageKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_Status_NextAttemptAt",
                table: "OutboxMessage",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedEquipmentEvent_ReceivedAt",
                table: "ProcessedEquipmentEvent",
                column: "ReceivedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ProductionCount_EquipmentId_At",
                table: "ProductionCount",
                columns: new[] { "EquipmentId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_ReasonCode_Category_GroupCode",
                table: "ReasonCode",
                columns: new[] { "Category", "GroupCode" });

            migrationBuilder.CreateIndex(
                name: "IX_RecipeVersion_RecipeCode_Version",
                table: "RecipeVersion",
                columns: new[] { "RecipeCode", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpcSample_CharacteristicCode_Id",
                table: "SpcSample",
                columns: new[] { "CharacteristicCode", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TrayLoad_CellId",
                table: "TrayLoad",
                column: "CellId");

            migrationBuilder.CreateIndex(
                name: "IX_TrayLoad_TrayId_UnloadedAt",
                table: "TrayLoad",
                columns: new[] { "TrayId", "UnloadedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrder_ErpOrderNo",
                table: "WorkOrder",
                column: "ErpOrderNo");

            migrationBuilder.CreateIndex(
                name: "IX_WorkOrder_Status",
                table: "WorkOrder",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Alarm");

            migrationBuilder.DropTable(
                name: "AlarmDefinition");

            migrationBuilder.DropTable(
                name: "AuditLog");

            migrationBuilder.DropTable(
                name: "CellHistory");

            migrationBuilder.DropTable(
                name: "CellMeasurement");

            migrationBuilder.DropTable(
                name: "DailyProductionSummary");

            migrationBuilder.DropTable(
                name: "DowntimeEvent");

            migrationBuilder.DropTable(
                name: "Equipment");

            migrationBuilder.DropTable(
                name: "EquipmentStatus");

            migrationBuilder.DropTable(
                name: "GradingCriteria");

            migrationBuilder.DropTable(
                name: "HoldRecommendation");

            migrationBuilder.DropTable(
                name: "InventoryTransaction");

            migrationBuilder.DropTable(
                name: "Item");

            migrationBuilder.DropTable(
                name: "MeasurementPoint");

            migrationBuilder.DropTable(
                name: "OutboxMessage");

            migrationBuilder.DropTable(
                name: "ProcessedEquipmentEvent");

            migrationBuilder.DropTable(
                name: "ProductionCount");

            migrationBuilder.DropTable(
                name: "ReasonCode");

            migrationBuilder.DropTable(
                name: "RecipeVersion");

            migrationBuilder.DropTable(
                name: "Routing");

            migrationBuilder.DropTable(
                name: "SpcCharacteristic");

            migrationBuilder.DropTable(
                name: "SpcSample");

            migrationBuilder.DropTable(
                name: "StockBalance");

            migrationBuilder.DropTable(
                name: "TerminalRelease");

            migrationBuilder.DropTable(
                name: "TrayLoad");

            migrationBuilder.DropTable(
                name: "WorkOrder");

            migrationBuilder.DropTable(
                name: "Cell");

            migrationBuilder.DropTable(
                name: "Recipe");

            migrationBuilder.DropTable(
                name: "Tray");
        }
    }
}
