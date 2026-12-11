namespace Mes.Contracts;

/// <summary>ERP → MES 작업지시(생산오더) 발행. docs/ERP_INTERFACE.md IF-01.</summary>
public sealed record ErpWorkOrderDto(string ErpOrderNo, string ItemCode, int Quantity, DateOnly DueDate, string LineCode, string Status);

/// <summary>MES → ERP 생산 실적. IF-02. MessageId 는 멱등 키.</summary>
public sealed record ErpProductionReportDto(string MessageId, string ErpOrderNo, string WorkOrderNo, string ItemCode,
    int GoodQty, int DefectQty, IReadOnlyDictionary<string, int> GoodByGrade, DateTimeOffset ReportedAt);

/// <summary>MES → ERP 재고 이동. IF-03.</summary>
public sealed record ErpInventoryMovementDto(string MessageId, string MovementType, string ItemCode, int Quantity,
    string FromLocation, string ToLocation, DateTimeOffset At, string? ErpOrderNo);

/// <summary>ERP 재고 조회 응답. IF-04 (대사용).</summary>
public sealed record ErpStockDto(string ItemCode, string Location, int Quantity);

public sealed record ErpAck(string MessageId, string Status, string? ErrorCode = null, string? ErrorMessage = null);

/// <summary>IF-01 응답: 커서 이후 바뀐 오더 + 다음 커서.</summary>
public sealed record ErpWorkOrderPage(IReadOnlyList<ErpWorkOrderDto> Orders, long NextCursor);
