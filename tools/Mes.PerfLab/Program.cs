using Mes.PerfLab;

// 사용:
//   dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider sqlite --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider mssql --trays 10
//   MES_MSSQL_CONNECTION=... dotnet run -c Release --project tools/Mes.PerfLab -- trace --days 90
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
    default:
        Console.WriteLine("commands: ingest [--provider sqlite|mssql] [--trays N] [--batch N] | trace [--days N] [--runs N] | parallel-run [--trays N] [--seed N]");
        break;
}
