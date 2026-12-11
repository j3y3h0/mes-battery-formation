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

    /// <summary>
    /// TODO A-1: README '핵심 숫자'의 모든 숫자는 그 줄이 링크한 원 문서에 글자 그대로 있어야 한다
    /// (문서가 바뀌면 README 가 낡은 숫자를 계속 자랑하지 않게).
    /// </summary>
    /// <remarks>TODO A-4: 1페이지 요약(ONE_PAGER)의 '결과'도 같은 규칙.</remarks>
    [Theory]
    [InlineData("README.md", "핵심 숫자", 3, 5)]
    [InlineData("docs/career/ONE_PAGER.md", "결과", 3, 6)]
    public void 요약_문서의_숫자_목록은_링크한_원_문서에_글자_그대로_있다(string file, string heading, int min, int max)
    {
        var path = Path.Combine(Root, file);
        var doc = File.ReadAllText(path).ReplaceLineEndings("\n") + "\n## ";
        var section = Regex.Match(doc, $@"^## {Regex.Escape(heading)}\s*\n(?<body>.*?)(?=^## )", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(section.Success, $"{file} 에 '## {heading}' 섹션이 없음");
        var items = section.Groups["body"].Value.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
        Assert.InRange(items.Count, min, max);
        var problems = new List<string>();
        foreach (var item in items)
        {
            var links = Regex.Matches(item, @"\]\(([^)#\s]+\.md)(?:#[^)]*)?\)").Select(m => m.Groups[1].Value).ToList();
            if (links.Count == 0)
            {
                problems.Add($"출처 링크 없음: {item}");
                continue;
            }
            if (!Regex.IsMatch(item, "실측|가정|시뮬레이션|테스트")) problems.Add($"출처 종류(실측/가정/시뮬레이션/테스트) 표시 없음: {item}");
            var sources = string.Concat(links.Select(l => File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, l)))));
            var claim = Regex.Replace(item, @"\[[^\]]*\]\([^)]*\)", ""); // 링크 글자(§3 등)는 숫자 주장이 아님
            foreach (var n in Regex.Matches(claim, @"\d+(?:[.,]\d+)*").Select(m => m.Value).Distinct())
                if (!HasNumber(sources, n)) problems.Add($"'{n}' 이 {string.Join(", ", links)} 에 없음: {item}");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>
    /// TODO A-3: 블로그 초안은 머리에 '가상 공장·시뮬레이션' 고지, 끝에 출처 링크·저장소·관련 커밋이 있고,
    /// 본문(제목 포함)의 모든 숫자가 출처로 링크한 문서에 글자 그대로 있어야 한다(게시 전 숫자 대조를 사람 기억에 맡기지 않게).
    /// </summary>
    [Fact]
    public void 블로그_초안의_숫자는_출처로_링크한_문서에_있고_고지와_출처가_있다()
    {
        var posts = Directory.GetFiles(Path.Combine(Root, "docs", "blog"), "*.md")
            .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^\d{2}-")).Order(StringComparer.Ordinal).ToList();
        Assert.True(posts.Count >= 9, $"블로그 글 수: {posts.Count}");
        var problems = new List<string>();
        foreach (var post in posts)
        {
            var name = Path.GetFileName(post);
            var text = File.ReadAllText(post).ReplaceLineEndings("\n");
            var notice = text.Split('\n').FirstOrDefault(l => l.StartsWith('>')) ?? "";
            if (!notice.Contains("가상 공장", StringComparison.Ordinal) || !notice.Contains("시뮬레이션", StringComparison.Ordinal))
                problems.Add($"{name}: 머리 고지에 '가상 공장'·'시뮬레이션' 없음");
            var cut = text.LastIndexOf("\n---\n", StringComparison.Ordinal);
            if (cut < 0)
            {
                problems.Add($"{name}: 끝에 '---' 아래 출처 블록 없음");
                continue;
            }
            var (body, footer) = (text[..cut], text[cut..]);
            var sourceLine = footer.Split('\n').FirstOrDefault(l => l.StartsWith("출처:", StringComparison.Ordinal)) ?? "";
            var links = Regex.Matches(sourceLine, @"\]\(([^)#\s]+)(?:#[^)]*)?\)").Select(m => m.Groups[1].Value).ToList();
            if (links.Count == 0) problems.Add($"{name}: '출처:' 줄에 링크 없음");
            if (!footer.Contains("https://github.com/j3y3h0/mes-battery-formation", StringComparison.Ordinal)) problems.Add($"{name}: 저장소 링크 없음");
            if (!Regex.IsMatch(footer, @"관련 커밋:.*`[0-9a-f]{7}`")) problems.Add($"{name}: '관련 커밋:' 에 커밋 해시 없음");
            var sources = string.Concat(links.Select(l => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(post)!, l)))
                .Where(File.Exists).Select(File.ReadAllText));
            var claims = Regex.Replace(body, "```.*?```", "", RegexOptions.Singleline);
            claims = Regex.Replace(claims, "`[^`]*`", "");                          // 코드·테스트 이름
            claims = Regex.Replace(claims, @"\]\([^)]*\)", "]");                  // 링크 주소
            claims = Regex.Replace(claims, @"^#+\s*\d+\.\s", "## ", RegexOptions.Multiline); // 소제목 번호
            foreach (var n in Regex.Matches(claims, @"\d+(?:[.,]\d+)*").Select(m => m.Value).Distinct())
                if (!HasNumber(sources, n)) problems.Add($"{name}: '{n}' 이 출처 문서에 없음");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>숫자가 '숫자로서' 있는지: 0.6 이 0.63 안에, 345 가 345,760 안에 있는 것은 인정하지 않는다.</summary>
    private static bool HasNumber(string text, string number) =>
        Regex.IsMatch(text, $@"(?<![\d.,]){Regex.Escape(number)}(?![\d]|[.,]\d)");
}
