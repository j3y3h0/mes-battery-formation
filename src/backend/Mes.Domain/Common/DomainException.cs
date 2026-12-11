namespace Mes.Domain.Common;

/// <summary>
/// 업무 규칙 위반. Code 는 API 의 ProblemDetails.type / 단말 메시지 매핑에 쓰인다.
/// </summary>
public class DomainException : Exception
{
    public DomainException(string code, string message) : base(message) => Code = code;

    public string Code { get; }
}

public sealed class NotFoundException : DomainException
{
    public NotFoundException(string entity, object key)
        : base("not_found", $"{entity} '{key}' 을(를) 찾을 수 없습니다.") { }
}
