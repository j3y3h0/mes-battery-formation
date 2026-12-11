namespace Mes.Application.Abstractions;

/// <summary>테스트용 순차 ID.</summary>
public sealed class SequentialIdGenerator : IIdGenerator
{
    private int _n;
    public Guid NewId() => new(Interlocked.Increment(ref _n), 0, 0, new byte[8]);
}
