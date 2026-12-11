using Mes.Application.Integration;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Mes.Api.Errors;

/// <summary>
/// 예외 → RFC 7807 ProblemDetails. 화면·단말·수집기가 상태 코드와 code 로 분기한다.
///  403 권한 없음 / 404 없음 / 409 동시 수정·중복 / 422 업무 규칙 위반(code = DomainException.Code) / 503 ERP 장애 / 500 그 밖(traceId)
/// 수집기는 404·422·409 를 '시작 거부'로, 그 밖 4xx 는 실패 큐로, 5xx 는 재시도로 처리한다(19·20단계).
/// </summary>
public sealed class ProblemMapping : IExceptionHandler
{
    private readonly IProblemDetailsService _problems;
    private readonly ILogger<ProblemMapping> _log;

    public ProblemMapping(IProblemDetailsService problems, ILogger<ProblemMapping> log)
    {
        _problems = problems;
        _log = log;
    }

    public static (int Status, string Code, string Title) Classify(Exception e) => e switch
    {
        ForbiddenException => (403, "forbidden", "권한이 없습니다"),
        NotFoundException => (404, "not_found", "대상을 찾을 수 없습니다"),
        DbUpdateConcurrencyException => (409, "concurrency", "다른 사용자가 먼저 수정했습니다. 새로 고친 뒤 다시 시도하세요"),
        DbUpdateException => (409, "conflict", "중복되거나 충돌하는 데이터입니다"),
        DomainException d => (422, d.Code, "업무 규칙 위반"),
        ErpUnavailableException => (503, "erp_unavailable", "ERP 에 연결할 수 없습니다"),
        BadHttpRequestException or ArgumentException or System.Text.Json.JsonException => (400, "bad_request", "요청 형식이 잘못되었습니다"),
        _ => (500, "internal", "서버 오류"),
    };

    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception e, CancellationToken ct)
    {
        var (status, code, title) = Classify(e);
        if (status == 500) _log.LogError(e, "처리되지 않은 예외");
        else _log.LogInformation("요청 거절 {Status} {Code}: {Message}", status, code, e.Message);
        http.Response.StatusCode = status;
        var pd = new ProblemDetails
        {
            Status = status,
            Title = title,
            Type = "https://mes-formation.local/errors/" + code,
            Detail = status == 500 ? "관리자에게 traceId 를 알려 주세요." : e.Message,
            Instance = http.Request.Path,
        };
        pd.Extensions["code"] = code;
        pd.Extensions["traceId"] = System.Diagnostics.Activity.Current?.Id ?? http.TraceIdentifier; // 요청 로그의 TraceId 와 같은 값(32단계)
        return await _problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = pd, Exception = e });
    }
}
