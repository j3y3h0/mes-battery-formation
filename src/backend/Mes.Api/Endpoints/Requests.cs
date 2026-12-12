using Mes.Application.MasterData;

namespace Mes.Api.Endpoints;

/// <param name="ReadOnly">true 면 읽기 전용 토큰(scope=mes.read, GET 만) — MCP 서버 등 자동화 도구용(TODO B-3).</param>
public sealed record LoginRequest(string UserId, string? Password = null, bool ReadOnly = false);
public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAt, string UserId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);
public sealed record MeResponse(string UserId, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);
public sealed record DemoUserDto(string UserId, string Name, IReadOnlyList<string> Roles);

public sealed record ReasonRequest(string Reason);
public sealed record NoteRequest(string Note);
public sealed record SplitRequest(int Qty);
public sealed record CorrectOutputRequest(int Good, int Defect, string Reason);
public sealed record StartOperationRequest(string OperationCode, string EquipmentId, string? RecipeCode, int? RecipeVersion);
public sealed record CompleteOperationRequest(string OperationCode, Dictionary<int, Dictionary<string, double>>? ValuesBySlot);
public sealed record GradeRequest(string EquipmentId);
public sealed record CellsRequest(List<string> CellIds, string Reason);
public sealed record ReworkRequest(string ToOperation);
public sealed record ScrapRequest(string ReasonCode);
public sealed record DowntimeReasonRequest(string ReasonCode, string? Comment);
public sealed record CreateRecipeRequest(string Code, string OperationCode, string ItemCode);
public sealed record DraftRequest(string ChangeNote, List<RecipeParameterDto>? Parameters);
public sealed record UpdateDraftRequest(List<RecipeParameterDto> Parameters);
public sealed record IdealCycleRequest(double Minutes, string Reason);
public sealed record SpcSampleRequest(List<double> Values, string? Source);
