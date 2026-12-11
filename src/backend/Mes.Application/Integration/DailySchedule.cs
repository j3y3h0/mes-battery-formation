namespace Mes.Application.Integration;

/// <summary>
/// "하루 한 번, 공장 현지 시각 HH:mm 이후 첫 확인 때" 실행 판단(재고 대사 등). 마지막 실행일은 DB(IntegrationState)에 둔다 →
/// 재시작·여러 번 확인해도 하루 한 번, 서버가 그 시각에 꺼져 있었으면 켜진 뒤 바로 실행(놓친 날 보충).
/// </summary>
public static class DailySchedule
{
    public static readonly TimeSpan FactoryOffset = TimeSpan.FromHours(9); // KST (FACTORY.md)

    public static DateOnly LocalDay(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(FactoryOffset).DateTime);

    public static bool IsDue(DateTimeOffset now, TimeOnly atLocal, DateOnly? lastRunDay)
    {
        var local = now.ToOffset(FactoryOffset);
        var today = DateOnly.FromDateTime(local.DateTime);
        return TimeOnly.FromDateTime(local.DateTime) >= atLocal && (lastRunDay is null || lastRunDay < today);
    }
}
