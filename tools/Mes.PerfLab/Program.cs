using Mes.PerfLab;

// 사용:
//   dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider sqlite --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider mssql --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- trace --days 90
//   dotnet run -c Release --project tools/Mes.PerfLab -- impact --seeds 1-10 --headline 34   (35단계 전/후 시뮬레이션, DB 불필요)
//   dotnet run -c Release --project tools/Mes.PerfLab -- aps --seed 1 --days 30 --dtime 2   (B-2 기준선 vs CP-SAT, DB 불필요)
//   dotnet run -c Release --project tools/Mes.PerfLab -- pdm --seeds 1-10 --days 180   (B-4 예지보전 탐지 방법 비교, DB 불필요)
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
    case "aps":
        var apsInv = System.Globalization.CultureInfo.InvariantCulture;
        var sc = new Mes.Aps.ApsScenario(int.Parse(Opt("--seed", "1"), apsInv), int.Parse(Opt("--days", "30"), apsInv),
            P60Share: double.Parse(Opt("--p60", "0.2"), apsInv));
        var full = sc.Build();
        var horizon = sc.Days * Mes.Aps.ApsScenario.Day;
        var dtime = double.Parse(Opt("--dtime", "2"), apsInv);
        var swAps = System.Diagnostics.Stopwatch.StartNew();
        var fifo = Mes.Domain.Planning.FifoDispatcher.Plan(full);
        var greedy = Mes.Domain.Planning.GreedyDispatcher.Plan(full);
        var reserved = Mes.Domain.Planning.GreedyDispatcher.Plan(full, Mes.Aps.CpSatScheduler.ReserveAfterMinutes);
        Console.WriteLine($"기준선 3종: {swAps.Elapsed.TotalSeconds:F1}s");
        swAps.Restart();
        var cp = Mes.Aps.RollingPlanner.Run(full, p => Mes.Aps.CpSatScheduler.Solve(p, dtime), Mes.Aps.CpSatScheduler.Name);
        Console.WriteLine($"CP-SAT 롤링: {swAps.Elapsed.TotalSeconds:F1}s (결정적 시간 한도 {dtime}/회)");
        var rows = new[]
        {
            Mes.Aps.ApsReport.Evaluate(full, fifo.Method, fifo.Assignments, horizon),
            Mes.Aps.ApsReport.Evaluate(full, greedy.Method, greedy.Assignments, horizon),
            Mes.Aps.ApsReport.Evaluate(full, reserved.Method, reserved.Assignments, horizon),
            Mes.Aps.ApsReport.Evaluate(full, cp.Method, cp.Assignments, horizon),
        };
        Console.WriteLine(Mes.Aps.ApsReport.ToMarkdown(sc, rows, cp.Steps));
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
    case "pdm":
        var pinv = System.Globalization.CultureInfo.InvariantCulture;
        var pspan = Opt("--seeds", "1-10").Split('-');
        var pseeds = Enumerable.Range(int.Parse(pspan[0], pinv), int.Parse(pspan[^1], pinv) - int.Parse(pspan[0], pinv) + 1).ToList();
        var pdays = int.Parse(Opt("--days", "180"), pinv);
        var swPdm = System.Diagnostics.Stopwatch.StartNew();
        var pstart = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var pruns = pseeds.Select(sd => Mes.Equipment.Simulator.Model.DegradationSimulator.Generate(new Mes.Equipment.Simulator.Model.DegradationScenario { Seed = sd, Days = pdays }, pstart)).ToList();
        var prows = Mes.Equipment.Simulator.Model.PredictiveExperiment.Compare(pruns);
        Console.WriteLine($"실행 {swPdm.Elapsed.TotalSeconds:F1}s");
        Console.WriteLine(Mes.Equipment.Simulator.Model.PredictiveExperiment.ToMarkdown(prows, pruns[0].Scenario, pseeds));
        var ptarget = double.Parse(Opt("--target", "0.5"), pinv);
        var pcal = Enumerable.Range(101, 10).Select(sd => new Mes.Equipment.Simulator.Model.DegradationScenario { Seed = sd, Days = pdays }).ToList();
        var pmethods = Mes.Equipment.Simulator.Model.PredictiveExperiment.DefaultMethods.Select(m => Mes.Equipment.Simulator.Model.PredictiveExperiment.Calibrate(m, pcal, pstart, ptarget)).ToList();
        Console.WriteLine($"\n같은 오경보율로 맞춘 비교: 정상 운전 시드 101~110 에서 권고가 설비·월 {ptarget} 건이 되도록 한계 보정 → 평가 시드에 적용 ({swPdm.Elapsed.TotalSeconds:F1}s)\n");
        Console.WriteLine(Mes.Equipment.Simulator.Model.PredictiveExperiment.ToMarkdown(Mes.Equipment.Simulator.Model.PredictiveExperiment.Compare(pruns, pmethods), pruns[0].Scenario, pseeds));
        break;
    default:
        Console.WriteLine("commands: pdm [--seeds 1-10] [--days 180] | aps [--seed 1] [--days 30] [--dtime 2] [--p60 0.2] | impact [--seeds 1-10] [--headline 34] | spc-arl [--seed 1] [--runs 5000] [--sizes 3,5,8] [--shifts 0,0.5,1,1.5,2] [--svg path] | ingest [--provider sqlite|mssql] [--trays N] [--batch N] | trace [--days N] [--runs N] | parallel-run [--trays N] [--seed N]");
        break;
}
