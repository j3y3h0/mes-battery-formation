namespace Mes.Application.Abstractions;

/// <summary>테스트용 순차 ID.</summary>
/// <summary>결정적 ID(테스트·데모 시뮬레이션). space 로 생성기마다 다른 구간을 써서, 같은 DB 에 두 생성기가 쓰더라도 충돌하지 않게 한다(34단계).</summary>
public sealed class SequentialIdGenerator(short space = 0) : IIdGenerator
{
    private int _n;
    public Guid NewId() => new(Interlocked.Increment(ref _n), space, 0, new byte[8]);
}
