namespace Mes.Terminal.Presentation.Scanning;

/// <summary>
/// 키보드 웨지 판정 기준. 산업용 스캐너는 한 바코드를 보통 키 간격 5~30ms 로 보내고 끝에 Enter 를 붙인다.
/// 사람이 키보드로 치면 키 간격이 100ms 이상이다 → 최대 키 간격으로 "스캐너 / 수기" 를 가른다.
/// </summary>
public sealed record WedgeOptions(
    int MaxInterKeyMs = 50,
    int MinLength = 4,
    int MaxLength = 64,
    int ResetAfterMs = 1000,
    bool AllowManualEntry = false)
{
    public static WedgeOptions Default { get; } = new();
}

public enum ScanSource
{
    Scanner = 1,
    Manual = 2,
}

/// <summary>판정 결과. Text 가 있으면 확정된 스캔, RejectReason 이 있으면 버린 입력.</summary>
public sealed record WedgeResult(string? Text, ScanSource Source, WedgeRejectReason? RejectReason)
{
    public bool IsAccepted => Text is not null;
}

public enum WedgeRejectReason
{
    TooShort = 1,
    TooLong = 2,
    ManualEntryNotAllowed = 3,
}

/// <summary>
/// 키 입력(문자 + 단조 증가 타임스탬프 ms)을 받아 바코드 한 건으로 묶는다. 타이머·UI 의존 없음 → 리눅스에서 단위 테스트.
/// - 종결자: Enter(\r, \n) 또는 Tab. 그 전까지는 null(누적 중).
/// - 키 간격이 ResetAfterMs 를 넘으면 앞부분은 끊긴 조각으로 보고 버린다(스캐너 연결 순간 끊김 등).
/// - 수기 입력(느린 타이핑)은 기본 거부: AS-IS 의 "트레이 번호 수기 입력 오류" 를 막는다.
/// </summary>
public sealed class KeyboardWedgeDecoder
{
    private readonly WedgeOptions _o;
    private readonly System.Text.StringBuilder _buf = new();
    private long _last = -1;
    private long _maxGap;
    private bool _overflow;

    public KeyboardWedgeDecoder(WedgeOptions? options = null) => _o = options ?? WedgeOptions.Default;

    public WedgeOptions Options => _o;

    public WedgeResult? Feed(char c, long timestampMs)
    {
        if (c is '\r' or '\n' or '\t')
            return Complete();
        if (char.IsControl(c)) return null;

        if (_last >= 0)
        {
            var gap = timestampMs - _last;
            if (gap > _o.ResetAfterMs) Reset();
            else if (_buf.Length > 0) _maxGap = Math.Max(_maxGap, gap);
        }
        _last = timestampMs;
        if (_buf.Length >= _o.MaxLength) _overflow = true;
        else _buf.Append(c);
        return null;
    }

    public void Reset()
    {
        _buf.Clear();
        _maxGap = 0;
        _overflow = false;
    }

    private WedgeResult? Complete()
    {
        if (_buf.Length == 0 && !_overflow) return null;
        var text = _buf.ToString().Trim();
        var source = _maxGap <= _o.MaxInterKeyMs ? ScanSource.Scanner : ScanSource.Manual;
        var overflow = _overflow;
        Reset();
        _last = -1;
        if (overflow) return new(null, source, WedgeRejectReason.TooLong);
        if (text.Length < _o.MinLength) return new(null, source, WedgeRejectReason.TooShort);
        if (source == ScanSource.Manual && !_o.AllowManualEntry) return new(null, source, WedgeRejectReason.ManualEntryNotAllowed);
        return new(text, source, null);
    }
}
