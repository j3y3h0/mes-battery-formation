using Mes.Domain.Common;

namespace Mes.Domain.MasterData;

/// <summary>공정 순서. 순번은 1부터 연속. 리워크 허용 구간을 함께 정의한다.</summary>
public sealed class Routing
{
    private readonly List<RoutingStep> _steps = new();

    private Routing() { Code = ""; }

    public Routing(string code, IEnumerable<RoutingStep> steps, IEnumerable<(string From, string To)>? reworkPaths = null)
    {
        Code = Item.ValidateCode(code);
        _steps.AddRange(steps.OrderBy(s => s.Sequence));
        if (_steps.Count == 0)
            throw new DomainException("routing_empty", "라우팅에 공정이 하나 이상 필요합니다.");
        for (var i = 0; i < _steps.Count; i++)
        {
            if (_steps[i].Sequence != i + 1)
                throw new DomainException("routing_sequence", "라우팅 순번은 1부터 연속이어야 합니다.");
        }
        if (_steps.Select(s => s.OperationCode).Distinct().Count() != _steps.Count)
            throw new DomainException("routing_duplicate", "라우팅에 같은 공정이 두 번 있습니다.");
        foreach (var (from, to) in reworkPaths ?? Enumerable.Empty<(string, string)>())
        {
            var f = IndexOf(from);
            var t = IndexOf(to);
            if (f < 0 || t < 0 || t >= f)
                throw new DomainException("routing_rework", $"리워크 경로 {from}→{to} 는 뒤 공정에서 앞 공정으로만 가능합니다.");
            ReworkPaths.Add(new ReworkPath(from, to));
        }
    }

    public string Code { get; private set; }
    public IReadOnlyList<RoutingStep> Steps => _steps;
    public List<ReworkPath> ReworkPaths { get; private set; } = new();

    public RoutingStep First => _steps[0];

    public int IndexOf(string operationCode) => _steps.FindIndex(s => s.OperationCode == operationCode);

    public RoutingStep? Next(string operationCode)
    {
        var i = IndexOf(operationCode);
        if (i < 0) throw new DomainException("routing_unknown_op", $"라우팅 {Code} 에 공정 {operationCode} 가 없습니다.");
        return i + 1 < _steps.Count ? _steps[i + 1] : null;
    }

    public bool IsLast(string operationCode) => IndexOf(operationCode) == _steps.Count - 1;

    public bool CanRework(string from, string to) => ReworkPaths.Any(p => p.From == from && p.To == to);

    /// <summary>표준 화성 라우팅: FORMATION → AGING → DEGAS → OCV_IR → GRADING, 리워크 OCV_IR → FORMATION.</summary>
    public static Routing StandardFormation() => new(
        "RT-FORM-STD",
        new[]
        {
            new RoutingStep(1, OperationCodes.Formation, EquipmentType.Charger, requiresRecipe: true),
            new RoutingStep(2, OperationCodes.Aging, EquipmentType.AgingRack, requiresRecipe: false),
            new RoutingStep(3, OperationCodes.Degas, EquipmentType.External, requiresRecipe: false),
            new RoutingStep(4, OperationCodes.OcvIr, EquipmentType.OcvIr, requiresRecipe: false),
            new RoutingStep(5, OperationCodes.Grading, EquipmentType.Grader, requiresRecipe: false),
        },
        new[] { (OperationCodes.OcvIr, OperationCodes.Formation) });
}

public sealed record RoutingStep
{
    private RoutingStep() { OperationCode = ""; }

    public RoutingStep(int sequence, string operationCode, EquipmentType equipmentType, bool requiresRecipe)
    {
        Sequence = Guard.Positive(sequence, "순번");
        OperationCode = Guard.NotBlank(operationCode, "공정");
        EquipmentType = equipmentType;
        RequiresRecipe = requiresRecipe;
    }

    public int Sequence { get; private set; }
    public string OperationCode { get; private set; }
    public EquipmentType EquipmentType { get; private set; }
    public bool RequiresRecipe { get; private set; }
}

public sealed record ReworkPath(string From, string To);
