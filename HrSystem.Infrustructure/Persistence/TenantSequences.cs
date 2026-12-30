using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace HrSystem.Infrustructure.Persistence;

/// <summary>
/// Atomic per-organization counters (MT-08). <see cref="NextAsync"/> increments the row under an update lock
/// (MERGE ... HOLDLOCK), so concurrent callers always get different values. Inside a transaction the increment
/// is rolled back with it, and callers of the same tenant wait for each other until it commits.
/// </summary>
public static class TenantSequences
{
    public const string EmployeeCode = "EmployeeCode";

    /// <param name="seed">The highest value already used, read only when the counter does not exist yet.</param>
    public static async Task<int> NextAsync(
        ApplicationDbContext context, Guid tenantId, string name, Func<Task<int>> seed, CancellationToken cancellationToken)
    {
        var start = await context.Set<HrSystem.Domain.Entities.Organization.TenantSequence>()
            .AsNoTracking()
            .AnyAsync(s => s.TenantId == tenantId && s.Name == name, cancellationToken)
            ? 0
            : await seed();

        var connection = context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            MERGE [TenantSequences] WITH (HOLDLOCK) AS t
            USING (SELECT @tenant AS TenantId, @name AS Name) AS s
                ON t.TenantId = s.TenantId AND t.Name = s.Name
            WHEN MATCHED THEN UPDATE SET Value = t.Value + 1
            WHEN NOT MATCHED THEN INSERT (TenantId, Name, Value) VALUES (s.TenantId, s.Name, @start + 1)
            OUTPUT inserted.Value;
            """;
        AddParameter(command, "@tenant", tenantId);
        AddParameter(command, "@name", name);
        AddParameter(command, "@start", start);

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
