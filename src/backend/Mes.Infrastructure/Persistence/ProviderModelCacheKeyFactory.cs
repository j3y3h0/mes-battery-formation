using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Mes.Infrastructure.Persistence;

/// <summary>모델 캐시를 제공자별로 분리(같은 프로세스에서 SQLite·MSSQL 을 모두 쓰는 테스트 대비).</summary>
internal sealed class ProviderModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => (context.GetType(), context.Database.ProviderName, designTime);
}
