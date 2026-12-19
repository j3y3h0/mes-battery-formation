using System.Net;
using Mes.Application.Integration;
using Mes.Contracts;
using Mes.Infrastructure.Integration;

namespace Mes.Erp.Tests;

public class AckTests
{
    private sealed class Handler(string? body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (body is null) throw new TaskCanceledException("timeout", null, new CancellationToken(true));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static async Task<ErpAck> Send(string? body)
    {
        using var http = new HttpClient(new Handler(body)) { BaseAddress = new Uri("http://localhost/") };
        return await new HttpErpClient(http).SendInventoryMovementAsync(
            new("INV:1", "Receive", "CELL-P55", 1, "OUTSIDE", "F1-IN", DateTimeOffset.UnixEpoch, null));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"messageId":"INV:2","status":"ACCEPTED"}""")]
    [InlineData("""{"messageId":"INV:1","status":"UNKNOWN"}""")]
    public async Task InvalidAckCannotCompleteOutbox(string body) =>
        Assert.Equal("INVALID_ACK", (await Send(body)).ErrorCode);

    [Fact]
    public async Task TimeoutCanBeRetried() => await Assert.ThrowsAsync<ErpUnavailableException>(() => Send(null));
}
