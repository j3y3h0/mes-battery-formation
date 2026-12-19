using Mes.Contracts;

namespace Mes.Application.Integration;

/// <summary>
/// MES → ERP 호출 추상화(26단계). 구현: HttpErpClient(Infrastructure), 테스트는 인프로세스 가상 ERP.
/// 실패 구분: 일시 장애(연결·타임아웃·5xx) = <see cref="ErpUnavailableException"/> → 재시도 대상,
/// 업무 거절(REJECTED) = 정상 응답의 ErpAck → 재시도해도 같으므로 실패 큐로(27단계).
/// </summary>
public interface IErpClient
{
    Task<ErpShipmentPage> GetShipmentsAsync(long cursor, CancellationToken ct = default);
    Task<ErpShipmentOrderDto?> GetShipmentAsync(string no, CancellationToken ct = default);
    Task<ErpWorkOrderPage> GetWorkOrdersAsync(long cursor, CancellationToken ct = default);
    Task<ErpAck> SendProductionReportAsync(ErpProductionReportDto report, CancellationToken ct = default);
    Task<ErpAck> SendInventoryMovementAsync(ErpInventoryMovementDto movement, CancellationToken ct = default);
    Task<IReadOnlyList<ErpStockDto>> GetStockAsync(string? itemCode, CancellationToken ct = default);
}

public sealed class ErpUnavailableException : Exception
{
    public ErpUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}
