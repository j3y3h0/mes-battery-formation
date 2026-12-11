using System.Data;
using Mes.Application.Abstractions;
using Mes.Application.Measurements;
using Mes.Application.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Mes.Infrastructure.Measurements;

/// <summary>
/// MSSQL 전용 원시 포인트 쓰기: SqlBulkCopy(행 단위 INSERT 대신 TDS 벌크 스트림). EF AddRange 대비 처리량 비교는 docs/perf/MEASUREMENT_INGEST.md.
/// DbContext 와 같은 연결·트랜잭션을 쓴다(연결이 닫혀 있으면 연다).
/// </summary>
public sealed class SqlBulkMeasurementWriter : IMeasurementWriter
{
    public bool WritesImmediately => true;

    public async Task WriteAsync(IMesDbContext db, IReadOnlyList<MeasurementPoint> points, CancellationToken ct)
    {
        var ctx = (DbContext)db;
        var conn = (SqlConnection)ctx.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(ct);
        var tx = ctx.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction;
        using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.CheckConstraints, tx)
        {
            DestinationTableName = "MeasurementPoint",
            BatchSize = 10_000,
            BulkCopyTimeout = 120,
        };
        var table = new DataTable();
        table.Columns.Add("CellId", typeof(string));
        table.Columns.Add("EquipmentId", typeof(string));
        table.Columns.Add("At", typeof(DateTimeOffset));
        table.Columns.Add("VoltageV", typeof(float));
        table.Columns.Add("CurrentA", typeof(float));
        table.Columns.Add("TemperatureC", typeof(float));
        table.Columns.Add("CapacityAh", typeof(float));
        foreach (DataColumn c in table.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
        foreach (var p in points) table.Rows.Add(p.CellId, p.EquipmentId, p.At, p.VoltageV, p.CurrentA, p.TemperatureC, p.CapacityAh);
        await bulk.WriteToServerAsync(table, ct);
    }
}
