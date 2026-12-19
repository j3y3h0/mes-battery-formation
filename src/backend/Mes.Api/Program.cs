using Mes.Api.Endpoints;
using Mes.Api.Errors;
using Mes.Api.Hosting;
using Mes.Api.Observability;
using Mes.Api.Realtime;
using Mes.Api.Security;
using Mes.Application.Abstractions;
using Mes.Application.Integration;
using Mes.Application.Monitoring;
using Mes.Domain.Common;
using Mes.Infrastructure;
using Mes.Infrastructure.Integration;
using Mes.Infrastructure.Persistence;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

// MES API(28단계). 설정: appsettings.json + 환경변수(MES__DATABASE__PROVIDER 등, 비밀은 환경변수로만).
var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
builder.AddMesLogging();

var provider = Enum.Parse<DatabaseProvider>(cfg["Mes:Database:Provider"] ?? nameof(DatabaseProvider.Sqlite), ignoreCase: true);
if (provider == DatabaseProvider.InMemory && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("메모리 데모는 Development 환경에서만 실행할 수 있습니다.");
var connection = provider == DatabaseProvider.InMemory ? string.Empty : cfg["Mes:Database:ConnectionString"] ?? Environment.GetEnvironmentVariable("MES_DB_CONNECTION")
    ?? (provider == DatabaseProvider.Sqlite ? "Data Source=mes-demo.db" : throw new InvalidOperationException("MSSQL 연결 문자열은 환경변수 MES_DB_CONNECTION 으로 주세요."));

builder.Services.AddSingleton<IClock>(SystemClock.Instance);
builder.Services.AddMesCore(provider, connection);
builder.Services.AddSingleton<Mes.Domain.Planning.IApsPlanner>(new Mes.Aps.CpSatPlanner(builder.Configuration.GetValue("Mes:Aps:MaxDeterministicTime", 1.0)));
builder.Services.AddSingleton<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddSignalR();
builder.AddMesAuth();

// ERP 연동: 주소가 있으면 HTTP 클라이언트 + 주기 작업, 없으면 '미설정' 클라이언트(호출 시 503)
var erp = cfg.GetSection("Mes:Erp").Get<ErpOptions>() ?? new ErpOptions();
builder.Services.AddSingleton(erp);
builder.Services.AddSingleton(new OutboxDispatchOptions());
builder.Services.AddScoped(sp => new OutboxDispatcher(sp.GetRequiredService<IErpClient>(), sp.GetRequiredService<Func<IMesDbContext>>(),
    sp.GetRequiredService<IClock>(), sp.GetRequiredService<OutboxDispatchOptions>()));
if (!string.IsNullOrWhiteSpace(erp.BaseUrl))
{
    builder.Services.AddHttpClient<IErpClient, HttpErpClient>(c =>
    {
        c.BaseAddress = new Uri(erp.BaseUrl);
        c.Timeout = TimeSpan.FromSeconds(erp.TimeoutSeconds);
        if (!string.IsNullOrWhiteSpace(erp.ApiKey)) c.DefaultRequestHeaders.Add("X-Api-Key", erp.ApiKey);
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    if (cfg.GetValue("Mes:Workers:Enabled", true))
    {
        builder.Services.AddHostedService<ErpWorkOrderSyncWorker>();
        builder.Services.AddHostedService<OutboxDispatchWorker>();
        builder.Services.AddHostedService<StockReconciliationWorker>();
    }
}
else
{
    builder.Services.AddSingleton<IErpClient, UnconfiguredErpClient>();
}

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemMapping>();
// 헬스체크: ready 는 DB 만(ERP 장애로 재시작되지 않게). 업무 구성요소 상태는 /api/v1/ops/health(인증)
builder.Services.AddHealthChecks().AddDbContextCheck<MesDbContext>("db", tags: ["ready"]);
builder.Services.AddSingleton(cfg.GetSection("Mes:Ops:Thresholds").Get<OpsThresholds>() ?? OpsThresholds.Default);
builder.Services.AddSingleton(cfg.GetSection("Mes:Insights").Get<Mes.Application.Insights.InsightOptions>() ?? new Mes.Application.Insights.InsightOptions());
builder.Services.AddSingleton<RequestMetrics>();
builder.Services.AddSingleton(cfg.GetSection("Mes:Demo").Get<DemoModeOptions>() ?? new DemoModeOptions());
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "가상 2차전지 화성 MES API", Version = "v1", Description = "개인 프로젝트 / 가상 공장" });
    o.CustomSchemaIds(t => t.FullName!.Replace('+', '.'));
    var bearer = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", In = ParameterLocation.Header, Name = "Authorization",
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" },
    };
    o.AddSecurityDefinition("Bearer", bearer);
    o.AddSecurityRequirement(new OpenApiSecurityRequirement { [bearer] = [] });
});
var cors = cfg.GetSection("Mes:Cors:Origins").Get<string[]>() ?? ["http://localhost:3000"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(cors).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();

// DB 준비: SQLite 는 스키마 생성, MSSQL 은 마이그레이션(운영 배포는 스크립트로 분리 가능 — RUNBOOK). 기준정보 시드는 비어 있을 때만.
if (cfg.GetValue("Mes:Database:InitializeOnStartup", true))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<MesDbContext>();
    if (provider == DatabaseProvider.SqlServer) await db.Database.MigrateAsync();
    else await db.Database.EnsureCreatedAsync();
    await FactorySeed.EnsureSeededAsync(db, app.Services.GetRequiredService<IClock>().UtcNow);
    // 데모 이력(가상 공장 시뮬레이션): 작업지시가 하나도 없을 때만 지난 5일치를 만든다
    if (cfg.GetValue("Mes:Demo:Seed", false))
    {
        var scenario = provider == DatabaseProvider.InMemory
            ? cfg.GetValue("Mes:Demo:Scenario", DemoScenario.Mode.Mixed)
            : DemoScenario.Mode.Mixed;
        var r = await DemoScenario.RunIfEmptyAsync(app.Services.GetRequiredService<Func<MesDbContext>>(),
            app.Services.GetRequiredService<IClock>().UtcNow, cfg.GetValue("Mes:Demo:RandomSeed", 34), mode: scenario);
        if (r is not null) app.Logger.LogInformation("데모 이력 생성: 트레이 {Trays}, 셀 {Cells}, 설비 이벤트 {Events}", r.Trays, r.Cells, r.Events);
    }
    // 데모 모드(34단계): 가상 라인 시뮬레이터가 투입할 트레이(T0001…)를 미리 입고(앞 공정 대신). scripts/demo.sh 가 켠다
    if (cfg.GetValue("Mes:Demo:LiveTrays", 0) is var live and > 0)
    {
        var f = await DemoLineFeed.EnsureAsync(app.Services.GetRequiredService<Func<MesDbContext>>(), app.Services.GetRequiredService<IClock>(),
            app.Services.GetRequiredService<IIdGenerator>(), cfg.GetValue("Mes:Demo:LiveTrayStart", 1), live);
        app.Logger.LogInformation("데모 라이브 투입분 입고: {WorkOrder} 신규 {Received}, 기존 {Skipped}", f.WorkOrderNo, f.Received, f.Skipped);
    }
}

app.UseMesRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
// OpenAPI 문서는 인증 전에(기본 정책 = 인증 필수가 미들웨어 요청에도 걸리므로). 호출은 Authorize 버튼으로 토큰을 넣어 시험
app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseMiddleware<DemoReadOnlyMiddleware>(); // 공개 데모(Mes:Demo:ReadOnly): 인증 뒤·권한 검사 앞
app.UseMiddleware<ReadScopeMiddleware>();    // 읽기 전용 토큰(scope=mes.read, B-3): GET 만
app.UseAuthorization();
app.UseMiddleware<RequestMetricsMiddleware>();
app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous().ExcludeFromDescription();
app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new() { Predicate = h => h.Tags.Contains("ready") }).AllowAnonymous();

app.MapAuth();
app.MapEquipmentIngress();
app.MapShopfloor();
app.MapOps();
app.MapInsights();
app.MapDemo();
app.MapHub<ShopfloorHub>(ShopfloorHub.Path);

app.Run();

public partial class Program;
