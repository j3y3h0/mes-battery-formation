using System.Collections.Concurrent;
using System.Diagnostics;

namespace Mes.Api.Observability;

/// <summary>
/// HTTP 요청 수·지연 히스토그램(프로세스 메모리, 재시작 시 0). 라벨은 경로 템플릿(/api/v1/trays/{trayId}/start)이라 카디널리티가 고정된다.
/// 외부 계측 라이브러리 없이 Prometheus 텍스트로 내보낸다(32단계: 의존성 최소화 판단).
/// </summary>
public sealed class RequestMetrics
{
    public static readonly double[] BucketsMs = { 5, 10, 25, 50, 100, 250, 500, 1000, 2500, 5000 };
    private readonly ConcurrentDictionary<(string Method, string Route, int Status), Series> _series = new();

    public sealed class Series
    {
        internal readonly long[] Buckets = new long[BucketsMs.Length];
        internal long Count;
        internal long SumMicros;

        public long CountValue => Interlocked.Read(ref Count);
        public double SumMs => Interlocked.Read(ref SumMicros) / 1000.0;
        public long Bucket(int i) => Interlocked.Read(ref Buckets[i]);
    }

    public void Record(string method, string route, int status, double elapsedMs)
    {
        var s = _series.GetOrAdd((method, route, status), _ => new Series());
        Interlocked.Increment(ref s.Count);
        Interlocked.Add(ref s.SumMicros, (long)(elapsedMs * 1000));
        for (var i = 0; i < BucketsMs.Length; i++)
            if (elapsedMs <= BucketsMs[i]) Interlocked.Increment(ref s.Buckets[i]);
    }

    public IReadOnlyList<((string Method, string Route, int Status) Key, Series Series)> Snapshot() =>
        _series.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key.Route, StringComparer.Ordinal).ThenBy(x => x.Key.Method, StringComparer.Ordinal).ThenBy(x => x.Key.Status).ToList();
}

public sealed class RequestMetricsMiddleware(RequestDelegate next, RequestMetrics metrics)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            await next(ctx);
        }
        finally
        {
            var route = (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
            metrics.Record(ctx.Request.Method, route, ctx.Response.StatusCode, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
