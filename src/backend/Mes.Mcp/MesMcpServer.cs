using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Mes.Mcp;

/// <summary>MCP 서버 구성. 도구 = <see cref="MesQueryTools"/> 의 [McpServerTool] 메서드 전부(조회 전용).</summary>
public static class MesMcpServer
{
    public const string Instructions =
        "MES(가상 2차전지 화성 공장) 조회 전용 도구입니다. 모든 응답은 sentences(문장 + evidence 근거)와 data(API 원본)를 담습니다. " +
        "답할 때 숫자는 evidence 에 있는 값만 쓰고, 원인 후보는 상관이지 원인이 아니라고 함께 말하세요. " +
        "시각은 ISO 8601, 공장 시간은 KST(+09:00), 생산일은 KST 08:00 에 시작합니다. " +
        "홀드·레시피 변경·권고 승인 같은 조치는 이 도구로 할 수 없고, 사람이 MES 화면에서 기존 승인 흐름으로 합니다.";

    public static IReadOnlyList<McpServerTool> Tools(IMesReadApi api)
    {
        var target = new MesQueryTools(api);
        return typeof(MesQueryTools).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .Select(m => McpServerTool.Create(m, target))
            .ToList();
    }

    public static McpServerOptions Options(IMesReadApi api)
    {
        var tools = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var t in Tools(api)) tools.Add(t);
        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "mes-formation-mcp", Version = typeof(MesMcpServer).Assembly.GetName().Version?.ToString() ?? "0" },
            ServerInstructions = Instructions,
            ToolCollection = tools,
        };
    }
}
