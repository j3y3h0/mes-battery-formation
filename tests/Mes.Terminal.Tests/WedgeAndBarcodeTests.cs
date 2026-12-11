using Mes.Terminal.Presentation.Scanning;

namespace Mes.Terminal.Tests;

public class WedgeAndBarcodeTests
{
    /// <summary>문자열을 gapMs 간격으로 치고 Enter. 마지막 결과를 돌려준다.</summary>
    internal static WedgeResult? Type(KeyboardWedgeDecoder d, string text, int gapMs, long start = 1000, char terminator = '\r')
    {
        var t = start;
        foreach (var c in text)
        {
            Assert.Null(d.Feed(c, t));
            t += gapMs;
        }
        return d.Feed(terminator, t);
    }

    [Fact]
    public void 스캐너_속도로_들어온_입력은_바코드로_확정()
    {
        var r = Type(new KeyboardWedgeDecoder(), "TD005", gapMs: 8);
        Assert.Equal(("TD005", ScanSource.Scanner), (r!.Text, r.Source));
        Assert.Equal("TD005", Type(new KeyboardWedgeDecoder(), "TD005", 8, terminator: '\t')!.Text);
    }

    [Fact]
    public void 사람이_친_느린_입력은_기본_거부_옵션이면_허용()
    {
        var r = Type(new KeyboardWedgeDecoder(), "TD005", gapMs: 180);
        Assert.Equal((null, WedgeRejectReason.ManualEntryNotAllowed), (r!.Text, r.RejectReason));
        var ok = Type(new KeyboardWedgeDecoder(new WedgeOptions(AllowManualEntry: true)), "TD005", gapMs: 180);
        Assert.Equal(("TD005", ScanSource.Manual), (ok!.Text, ok.Source));
    }

    [Fact]
    public void 한_글자만_느려도_수기로_본다_경계는_MaxInterKeyMs_포함()
    {
        var d = new KeyboardWedgeDecoder();
        d.Feed('T', 0); d.Feed('D', 50); d.Feed('0', 100); d.Feed('0', 150); d.Feed('5', 200);
        Assert.Equal(ScanSource.Scanner, d.Feed('\r', 205)!.Source); // 간격 정확히 50ms = 스캐너

        d.Feed('T', 1000); d.Feed('D', 1010); d.Feed('0', 1061); d.Feed('0', 1070); d.Feed('5', 1080);
        Assert.Equal(WedgeRejectReason.ManualEntryNotAllowed, d.Feed('\r', 1085)!.RejectReason);
    }

    [Fact]
    public void 오래_멈춘_앞조각은_버리고_뒤_스캔만_쓴다()
    {
        var d = new KeyboardWedgeDecoder();
        d.Feed('X', 0); d.Feed('Y', 5); // 끊긴 조각
        var r = Type(d, "TD006", gapMs: 5, start: 5000);
        Assert.Equal("TD006", r!.Text);
    }

    [Fact]
    public void 빈_엔터는_무시_짧거나_긴_입력은_거부()
    {
        var d = new KeyboardWedgeDecoder();
        Assert.Null(d.Feed('\r', 0));
        Assert.Equal(WedgeRejectReason.TooShort, Type(d, "T1", 5)!.RejectReason);
        Assert.Equal(WedgeRejectReason.TooLong, Type(new KeyboardWedgeDecoder(new WedgeOptions(MaxLength: 8)), "TD0000000001", 5)!.RejectReason);
        Assert.Null(d.Feed('\u0002', 10)); // STX 같은 제어 문자(스캐너 프리픽스)는 버림
    }

    [Theory]
    [InlineData("TD005", BarcodeKind.Tray, "TD005")]
    [InlineData(" td005 ", BarcodeKind.Tray, "TD005")]
    [InlineData("T0001", BarcodeKind.Tray, "T0001")]
    [InlineData("CD05000001", BarcodeKind.Cell, "CD05000001")]
    [InlineData("cmd:out", BarcodeKind.Command, "OUT")]
    [InlineData("CMD:IN", BarcodeKind.Command, "IN")]
    [InlineData("CMD:REBOOT", BarcodeKind.Unknown, "CMD:REBOOT")]
    [InlineData("U:OP.PARK", BarcodeKind.Badge, "op.park")]
    [InlineData("U:", BarcodeKind.Unknown, "U:")]
    [InlineData("TD5", BarcodeKind.Unknown, "TD5")]
    [InlineData("TDX001", BarcodeKind.Unknown, "TDX001")]
    [InlineData("", BarcodeKind.Unknown, "")]
    public void 바코드_분류(string raw, BarcodeKind kind, string value)
    {
        var b = BarcodeParser.Parse(raw);
        Assert.Equal((kind, value), (b.Kind, b.Value));
    }
}
