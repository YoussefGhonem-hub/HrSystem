using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// A real SQL Server for the whole test run, so query filters, unique indexes and the retrying
/// execution strategy behave as in production. Each test gets its own database named hrtest_{guid}.
/// The server is LocalDB by default; set HR_TEST_SQL to a server-level connection string to use
/// another SQL Server (for example in CI). Only databases this fixture names are ever dropped.
/// </summary>
public sealed partial class SqlServerFixture : IAsyncLifetime
{
    public const string DatabasePrefix = "hrtest_";

    public const string LocalDbServer =
        @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";

    private readonly string _server = Environment.GetEnvironmentVariable("HR_TEST_SQL") ?? LocalDbServer;
    private readonly ConcurrentBag<string> _created = new();
    private readonly SemaphoreSlim _worldLock = new(1, 1);
    private SharedWorld? _world;

    public async Task InitializeAsync()
    {
        // Leftovers from a run that crashed before cleanup. The name pattern is exact, so nothing else matches.
        var stale = new List<string>();
        await using (var conn = await OpenMasterAsync())
        await using (var cmd = new SqlCommand(
                         "SELECT name FROM sys.databases WHERE name LIKE 'hrtest[_]%'", conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                if (OwnDatabaseName().IsMatch(name))
                {
                    stale.Add(name);
                }
            }
        }

        foreach (var name in stale)
        {
            await DropAsync(name);
        }
    }

    public async Task DisposeAsync()
    {
        if (_world is not null)
        {
            await _world.DisposeAsync();
        }

        SqlConnection.ClearAllPools();
        foreach (var name in _created.Distinct())
        {
            await DropAsync(name);
        }
    }

    /// <summary>A connection string to a new, not-yet-created database. It is dropped at the end of the run.</summary>
    public string NewDatabaseConnectionString()
    {
        var name = $"{DatabasePrefix}{Guid.NewGuid():N}";
        _created.Add(name);
        return ConnectionStringFor(_server, name);
    }

    /// <summary>
    /// The connection string for database <paramref name="name"/> on <paramref name="server"/>. When
    /// HR_TEST_DB_DIR is set, the database files are created in that folder instead of the server's
    /// default one (LocalDB's is the user profile on C:). DROP DATABASE deletes them as usual.
    /// </summary>
    public static string ConnectionStringFor(string server, string name)
    {
        var builder = new SqlConnectionStringBuilder(server) { InitialCatalog = name };
        var folder = Environment.GetEnvironmentVariable("HR_TEST_DB_DIR");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Directory.CreateDirectory(folder);
            builder.AttachDBFilename = Path.Combine(Path.GetFullPath(folder), $"{name}.mdf");
        }

        return builder.ConnectionString;
    }

    /// <summary>The <see cref="SharedWorld"/>, built on first use and shared by the run.</summary>
    public async Task<SharedWorld> WorldAsync()
    {
        await _worldLock.WaitAsync();
        try
        {
            return _world ??= await SharedWorld.CreateAsync(this);
        }
        finally
        {
            _worldLock.Release();
        }
    }

    private async Task<SqlConnection> OpenMasterAsync()
    {
        var conn = new SqlConnection(new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private async Task DropAsync(string name)
    {
        if (!OwnDatabaseName().IsMatch(name))
        {
            throw new InvalidOperationException($"Refusing to drop a database the tests did not create: {name}");
        }

        await using var conn = await OpenMasterAsync();
        await using var cmd = new SqlCommand(
            $"IF DB_ID('{name}') IS NOT NULL BEGIN " +
            $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END", conn);
        cmd.CommandTimeout = 120;
        await cmd.ExecuteNonQueryAsync();
    }

    [GeneratedRegex("^hrtest_[0-9a-f]{32}$")]
    private static partial Regex OwnDatabaseName();
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SqlServer";
}
