using System.Reflection;
using System.Text.RegularExpressions;

namespace Mes.Architecture.Tests;

/// <summary>
/// 아키텍처 규칙을 테스트로 강제한다.
/// 1) 순수 라이브러리는 WinForms/WPF 에 의존하지 않는다.
/// 2) 순수 라이브러리 소스는 DateTime.Now/UtcNow, new Random() 을 직접 쓰지 않는다(IClock/IRandom 주입).
/// </summary>
public class ArchitectureTests
{
    public static TheoryData<string> PureAssemblies => new()
    {
        "Mes.Domain", "Mes.Application", "Mes.BusinessCase", "Mes.Terminal.Presentation",
    };

    /// <summary>결정성이 필요한 소스(순수 라이브러리 + 같은 시드 재현이 핵심인 시뮬레이터).</summary>
    public static TheoryData<string> DeterministicSources => new()
    {
        "Mes.Domain", "Mes.Application", "Mes.BusinessCase", "Mes.Terminal.Presentation", "Mes.Equipment.Simulator",
    };

    private static readonly string[] ForbiddenReferences =
    {
        "System.Windows.Forms", "PresentationFramework", "PresentationCore", "WindowsBase", "DevExpress",
    };

    [Theory]
    [MemberData(nameof(PureAssemblies))]
    public void 순수_라이브러리는_윈도우_UI_어셈블리를_참조하지_않는다(string assemblyName)
    {
        var asm = Assembly.Load(assemblyName);
        var refs = asm.GetReferencedAssemblies().Select(a => a.Name ?? "").ToList();
        var bad = refs.Where(r => ForbiddenReferences.Any(f => r.StartsWith(f, StringComparison.Ordinal))).ToList();
        Assert.Empty(bad);
    }

    [Theory]
    [MemberData(nameof(DeterministicSources))]
    public void 순수_라이브러리는_시스템_시계와_비결정적_난수를_직접_쓰지_않는다(string assemblyName)
    {
        var dir = Path.Combine(RepoRoot(), "src", "backend", assemblyName);
        var pattern = new Regex(@"DateTime(Offset)?\.(Utc)?Now|new\s+Random\s*\(\s*\)|Guid\.NewGuid\(\)", RegexOptions.Compiled);
        var allowList = new[] { Path.Combine("Common", "IClock.cs"), Path.Combine("Common", "IdGenerator.cs") };
        var offenders = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !allowList.Any(a => f.EndsWith(a, StringComparison.Ordinal)))
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(dir, f))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Domain_은_어떤_프로젝트나_패키지도_참조하지_않는다()
    {
        var refs = Assembly.Load("Mes.Domain").GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => !n.StartsWith("System", StringComparison.Ordinal) && n != "netstandard" && n != "mscorlib")
            .ToList();
        Assert.Empty(refs);
    }

    /// <summary>OPC UA 스택(비회원 GPL-2.0)은 설비 어댑터(Mes.Equipment.OpcUa)에만 격리 — MES 코어는 참조 금지.</summary>
    [Theory]
    [InlineData("Mes.Domain")]
    [InlineData("Mes.Application")]
    [InlineData("Mes.Infrastructure")]
    [InlineData("Mes.Contracts")]
    [InlineData("Mes.BusinessCase")]
    public void MES_코어는_OPC_UA_스택을_참조하지_않는다(string project)
    {
        var csproj = File.ReadAllText(Path.Combine(RepoRoot(), "src", "backend", project, project + ".csproj"));
        Assert.DoesNotContain("Opc.Ua", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Mes.Equipment", csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Mes.Collector", csproj, StringComparison.Ordinal);
    }

    /// <summary>33단계: 런북의 '관련 테스트'가 실제 테스트를 가리킨다(이름이 바뀌면 문서가 낡았다는 신호로 실패).</summary>
    [Theory]
    [InlineData("docs/ops/RUNBOOK.md")]
    public void 런북이_가리키는_테스트는_모두_존재한다(string doc)
    {
        var root = RepoRoot();
        var text = File.ReadAllText(Path.Combine(root, doc));
        var refs = Regex.Matches(text, @"`([A-Za-z]+Tests)\.([^`\s(]+)`").Select(m => (Class: m.Groups[1].Value, Method: m.Groups[2].Value)).Distinct().ToList();
        Assert.True(refs.Count >= 20, $"테스트 참조가 너무 적음: {refs.Count}");
        var sources = Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(File.ReadAllText).ToList();
        var missing = refs.Where(r => !sources.Any(src =>
        {
            var i = src.IndexOf($"class {r.Class}", StringComparison.Ordinal);
            if (i < 0) return false;
            var next = src.IndexOf("\npublic ", i + 1, StringComparison.Ordinal); // 같은 파일의 다음 최상위 클래스 전까지
            var body = next < 0 ? src[i..] : src[i..next];
            return Regex.IsMatch(body, $@"\b{Regex.Escape(r.Method)}\s*\(");
        })).Select(r => $"{r.Class}.{r.Method}").ToList();
        Assert.True(missing.Count == 0, "없는 테스트: " + string.Join(", ", missing));
    }

    internal static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
