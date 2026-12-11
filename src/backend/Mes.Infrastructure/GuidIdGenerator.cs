using Mes.Application.Abstractions;

namespace Mes.Infrastructure;

/// <summary>운영용 ID 생성기(비결정적이므로 순수 라이브러리 밖에 둔다 — 아키텍처 테스트 규칙).</summary>
public sealed class GuidIdGenerator : IIdGenerator
{
    public Guid NewId() => Guid.NewGuid();
}
