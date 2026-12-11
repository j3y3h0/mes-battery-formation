namespace Mes.Domain.Common;

public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

/// <summary>도메인 이벤트를 모으는 애그리거트 루트. 저장 시점에 디스패치/아웃박스로 넘어간다.</summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _events = new();

    public IReadOnlyList<IDomainEvent> DomainEvents => _events;

    protected void Raise(IDomainEvent e) => _events.Add(e);

    public void ClearDomainEvents() => _events.Clear();
}

public static class Guard
{
    public static string NotBlank(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException("validation", $"{name} 은(는) 비어 있을 수 없습니다.");
        return value.Trim();
    }

    public static T Positive<T>(T value, string name) where T : System.Numerics.INumber<T>
    {
        if (value <= T.Zero)
            throw new DomainException("validation", $"{name} 은(는) 0보다 커야 합니다.");
        return value;
    }

    public static T NotNegative<T>(T value, string name) where T : System.Numerics.INumber<T>
    {
        if (value < T.Zero)
            throw new DomainException("validation", $"{name} 은(는) 음수일 수 없습니다.");
        return value;
    }
}
