using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Interlock;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Performance;
using Mes.Domain.Quality;

namespace Mes.BusinessCase.Simulation;

public enum PlantMode { AsIs, ToBe }

/// <summary>한 모드(AS-IS 또는 TO-BE)의 30일 KPI. 모든 값은 시뮬레이션(가상 공장).</summary>
public sealed record ModeKpis(
    PlantMode Mode,
    // OEE 신뢰도(충방전기 4대 평균): 보고된 가용률이 실제와 얼마나 다른가 + 원인을 모르는 손실 비율
    double AvailabilityTrue, double AvailabilityReported, double OeeTrue, double OeeReported, double UnclassifiedLossRatio,
    // 비가동 기록률(순간정지 제외, 사유가 붙은 정지 ÷ 실제 정지)과 기한 내 비율
    double DowntimeRecordedRate, double DowntimeOnTimeRate, int TrueStops, int MicroStops,
    // 불량 조기 발견: 레시피 오설정(주입), IR 드리프트(주입)
    double RecipeDetectHoursAvg, int RecipeAffectedCells,
    double DriftDetectHoursAvg, int DriftUndetected, int DriftAffectedCells, int QualityFalseAlarms,
    // 역추적
    double TraceableBySystemRatio, double TraceMinutesAvg,
    // 재고 차이(07:30 확인 기준, 품목×위치 키)
    double InventoryMismatchPerDay, int InventoryMismatchMax, int InventoryInFlightChecks,
    // 알람(운전원에게 알려진 알람)
    double AlarmsPer10Min, int AlarmPeakPer10Min, double AlarmFloodRatio);

public sealed record ImpactResult(int Seed, ImpactAssumptions Assumptions, ModeKpis AsIs, ModeKpis ToBe, WorldSummary World);

public sealed record WorldSummary(int Stops, int MicroStops, int RawAlarms, int RecipeIncidents, int DriftEpisodes, int ErpOutages, double ErpOutageHours, int Claims);

/// <summary>
/// 전/후 효과 시뮬레이션(35단계). 같은 시드로 만든 '실제로 일어난 일'을 AS-IS 와 TO-BE 로 각각 처리해 KPI 를 비교한다.
/// TO-BE 쪽 시스템 동작은 실제 도메인 코드: DowntimeTracker·DowntimeRecordingMetrics(13), OeeCalculator(14), SpcMonitor(15),
/// AlarmManager·AlarmFloodMetrics(16), RecipeInterlock(10). 아웃박스 재시도는 27·35단계 규칙(24h 창)을 모델로 따른다.
/// AS-IS 쪽은 AS_IS.md 의 현상(교대 끝 수기 기록, 일보 검토, 매핑 덮어쓰기, 일 배치 무재시도, 알람 미필터, 인터록 없음)을 규칙으로 옮긴 것.
/// 결과는 시뮬레이션이며 실제 공장 효과가 아니다 — docs/business/RESULTS.md.
/// </summary>
public static class ImpactSimulation
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    private static readonly string[] EquipmentIds = { "CHG-01", "CHG-02", "CHG-03", "CHG-04", "AGR-01", "AGR-02", "OCV-01", "GRD-01" };
    private static readonly TimeSpan ChargerIdealPerTray = TimeSpan.FromMinutes(6.5 * 60 / 8); // 8베이 × 6.5h
    private static readonly TimeSpan FormationToOcv = TimeSpan.FromHours(6.5) + TimeSpan.FromMinutes(5) + TimeSpan.FromHours(72) + TimeSpan.FromMinutes(3);

    private static readonly ReasonCode[] Reasons =
    {
        new("DT-EQ-01", "DT-EQ", "충방전 채널 고장", ReasonCategory.Downtime),
        new("DT-EQ-02", "DT-EQ", "챔버 온도 이상", ReasonCategory.Downtime),
        new("DT-EQ-03", "DT-EQ", "프로브/지그 접촉 불량", ReasonCategory.Downtime),
        new("DT-MT-01", "DT-MT", "자재(트레이) 대기", ReasonCategory.Downtime),
        new("DT-MT-02", "DT-MT", "후공정 만재(배출 대기)", ReasonCategory.Downtime),
    };
    private static readonly ReasonCode Unclassified = new("DT-ETC-99", "DT-ETC", "기타(미분류)", ReasonCategory.Downtime, isUnclassified: true);

    private static readonly AlarmDefinition[] AlarmDefs =
    {
        new("CHG_OVERTEMP", AlarmSeverity.Critical, "챔버 과온", IsRootCause: true),
        new("CHG_COOLING_FAIL", AlarmSeverity.Critical, "냉각 이상", IsRootCause: true),
        new("CHG_CH_VOLT_DEV", AlarmSeverity.Warning, "채널 전압 편차"),
        new("CHG_CH_CURR_DEV", AlarmSeverity.Warning, "채널 전류 편차"),
        new("CHG_CONTACT_NG", AlarmSeverity.Warning, "채널 접촉 불량"),
        new("AGR_TEMP_DEV", AlarmSeverity.Warning, "에이징 랙 온도 편차"),
        new("OCV_PROBE_NG", AlarmSeverity.Warning, "OCV 프로브 접촉 불량"),
        new("GRD_JAM", AlarmSeverity.Warning, "분류기 걸림"),
        new("DOOR_OPEN", AlarmSeverity.Info, "도어 열림"),
        new("COMM_LOSS", AlarmSeverity.Critical, "설비 통신 두절", IsRootCause: true),
    };

    // ───────── 실제로 일어난 일 ─────────
    private sealed record Stop(string Eq, DateTimeOffset Start, DateTimeOffset End, ReasonCode Reason)
    {
        public TimeSpan Length => End - Start;
    }

    private sealed record RawAlarm(string Eq, string Code, DateTimeOffset At, bool Clear);

    private sealed record World(
        DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<Interval> Pm, IReadOnlyList<Stop> Stops, IReadOnlyList<RawAlarm> Alarms,
        IReadOnlyList<(string Eq, DateTimeOffset At)> RecipeErrors, IReadOnlyList<DateTimeOffset> DriftOnsets,
        IReadOnlyList<Interval> ErpOutages, IReadOnlyList<(DateTimeOffset At, double[] Z)> OcvTrays,
        IReadOnlyList<(int TraySeq, DateTimeOffset ClaimAt)> Claims, IReadOnlyList<(int Key, DateTimeOffset At, double U)> Movements,
        IReadOnlyList<Subgroup> SpcBaseline, IReadOnlyDictionary<string, IReadOnlyList<DateTimeOffset>> ChargerCounts);

    public static ImpactResult Run(int seed, ImpactAssumptions? assumptions = null)
    {
        var a = assumptions ?? ImpactAssumptions.Default;
        var w = Generate(seed, a);
        var asIs = Evaluate(PlantMode.AsIs, w, a, new SeededRandom(SeededRandom.Derive(seed, "asis")));
        var toBe = Evaluate(PlantMode.ToBe, w, a, new SeededRandom(SeededRandom.Derive(seed, "tobe")));
        return new ImpactResult(seed, a, asIs, toBe, new WorldSummary(
            w.Stops.Count(s => s.Length >= DowntimePolicy.Default.MicroStopThreshold), w.Stops.Count(s => s.Length < DowntimePolicy.Default.MicroStopThreshold),
            w.Alarms.Count(x => !x.Clear), w.RecipeErrors.Count, w.DriftOnsets.Count, w.ErpOutages.Count,
            Math.Round(w.ErpOutages.Sum(o => o.Length.TotalHours), 1), w.Claims.Count));
    }

    private static World Generate(int seed, ImpactAssumptions a)
    {
        var start = a.Start;
        var end = start.AddDays(a.Days);
        var pm = new List<Interval>();
        for (var d = start.Date; d < end.Date.AddDays(1); d = d.AddDays(1))
            if (d.DayOfWeek == DayOfWeek.Sunday)
            {
                var s = new DateTimeOffset(d.Year, d.Month, d.Day, 8, 0, 0, Kst);
                var iv = new Interval(s, s.AddHours(4)).Clip(new Interval(start, end));
                if (!iv.IsEmpty) pm.Add(iv);
            }

        var stops = new List<Stop>();
        var alarms = new List<RawAlarm>();
        foreach (var eq in EquipmentIds)
        {
            var r = new SeededRandom(SeededRandom.Derive(seed, "stops:" + eq));
            var t = start;
            var rate = a.FaultsPerHour + a.MicroStopsPerHour;
            while (true)
            {
                t = t.AddHours(Exp(r, rate));
                if (t >= end) break;
                if (pm.FirstOrDefault(p => t >= p.Start && t < p.End) is { IsEmpty: false } inPm)
                {
                    t = inPm.End;
                    continue;
                }
                var isFault = r.NextDouble() < a.FaultsPerHour / rate;
                var len = isFault
                    ? TimeSpan.FromMinutes(Math.Clamp(Math.Exp(Math.Log(a.FaultMedianMinutes) + (a.FaultLogSigma * r.NextGaussian())), 3, 360))
                    : TimeSpan.FromSeconds(20 + r.Next(0, 90));
                var stopEnd = t + len;
                if (pm.FirstOrDefault(p => p.Start > t && p.Start < stopEnd) is { IsEmpty: false } nextPm) stopEnd = nextPm.Start;
                if (stopEnd > end) stopEnd = end;
                var reason = Reasons[ReasonIndex(eq, r)];
                stops.Add(new Stop(eq, t, stopEnd, reason));
                if (isFault) alarms.AddRange(FaultAlarms(eq, t, stopEnd, r));
                t = stopEnd;
            }

            // 통신 순단: 같은 알람이 수십 초 간격으로 켜졌다 꺼짐(채터링) — AS-03 현상
            var g = new SeededRandom(SeededRandom.Derive(seed, "comm:" + eq));
            var tc = start;
            while (true)
            {
                tc = tc.AddDays(Exp(g, a.CommGlitchesPerDay));
                if (tc >= end) break;
                var x = tc;
                for (var k = 0; k < 3 + g.Next(0, 8); k++)
                {
                    alarms.Add(new RawAlarm(eq, "COMM_LOSS", x, false));
                    x = x.AddSeconds(5 + g.Next(0, 10));
                    alarms.Add(new RawAlarm(eq, "COMM_LOSS", x, true));
                    x = x.AddSeconds(10 + g.Next(0, 30));
                }
            }
        }
        foreach (var p in pm)
            foreach (var eq in EquipmentIds)
                alarms.Add(new RawAlarm(eq, "DOOR_OPEN", p.Start.AddMinutes(1), false));

        var rr = new SeededRandom(SeededRandom.Derive(seed, "recipe"));
        var pmChoices = pm.Where(p => p.End < end.AddDays(-4)).SelectMany(p => EquipmentIds.Take(4).Select(eq => (eq, p.End))).ToList();
        var recipeErrors = new List<(string, DateTimeOffset)>();
        for (var i = 0; i < a.RecipeErrorIncidents && pmChoices.Count > 0; i++)
        {
            var c = pmChoices[rr.Next(0, pmChoices.Count)];
            pmChoices.RemoveAll(x => x.End == c.End);
            recipeErrors.Add(c);
        }

        // IR 드리프트 시작 시각: 서로 4일 이상 떨어지게
        var dr = new SeededRandom(SeededRandom.Derive(seed, "drift"));
        var onsets = new List<DateTimeOffset>();
        for (var tries = 0; onsets.Count < a.DriftEpisodes && tries < 1000; tries++)
        {
            var o = start.AddHours(24 + (dr.NextDouble() * (a.Days - 4) * 24));
            if (onsets.All(x => Math.Abs((x - o).TotalDays) >= 4)) onsets.Add(o);
        }
        onsets.Sort();

        var er = new SeededRandom(SeededRandom.Derive(seed, "erp"));
        var outages = new List<Interval>();
        for (var tries = 0; outages.Count < a.ErpOutages && tries < 1000; tries++)
        {
            var s = start.AddHours(er.NextDouble() * a.Days * 24);
            var o = new Interval(s, s.AddHours(a.ErpOutageMinHours + (er.NextDouble() * (a.ErpOutageMaxHours - a.ErpOutageMinHours))));
            // 일부는 AS-IS 배치 시각(06:00)과 겹치는 게 현실적이지만, 겹침 여부는 시드에 맡긴다
            if (o.End < end && outages.All(x => x.End < o.Start || x.Start > o.End)) outages.Add(o);
        }
        outages.Sort((x, y) => x.Start.CompareTo(y.Start));

        // OCV 측정 트레이(하루 100개 고르게) — 셀 32개 IR 표준 잡음 z(두 모드 공통)
        var qr = new SeededRandom(SeededRandom.Derive(seed, "ocv"));
        var interval = TimeSpan.FromDays(1.0 / a.TraysPerDay);
        var ocv = new List<(DateTimeOffset, double[])>();
        for (var t = start; t < end; t += interval)
            ocv.Add((t, Enumerable.Range(0, 32).Select(_ => qr.NextGaussian()).ToArray()));
        var baseline = Enumerable.Range(0, 25).Select(i => new Subgroup(start.AddDays(-2).AddMinutes(i * 15),
            Enumerable.Range(0, 5).Select(_ => a.IrMeanMilliOhm + (a.IrSigmaMilliOhm * qr.NextGaussian())).ToList())).ToList();

        var cr = new SeededRandom(SeededRandom.Derive(seed, "claims"));
        var totalTrays = a.TraysPerDay * a.Days;
        var claims = Enumerable.Range(0, a.Claims).Select(_ => (cr.Next(0, totalTrays),
            DateTimeOffset.MinValue)).Select(c => (c.Item1, start + (interval * c.Item1) + TimeSpan.FromDays(a.ClaimDelayMinDays + (cr.NextDouble() * (a.ClaimDelayMaxDays - a.ClaimDelayMinDays))))).ToList();

        var mr = new SeededRandom(SeededRandom.Derive(seed, "moves"));
        var moves = new List<(int, DateTimeOffset, double)>();
        for (var d = 0; d < a.Days; d++)
            for (var k = 0; k < a.InventoryKeys; k++)
                for (var n = 0; n < a.MovementsPerKeyPerDay; n++)
                    moves.Add((k, start.AddDays(d + mr.NextDouble()), mr.NextDouble()));
        moves.Sort((x, y) => x.Item2.CompareTo(y.Item2));

        // 충방전기 생산 카운트(실제 가동 시간에만, 성능 93% 가정). 세 모드 공통 — OEE 차이는 비가동 기록에서만 생기게
        var counts = new Dictionary<string, IReadOnlyList<DateTimeOffset>>();
        foreach (var eq in EquipmentIds.Take(4))
        {
            var down = Interval.Union(stops.Where(s => s.Eq == eq).Select(s => new Interval(s.Start, s.End)).Concat(pm));
            var run = Interval.Subtract(new[] { new Interval(start, end) }, down);
            var list = new List<DateTimeOffset>();
            var acc = TimeSpan.Zero;
            var per = ChargerIdealPerTray / 0.93;
            foreach (var iv in run)
            {
                var t = iv.Start - acc;
                while (t + per <= iv.End)
                {
                    t += per;
                    list.Add(t);
                }
                acc = iv.End - t;
            }
            counts[eq] = list;
        }

        alarms.Sort((x, y) => x.At.CompareTo(y.At));
        return new World(start, end, pm, stops, alarms, recipeErrors, onsets, outages, ocv, claims, moves, baseline, counts);
    }

    private static int ReasonIndex(string eq, IRandom r) => eq switch
    {
        _ when eq.StartsWith("CHG", StringComparison.Ordinal) => r.Next(0, 2),
        "OCV-01" => 2,
        _ => 3 + r.Next(0, 2),
    };

    private static IEnumerable<RawAlarm> FaultAlarms(string eq, DateTimeOffset start, DateTimeOffset end, IRandom r)
    {
        // 원인 알람 1 + 연쇄 알람 2~6(30초 안) + 활성 중 같은 알람 반복(중복)
        var (root, children) = eq[..3] switch
        {
            "CHG" => (r.NextDouble() < 0.5 ? "CHG_OVERTEMP" : "CHG_COOLING_FAIL", new[] { "CHG_CH_VOLT_DEV", "CHG_CH_CURR_DEV", "CHG_CONTACT_NG" }),
            "AGR" => ("AGR_TEMP_DEV", Array.Empty<string>()),
            "OCV" => ("OCV_PROBE_NG", Array.Empty<string>()),
            _ => ("GRD_JAM", Array.Empty<string>()),
        };
        yield return new RawAlarm(eq, root, start, false);
        var codes = new List<string> { root };
        for (var k = 0; k < (children.Length == 0 ? 0 : 2 + r.Next(0, 5)); k++)
        {
            var c = children[r.Next(0, children.Length)];
            var at = start.AddSeconds(1 + r.Next(0, 25));
            yield return new RawAlarm(eq, c, at, false);
            codes.Add(c);
            for (var rep = 0; rep < r.Next(0, 5); rep++)
            {
                at = at.AddSeconds(5 + r.Next(0, 55));
                if (at < end) yield return new RawAlarm(eq, c, at, false);
            }
        }
        foreach (var c in codes.Distinct(StringComparer.Ordinal)) yield return new RawAlarm(eq, c, end, true);
    }

    private static double Exp(IRandom r, double ratePerUnit) => -Math.Log(1 - r.NextDouble()) / ratePerUnit;

    // ───────── 모드별 처리 ─────────
    private static ModeKpis Evaluate(PlantMode mode, World w, ImpactAssumptions a, IRandom r)
    {
        var micro = DowntimePolicy.Default.MicroStopThreshold;
        var real = w.Stops.Where(s => s.Length >= micro).ToList();

        // 1) 비가동 기록 → OEE
        var recorded = new List<(Stop Truth, DowntimeSpan? Span, bool HasReason, bool Classified, bool OnTime)>();
        if (mode == PlantMode.AsIs)
        {
            foreach (var s in real)
            {
                var p = s.Length < TimeSpan.FromMinutes(15) ? a.AsIsWriteProbShort : a.AsIsWriteProbLong;
                if (r.NextDouble() >= p)
                {
                    recorded.Add((s, null, false, false, false));
                    continue;
                }
                // 교대 끝에 기억으로: 시작은 10분 단위, 길이는 ±20% 오차 후 10분 단위(최소 10분)
                var st = Round10(s.Start);
                var mins = Math.Max(10, Math.Round(s.Length.TotalMinutes * (1 + (0.2 * r.NextGaussian())) / 10) * 10);
                var classified = r.NextDouble() >= a.AsIsUnclassifiedProb;
                recorded.Add((s, new DowntimeSpan(st, st.AddMinutes(mins), false, classified ? s.Reason.Code : Unclassified.Code), true, classified, false));
            }
        }
        else
        {
            // 수집기가 상태 변화를 빠짐없이 전달(20단계: 버퍼·재전송·멱등) → DowntimeTracker 가 정지를 연다/닫는다
            var ids = 0;
            var tracker = new DowntimeTracker(DowntimePolicy.Default, () => new Guid(++ids, 0x35, 0, new byte[8]));
            var events = new List<DowntimeEvent>();
            var truthById = new Dictionary<Guid, Stop>();
            foreach (var s in w.Stops.OrderBy(x => x.Start))
            {
                if (tracker.OnStateChanged(s.Eq, EquipmentState.Alarm, s.Start) is { } opened)
                {
                    events.Add(opened);
                    truthById[opened.Id] = s;
                }
                tracker.OnStateChanged(s.Eq, EquipmentState.Running, s.End);
            }
            foreach (var e in events.Where(e => !e.IsMicroStop))
            {
                var truth = truthById[e.Id];
                var u = r.NextDouble();
                if (u < a.ToBeOnTimeProb + a.ToBeLateProb)
                {
                    var at = u < a.ToBeOnTimeProb ? e.StartedAt.AddMinutes(1 + (r.NextDouble() * 28)) : e.DueAt.AddMinutes(5 + (r.NextDouble() * 235));
                    var reason = r.NextDouble() < a.ToBeUnclassifiedProb ? Unclassified : truth.Reason;
                    if (at <= w.End) e.RecordReason(reason, "op", at);
                }
            }
            foreach (var e in events.Where(e => !e.IsMicroStop))
                recorded.Add((truthById[e.Id], new DowntimeSpan(e.StartedAt, e.EndedAt, e.IsPlanned, e.ReasonCode),
                    e.HasReason, e.HasReason && !e.IsUnclassifiedReason, e.HasReason && e.RecordedAt <= e.DueAt));
            // 순간정지 판정(2분 미만 사유 면제)은 DowntimeEvent.Close 가 한 것 — 진실과 같아야 한다
            if (events.Count(e => e.IsMicroStop) != w.Stops.Count - real.Count)
                throw new InvalidOperationException("순간정지 판정이 진실과 다름");
        }

        double availTrue = 0, availRep = 0, oeeTrue = 0, oeeRep = 0;
        foreach (var eq in EquipmentIds.Take(4))
        {
            var counts = w.ChargerCounts[eq].Select((t, i) => new ProductionCount($"{eq}:{i}", t, 1, 1)).ToList();
            var truth = OeeCalculator.Calculate(new OeeInput(new Interval(w.Start, w.End), ChargerIdealPerTray, w.Pm,
                real.Where(s => s.Eq == eq).Select(s => new DowntimeSpan(s.Start, s.End, false, s.Reason.Code)).ToList(), counts));
            var rep = OeeCalculator.Calculate(new OeeInput(new Interval(w.Start, w.End), ChargerIdealPerTray, w.Pm,
                recorded.Where(x => x.Truth.Eq == eq && x.Span is not null).Select(x => x.Span!).ToList(), counts));
            availTrue += truth.Availability / 4;
            availRep += rep.Availability / 4;
            oeeTrue += truth.Oee / 4;
            oeeRep += rep.Oee / 4;
        }
        var totalDown = real.Sum(s => s.Length.TotalSeconds);
        var classifiedDown = recorded.Where(x => x.Classified).Sum(x => x.Truth.Length.TotalSeconds);
        var recordedRate = real.Count == 0 ? 1 : (double)recorded.Count(x => x.HasReason) / real.Count;
        // AS-IS 는 기한 개념이 없다(교대 끝 일괄 기록) → NaN(해당 없음)
        var onTimeRate = mode == PlantMode.AsIs ? double.NaN : real.Count == 0 ? 1 : (double)recorded.Count(x => x.OnTime) / real.Count;

        // 2) 레시피 오설정(주입)
        double recipeHours = 0;
        var recipeCells = 0;
        foreach (var (eq, at) in w.RecipeErrors)
        {
            if (mode == PlantMode.ToBe)
            {
                var d = RecipeInterlock.Evaluate(InterlockRequestFor(eq, a.WrongChargeCurrentA), ApprovedRecipe(w.Start));
                if (d.Allowed) throw new InvalidOperationException("시나리오 오류: 범위 밖 설정이 인터록을 통과");
                continue; // 첫 시작 요청에서 차단 → 발견 0h, 영향 셀 0
            }
            var firstOcv = at + FormationToOcv;
            var detected = NextReview(firstOcv);
            recipeHours += (detected - at).TotalHours;
            recipeCells += (int)Math.Floor((detected - at).TotalHours * 8 / 6.5) * 32;
        }

        // 3) IR 드리프트(주입) — 측정 순서대로 흘려 보며 감지
        var (driftHours, undetected, driftCells, falseAlarms) = Drift(mode, w, a);

        // 4) 역추적
        double traceMin = 0;
        var traceable = 0;
        foreach (var (seq, claimAt) in w.Claims)
        {
            var nextReuseEntry = w.Start + (TimeSpan.FromDays(1.0 / a.TraysPerDay) * (seq + a.TrayPool)) - FormationToOcv;
            var intact = claimAt < nextReuseEntry; // AS-IS: 같은 트레이가 다시 투입되면 셀 매핑 덮어씀
            if (mode == PlantMode.ToBe || intact) traceable++;
            traceMin += mode == PlantMode.ToBe ? a.ToBeTraceMinutes : (intact ? a.AsIsTraceHoursMapped : a.AsIsTraceHoursLost) * 60;
        }

        // 5) 재고 차이
        var (mismatchAvg, mismatchMax, inFlight) = Inventory(mode, w, a);

        // 6) 알람
        var (per10, peak, flood) = Alarms(mode, w);

        return new ModeKpis(mode, R(availTrue), R(availRep), R(oeeTrue), R(oeeRep), R(totalDown == 0 ? 0 : 1 - (classifiedDown / totalDown)),
            R(recordedRate), R(onTimeRate), real.Count, w.Stops.Count - real.Count,
            R(w.RecipeErrors.Count == 0 ? 0 : recipeHours / w.RecipeErrors.Count, 1), recipeCells,
            R(driftHours, 1), undetected, driftCells, falseAlarms,
            R(w.Claims.Count == 0 ? 1 : (double)traceable / w.Claims.Count), R(w.Claims.Count == 0 ? 0 : traceMin / w.Claims.Count, 1),
            R(mismatchAvg, 2), mismatchMax, inFlight, R(per10, 2), peak, R(flood));
    }

    private static (double AvgHours, int Undetected, int AffectedCells, int FalseAlarms) Drift(PlantMode mode, World w, ImpactAssumptions a)
    {
        var detectedAt = new DateTimeOffset?[w.DriftOnsets.Count];
        DateTimeOffset? FixAt(int i) => detectedAt[i]?.AddHours(a.FixHours);
        double Shift(DateTimeOffset t)
        {
            for (var i = 0; i < w.DriftOnsets.Count; i++)
            {
                var o = w.DriftOnsets[i];
                if (t >= o && (FixAt(i) is not { } f || t < f))
                    return a.DriftShiftSigma * a.IrSigmaMilliOhm * Math.Min(1, (t - o).TotalHours / a.DriftRampHours);
            }
            return 0;
        }
        int? Active(DateTimeOffset t)
        {
            for (var i = 0; i < w.DriftOnsets.Count; i++)
                if (t >= w.DriftOnsets[i] && detectedAt[i] is null) return i;
            return null;
        }
        bool InEpisode(DateTimeOffset t) =>
            Enumerable.Range(0, w.DriftOnsets.Count).Any(i => t >= w.DriftOnsets[i] && (FixAt(i) is not { } f || t < f.AddHours(2)));

        var affected = 0;
        var falseAlarms = 0;
        var monitor = new SpcMonitor("IR@OCV-01", XbarRLimits.FromBaseline(w.SpcBaseline));
        DateTimeOffset? nextReview = mode == PlantMode.AsIs ? NextReview(w.Start) : null;
        var day = new List<(DateTimeOffset At, int Ng)>();
        DateTimeOffset? lastFalse = null;
        foreach (var (at, z) in w.OcvTrays)
        {
            while (mode == PlantMode.AsIs && at >= nextReview)
            {
                // 일보 검토: 전 생산일(08:00~08:00) NG 율
                var to = nextReview!.Value.AddHours(-1);
                var covered = day.Where(x => x.At >= to.AddDays(-1) && x.At < to).ToList();
                var rate = covered.Count == 0 ? 0 : covered.Sum(x => x.Ng) / (32.0 * covered.Count);
                if (rate > a.AsIsNgReviewThreshold)
                {
                    if (Active(nextReview.Value) is { } i) detectedAt[i] = nextReview;
                    else if (!InEpisode(nextReview.Value)) falseAlarms++;
                }
                day.RemoveAll(x => x.At < to);
                nextReview = nextReview.Value.AddDays(1);
            }
            var shift = Shift(at);
            if (shift > 0) affected += 32;
            var ir = z.Select(v => a.IrMeanMilliOhm + shift + (a.IrSigmaMilliOhm * v)).ToList();
            day.Add((at, ir.Count(v => v > a.IrUslMilliOhm)));
            if (mode == PlantMode.ToBe)
            {
                var signals = monitor.Add(new Subgroup(at, ir.Take(5).ToList()));
                if (signals.Count > 0)
                {
                    if (Active(at) is { } i) detectedAt[i] = at;
                    else if (!InEpisode(at))
                    {
                        // 오경보는 '조사 1건' 단위로 센다: 직전 오경보 신호와 1시간 안이면 같은 조사(연속 점의 규칙 4 등)
                        if (lastFalse is not { } lf || at - lf > TimeSpan.FromHours(1)) falseAlarms++;
                        lastFalse = at;
                    }
                }
            }
        }
        var hours = 0.0;
        var undetected = 0;
        for (var i = 0; i < w.DriftOnsets.Count; i++)
        {
            if (detectedAt[i] is { } d) hours += (d - w.DriftOnsets[i]).TotalHours;
            else
            {
                undetected++;
                hours += (w.End - w.DriftOnsets[i]).TotalHours; // 기간 안에 못 찾음: 하한으로 계산
            }
        }
        return (w.DriftOnsets.Count == 0 ? 0 : hours / w.DriftOnsets.Count, undetected, affected, falseAlarms);
    }

    private static (double AvgPerDay, int Max, int InFlightChecks) Inventory(PlantMode mode, World w, ImpactAssumptions a)
    {
        // 키별 'MES 와 ERP 차이 상태'를 07:30 마다 센다(AS-07 지표: 일 재고 차이 건수)
        var diffUntil = new DateTimeOffset?[a.InventoryKeys]; // 차이가 풀리는 시각(null=없음, Max=월말 수작업까지)
        var inFlightChecks = 0;
        var checks = new List<int>();
        var moves = w.Movements;
        var mi = 0;
        for (var check = NextAt(w.Start, 7, 30); check < w.End; check = check.AddDays(1))
        {
            while (mi < moves.Count && moves[mi].At < check)
            {
                var (key, at, u) = moves[mi++];
                if (mode == PlantMode.AsIs)
                {
                    // 다음 06:00 배치로 전송. 배치 시각에 ERP 가 멈춰 있으면 그날 배치 전체가 조용히 누락(재시도 없음) → 월말까지 차이
                    var batch = NextAt(at, 6, 0);
                    if (w.ErpOutages.Any(o => batch >= o.Start && batch < o.End)) diffUntil[key] = DateTimeOffset.MaxValue;
                    if (u < a.AsIsDuplicateProb + a.AsIsManualErrorProb) diffUntil[key] = DateTimeOffset.MaxValue;
                }
                else
                {
                    // 즉시 전송. ERP 장애 중이면 아웃박스에서 재시도(24h 창 안 → 실패 큐 없음, 35단계) → 복구 시각에 반영.
                    // 대사는 전송 중(IN_FLIGHT)을 차이로 세지 않는다(27단계). 업무 거절만 사람이 처리할 때까지 차이.
                    if (u < a.ToBeRejectProb)
                    {
                        var resolved = at.AddHours(a.ToBeRejectResolveHours);
                        if (diffUntil[key] is not { } cur || cur < resolved) diffUntil[key] = resolved;
                    }
                }
            }
            if (mode == PlantMode.ToBe && w.ErpOutages.Any(o => check >= o.Start && check < o.End)) inFlightChecks++;
            checks.Add(diffUntil.Count(d => d is { } x && x > check));
        }
        return (checks.Count == 0 ? 0 : checks.Average(), checks.Count == 0 ? 0 : checks.Max(), inFlightChecks);
    }

    private static (double Per10, int Peak, double Flood) Alarms(PlantMode mode, World w)
    {
        if (mode == PlantMode.AsIs)
        {
            // 알람 미필터: PLC 가 올린 알람(재발·중복·연쇄·정보 포함)이 전부 운전원 화면에 뜬다
            var all = w.Alarms.Where(x => !x.Clear).Select(x => x.At);
            var m0 = AlarmFloodMetrics.Calculate(all, Array.Empty<Alarm>(), w.Start, w.End);
            return (m0.AveragePer10Min, m0.PeakPer10Min, m0.FloodTimeRatio);
        }
        var ids = 0;
        var mgr = new AlarmManager(AlarmDefs, AlarmPolicy.Default, () => new Guid(++ids, 0x36, 0, new byte[8]));
        var notified = new List<DateTimeOffset>();
        foreach (var x in w.Alarms)
        {
            if (x.Clear) mgr.Clear(x.Eq, x.Code, x.At);
            else if (mgr.Raise(x.Eq, x.Code, x.At).ShouldNotify) notified.Add(x.At);
        }
        var m = AlarmFloodMetrics.Calculate(notified, mgr.Alarms, w.Start, w.End);
        return (m.AveragePer10Min, m.PeakPer10Min, m.FloodTimeRatio);
    }

    private static InterlockRequest InterlockRequestFor(string eq, double wrongCurrent)
    {
        var sp = FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target);
        sp[FormationRecipeParameters.ChargeCurrentA] = wrongCurrent;
        return new InterlockRequest(new Equipment(eq, eq, EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5)),
            Routing.StandardFormation().First, "CELL-P55", "RCP-FORM-P55", 1, sp);
    }

    private static Recipe ApprovedRecipe(DateTimeOffset at)
    {
        var r = new Recipe("RCP-FORM-P55", OperationCodes.Formation, "CELL-P55");
        r.CreateDraft("maint.kim", at, "v1", FormationRecipeParameters.StandardP55());
        r.Submit(1);
        r.Approve(1, "qa.lee", at);
        return r;
    }

    /// <summary>다음 품질 일보 검토 시각(KST 09:00).</summary>
    private static DateTimeOffset NextReview(DateTimeOffset t) => NextAt(t, 9, 0);

    private static DateTimeOffset NextAt(DateTimeOffset t, int hour, int minute)
    {
        var k = t.ToOffset(Kst);
        var cand = new DateTimeOffset(k.Year, k.Month, k.Day, hour, minute, 0, Kst);
        return cand > k ? cand : cand.AddDays(1);
    }

    private static DateTimeOffset Round10(DateTimeOffset t)
    {
        var ticks = TimeSpan.FromMinutes(10).Ticks;
        return new DateTimeOffset((t.UtcTicks + (ticks / 2)) / ticks * ticks, TimeSpan.Zero).ToOffset(t.Offset);
    }

    private static double R(double v, int digits = 4) => double.IsNaN(v) ? v : Math.Round(v, digits);
}
