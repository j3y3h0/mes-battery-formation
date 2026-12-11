using System.Text.RegularExpressions;

namespace Mes.Architecture.Tests;

/// <summary>38단계: 코드·문서의 ADR 참조와 ADR 이 근거로 든 테스트 클래스가 실제로 있는지(문서가 코드와 따로 낡지 않게).</summary>
public class DocumentReferenceTests
{
    private static readonly string Root = ArchitectureTests.RepoRoot();

    private static IEnumerable<string> Files(string dir, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root, dir), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains("node_modules", StringComparison.Ordinal));

    [Fact]
    public void 코드와_문서의_ADR_번호는_DECISIONS에_있고_소스에_번호없는_ADR_참조가_없다()
    {
        var decisions = File.ReadAllText(Path.Combine(Root, "docs", "DECISIONS.md"));
        var defined = Regex.Matches(decisions, @"^## (ADR-\d{3})\s*$", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(defined.Count >= 10, $"ADR 이 10개 미만: {defined.Count}");

        var sources = Files("src", "*.cs").Concat(Files("docs", "*.md")).Concat(Files("tests", "*.cs")).ToList();
        var used = sources.SelectMany(f => Regex.Matches(File.ReadAllText(f), @"ADR-\d{3}").Select(m => (File: Path.GetFileName(f), Id: m.Value))).ToList();
        Assert.NotEmpty(used);
        var missing = used.Where(u => !defined.Contains(u.Id)).Select(u => $"{u.File}:{u.Id}").Distinct().ToList();
        Assert.True(missing.Count == 0, "DECISIONS.md 에 없는 ADR: " + string.Join(", ", missing));

        var bare = Files("src", "*.cs").Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bADR\b(?!-\d{3})")).Select(Path.GetFileName).ToList();
        Assert.True(bare.Count == 0, "번호 없는 ADR 참조: " + string.Join(", ", bare));
    }

    [Fact]
    public void ADR과_아키텍처_문서가_근거로_든_테스트_클래스는_존재한다()
    {
        var tests = Files("tests", "*.cs").Select(File.ReadAllText).ToList();
        foreach (var doc in new[] { "DECISIONS.md", "ARCHITECTURE.md", "AI.md", "AGENT_WORKFLOW.md", "career/INTERVIEW_QA.md", "career/PROJECT_SUMMARY.md" })
        {
            var text = File.ReadAllText(Path.Combine(Root, "docs", doc));
            var names = Regex.Matches(text, @"`([A-Z][A-Za-z]+Tests)(?:[`.(])").Select(m => m.Groups[1].Value).Distinct().ToList();
            var missing = names.Where(n => !tests.Any(t => Regex.IsMatch(t, $@"\bclass {n}\b"))).ToList();
            Assert.True(missing.Count == 0, $"{doc}: 없는 테스트 클래스 " + string.Join(", ", missing));
        }
    }

    /// <summary>41단계: 저장소의 모든 마크다운 상대 링크(파일·폴더)가 실제로 있는지. 외부 URL 과 문서 안 앵커만 있는 링크는 제외.</summary>
    [Fact]
    public void 마크다운_상대_링크는_모두_존재한다()
    {
        var skipDirs = new[] { "node_modules", ".git", "bin", "obj", ".demo", "test-results", "playwright-report", ".next" };
        var mds = Directory.EnumerateFiles(Root, "*.md", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Any(seg => skipDirs.Contains(seg) || seg.StartsWith(".demo.", StringComparison.Ordinal)))
            .ToList();
        Assert.True(mds.Count > 30, $"마크다운이 너무 적음: {mds.Count}");
        var broken = new List<string>();
        var checkedLinks = 0;
        foreach (var md in mds)
        {
            var text = Regex.Replace(File.ReadAllText(md), "```.*?```", "", RegexOptions.Singleline); // 코드 블록 안은 링크 아님
            foreach (Match m in Regex.Matches(text, @"\]\(([^)\s]+)\)"))
            {
                var target = m.Groups[1].Value;
                if (Regex.IsMatch(target, "^[a-z]+:", RegexOptions.IgnoreCase) || target.StartsWith('#')) continue;
                var path = Uri.UnescapeDataString(target.Split('#')[0]);
                var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(md)!, path));
                checkedLinks++;
                if (!File.Exists(full) && !Directory.Exists(full)) broken.Add($"{Path.GetRelativePath(Root, md)} → {target}");
            }
        }
        Assert.True(checkedLinks > 100, $"검사한 링크가 너무 적음: {checkedLinks}");
        Assert.True(broken.Count == 0, "깨진 링크:\n" + string.Join("\n", broken));
    }
}
