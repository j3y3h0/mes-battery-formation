using Mes.Application.Tests;
using Mes.Contracts;
using Mes.Infrastructure.Seed;

namespace Mes.Erp.Tests;

public class OrderFeedTests
{
    [Fact]
    public async Task CancellationBeforeFirstPollCannotCreateExecutableOrder()
    {
        using var fixture = new MesFixture();
        var service = fixture.WorkOrders();
        var order = new ErpWorkOrderDto("PO-CANCEL", FactorySeed.Item, 10, new DateOnly(2027, 1, 2), "F1", "CANCELLED");
        Assert.Equal("Cancelled", (await service.ReceiveFromErpAsync(order)).Status);
        Assert.Equal("Cancelled", (await service.ReceiveFromErpAsync(order)).Status);
    }
}
