namespace Mes.Domain.MasterData;

/// <summary>화성 라인 공정 코드. 라우팅 순서는 <see cref="Routing"/> 에서 정의한다.</summary>
public static class OperationCodes
{
    public const string Formation = "FORMATION";
    public const string Aging = "AGING";
    public const string Degas = "DEGAS";
    public const string OcvIr = "OCV_IR";
    public const string Grading = "GRADING";
}

public enum EquipmentType
{
    Charger = 1,
    AgingRack = 2,
    OcvIr = 3,
    Grader = 4,
    External = 9,
}

public enum ItemType
{
    Cell = 1,
    Tray = 2,
}

public enum ReasonCategory
{
    Defect = 1,
    Downtime = 2,
}
