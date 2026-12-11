using Mes.PerfLab;

// 사용:
//   dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider sqlite --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider mssql --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- trace --days 90
//   dotnet run -c Release --project tools/Mes.PerfLab -- impact --seeds 1-10 --headline 34   (35단계 전/후 시뮬레이션, DB 불필요)
//   dotnet run -c Release --project tools/Mes.PerfLab -- spc-arl --seed 1 --runs 5000 --svg docs/quality/spc-arl.svg   (B-1 규칙 조합 ARL, DB 불필요)
var cmd = args.FirstOrDefault() ?? "help";
string Opt(string name, string def)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
}

var work = Path.Combine(Path.GetTempPath(), "mes-perflab", DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture));
Directory.CreateDirectory(work);
Console.WriteLine($"# PerfLab {cmd} — {Environment.ProcessorCount} cores, {Environment.OSVersion}, .NET {Environment.Version}");
switch (cmd)
{
    case "ingest":
        var provider = Opt("--provider", "sqlite");
        var cs = provider == "mssql" ? Environment.GetEnvironmentVariable("MES_MSSQL_CONNECTION") : null;
        foreach (var l in await IngestBenchmark.RunAsync(provider, cs, int.Parse(Opt("--trays", "5")), int.Parse(Opt("--batch", "5000")), work))
            Console.WriteLine(l);
        break;
    case "trace":
        var tcs = Environment.GetEnvironmentVariable("MES_MSSQL_CONNECTION") ?? throw new InvalidOperationException("MES_MSSQL_CONNECTION 필요(MSSQL 전용)");
        foreach (var l in await TraceBenchmark.RunAsync(tcs, int.Parse(Opt("--days", "90")), int.Parse(Opt("--runs", "15")), work))
            Console.WriteLine(l);
        break;
    case "parallel-run":
        var pcs = Environment.GetEnvironmentVariable("MES_MSSQL_CONNECTION") ?? throw new InvalidOperationException("MES_MSSQL_CONNECTION 필요(MSSQL 전용)");
        foreach (var l in await ParallelRunCommand.RunAsync(pcs, int.Parse(Opt("--trays", "313")), int.Parse(Opt("--seed", "25"))))
            Console.WriteLine(l);
        break;
    case "impact":
        var span = Opt("--seeds", "1-10").Split('-');
        var headline = int.Parse(Opt("--headline", "34"), System.Globalization.CultureInfo.InvariantCulture);
        var seeds = Enumerable.Range(int.Parse(span[0], System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(span[^1], System.Globalization.CultureInfo.InvariantCulture) - int.Parse(span[0], System.Globalization.CultureInfo.InvariantCulture) + 1).ToList();
        if (!seeds.Contains(headline)) seeds.Add(headline);
        var results = seeds.Select(s => Mes.BusinessCase.Simulation.ImpactSimulation.Run(s)).ToList();
        Console.WriteLine(Mes.BusinessCase.Simulation.ImpactReport.ToMarkdown(results, headline));
        break;
    case "spc-arl":
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var arlSeed = int.Parse(Opt("--seed", "1"), inv);
        var arlRuns = int.Parse(Opt("--runs", "5000"), inv);
        var sizes = Opt("--sizes", "3,5,8").Split(',').Select(x => int.Parse(x, inv)).ToList();
        var shifts = Opt("--shifts", "0,0.5,1,1.5,2").Split(',').Select(x => double.Parse(x, inv)).ToList();
        var swArl = System.Diagnostics.Stopwatch.StartNew();
        var arl = Mes.BusinessCase.Simulation.SpcArlExperiment.Run(arlSeed, arlRuns, sizes, shifts);
        Console.WriteLine($"실행 {swArl.Elapsed.TotalSeconds:F1}s");
        Console.WriteLine(Mes.BusinessCase.Simulation.SpcArlExperiment.ToMarkdown(arl, arlSeed, arlRuns));
        var svgPath = Opt("--svg", "");
        if (svgPath.Length > 0)
        {
            await File.WriteAllTextAsync(svgPath, Mes.BusinessCase.Simulation.SpcArlExperiment.ToSvg(arl, double.Parse(Opt("--svg-shift", "1"), inv)));
            Console.WriteLine($"SVG: {svgPath}");
        }
        break;
    default:
        Console.WriteLine("commands: impact [--seeds 1-10] [--headline 34] | spc-arl [--seed 1] [--runs 5000] [--sizes 3,5,8] [--shifts 0,0.5,1,1.5,2] [--svg path] | ingest [--provider sqlite|mssql] [--trays N] [--batch N] | trace [--days N] [--runs N] | parallel-run [--trays N] [--seed N]");
        break;
}
