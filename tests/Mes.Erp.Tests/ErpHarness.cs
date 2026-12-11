using Mes.Application.Integration;
using Mes.Domain.Common;
using Mes.Erp.Mock;
using Mes.Infrastructure.Integration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mes.Erp.Tests;

/// <summary>가상 ERP 를 인프로세스(TestServer)로 띄우고 시계를 고정. MES 쪽은 실제 HttpErpClient 로 붙는다.</summary>
public sealed class ErpHarness : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;

    public ErpHarness(ManualClock clock)
    {
        Clock = clock;
        Erp = new ErpSimulator(() => clock.UtcNow);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton(Erp)));
        });
        Client = new HttpErpClient(_factory.CreateClient());
    }

    public ManualClock Clock { get; }
    public ErpSimulator Erp { get; }
    public IErpClient Client { get; }
    public HttpClient Raw => _factory.CreateClient();

    public void Dispose() => _factory.Dispose();
}
