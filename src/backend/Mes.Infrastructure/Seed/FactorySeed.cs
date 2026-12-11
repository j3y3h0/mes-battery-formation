using Mes.Application.Persistence;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Quality;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Seed;

/// <summary>
/// 가상 공장 기준정보(docs/business/FACTORY.md). 데모·테스트 공용. 이미 있으면 건너뛴다(멱등).
/// </summary>
public static class FactorySeed
{
    public const string Item = "CELL-P55";
    public const string FormationRecipe = "RCP-FORM-P55";

    public static IReadOnlyList<ReasonCode> ReasonCodes { get; } = new[]
    {
        new ReasonCode("DT-EQ-01", "DT-EQ", "충방전 채널 고장", ReasonCategory.Downtime),
        new ReasonCode("DT-EQ-02", "DT-EQ", "챔버 온도 이상", ReasonCategory.Downtime),
        new ReasonCode("DT-EQ-03", "DT-EQ", "프로브/지그 접촉 불량", ReasonCategory.Downtime),
        new ReasonCode("DT-MT-01", "DT-MT", "자재(트레이) 대기", ReasonCategory.Downtime),
        new ReasonCode("DT-MT-02", "DT-MT", "후공정 만재(배출 대기)", ReasonCategory.Downtime),
        new ReasonCode("DT-QA-01", "DT-QA", "품질 홀드 대기", ReasonCategory.Downtime),
        new ReasonCode("DT-CH-01", "DT-CH", "레시피 교체/인터록 조치", ReasonCategory.Downtime),
        new ReasonCode("DT-IT-01", "DT-IT", "통신 두절", ReasonCategory.Downtime),
        new ReasonCode("DT-PM-01", "DT-PM", "예방보전(계획)", ReasonCategory.Downtime, isPlanned: true),
        new ReasonCode("DT-PM-02", "DT-PM", "교육·회의(계획)", ReasonCategory.Downtime, isPlanned: true),
        new ReasonCode("DT-ETC-99", "DT-ETC", "기타(미분류)", ReasonCategory.Downtime, isUnclassified: true),
        new ReasonCode("DF-CAP-01", "DF-CAP", "용량 미달", ReasonCategory.Defect),
        new ReasonCode("DF-IR-01", "DF-IR", "내부저항 과대", ReasonCategory.Defect),
        new ReasonCode("DF-OCV-01", "DF-OCV", "OCV 이상/자가방전 과대", ReasonCategory.Defect),
        new ReasonCode("DF-APP-01", "DF-APP", "외관(파우치 손상·스웰링)", ReasonCategory.Defect),
        new ReasonCode("DF-GRD-NG", "DF-GRD", "그레이딩 NG", ReasonCategory.Defect),
    };

    public static IReadOnlyList<AlarmDefinition> AlarmDefinitions { get; } = new[]
    {
        new AlarmDefinition("CHG_OVERTEMP", AlarmSeverity.Critical, "챔버 과온", IsRootCause: true),
        new AlarmDefinition("CHG_COOLING_FAIL", AlarmSeverity.Critical, "냉각 이상", IsRootCause: true),
        new AlarmDefinition("CHG_CH_VOLT_DEV", AlarmSeverity.Warning, "채널 전압 편차"),
        new AlarmDefinition("CHG_CH_CURR_DEV", AlarmSeverity.Warning, "채널 전류 편차"),
        new AlarmDefinition("CHG_CONTACT_NG", AlarmSeverity.Warning, "채널 접촉 불량"),
        new AlarmDefinition("AGR_TEMP_DEV", AlarmSeverity.Warning, "에이징 랙 온도 편차"),
        new AlarmDefinition("OCV_PROBE_NG", AlarmSeverity.Warning, "OCV 프로브 접촉 불량"),
        new AlarmDefinition("GRD_JAM", AlarmSeverity.Warning, "분류기 걸림"),
        new AlarmDefinition("DOOR_OPEN", AlarmSeverity.Info, "도어 열림"),
        new AlarmDefinition("COMM_LOSS", AlarmSeverity.Critical, "설비 통신 두절", IsRootCause: true),
        new AlarmDefinition("INTERLOCK_REJECT", AlarmSeverity.Critical, "레시피 인터록 시작 거부"),
    };

    public static IReadOnlyList<Equipment> Equipment { get; } = new[]
    {
        new Equipment("CHG-01", "충방전기 1호", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5)),
        new Equipment("CHG-02", "충방전기 2호", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5)),
        new Equipment("CHG-03", "충방전기 3호", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5)),
        new Equipment("CHG-04", "충방전기 4호", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5)),
        new Equipment("AGR-01", "에이징 랙 1", EquipmentType.AgingRack, "F1", 300, TimeSpan.FromHours(72)),
        new Equipment("AGR-02", "에이징 랙 2", EquipmentType.AgingRack, "F1", 300, TimeSpan.FromHours(72)),
        new Equipment("OCV-01", "OCV/IR 측정기", EquipmentType.OcvIr, "F1", 1, TimeSpan.FromMinutes(3)),
        new Equipment("GRD-01", "그레이딩 분류기", EquipmentType.Grader, "F1", 1, TimeSpan.FromMinutes(4)),
        new Equipment("DEG-EXT", "디개싱(조립동 공용)", EquipmentType.External, "F1", 1, TimeSpan.FromMinutes(10)),
    };

    /// <summary>현장 단말 7대(설비 앞 1대씩). 단말 ID 는 설치 위치 기준.</summary>
    public static IReadOnlyList<(string Id, string EquipmentId, string Description)> Terminals { get; } = new[]
    {
        ("TERM-F1-CHG01", "CHG-01", "충방전기 1호 앞"), ("TERM-F1-CHG02", "CHG-02", "충방전기 2호 앞"),
        ("TERM-F1-CHG03", "CHG-03", "충방전기 3호 앞"), ("TERM-F1-CHG04", "CHG-04", "충방전기 4호 앞"),
        ("TERM-F1-AGR01", "AGR-01", "에이징 랙 앞"), ("TERM-F1-OCV01", "OCV-01", "OCV/IR 앞"), ("TERM-F1-GRD01", "GRD-01", "그레이더 앞"),
    };

    public static async Task EnsureSeededAsync(MesDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        if (await db.Items.AnyAsync(ct)) return;
        var routing = Routing.StandardFormation();
        db.Routings.Add(routing);
        db.Items.Add(new Item(Item, "파우치 NCM 55Ah", ItemType.Cell, routing.Code));
        db.Equipment.AddRange(Equipment.Select(Clone));
        db.ReasonCodes.AddRange(ReasonCodes.Select(r => new ReasonCode(r.Code, r.GroupCode, r.Name, r.Category, r.IsPlanned, r.IsUnclassified)));
        db.AlarmDefinitions.AddRange(AlarmDefinitions);

        var recipe = new Recipe(FormationRecipe, OperationCodes.Formation, Item);
        recipe.CreateDraft("maint.kim", now.AddDays(-30), "최초 등록", FormationRecipeParameters.StandardP55());
        recipe.Submit(1);
        recipe.Approve(1, "qa.lee", now.AddDays(-29));
        recipe.ClearDomainEvents();
        db.Recipes.Add(recipe);

        db.GradingCriteria.Add(Mes.Domain.Quality.GradingCriteria.P55V1(now.AddDays(-30)));
        db.SpcCharacteristics.Add(new SpcCharacteristic { Code = "IR@OCV-01", Measure = "IrMilliOhm", EquipmentId = "OCV-01", SubgroupSize = 5 });
        db.SpcCharacteristics.Add(new SpcCharacteristic { Code = "CAP@OCV-01", Measure = "CapacityAh", EquipmentId = "OCV-01", SubgroupSize = 5 });
        db.TerminalReleases.Add(new TerminalRelease { Version = "1.0.0", IsMinimum = true, IsLatest = false, DownloadUrl = "/downloads/terminal-1.0.0.zip", ReleaseNotes = "최초 배포", ReleasedAt = now.AddDays(-60) });
        db.TerminalReleases.Add(new TerminalRelease { Version = "1.2.0", IsMinimum = false, IsLatest = true, DownloadUrl = "/downloads/terminal-1.2.0.zip", ReleaseNotes = "비가동 사유 큰 버튼, 스캔 타임아웃 설정", ReleasedAt = now.AddDays(-5) });
        foreach (var (id, eq, desc) in Terminals)
            db.TerminalProfiles.Add(new TerminalProfile { TerminalId = id, LineCode = "F1", EquipmentId = eq, Description = desc, UpdatedAt = now, UpdatedBy = "system" });
        await db.SaveChangesAsync(ct);
    }

    private static Equipment Clone(Equipment e) => new(e.Id, e.Name, e.Type, e.LineCode, e.Capacity, e.IdealCycleTime);
}
