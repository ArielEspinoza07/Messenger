using ArielEspinoza.Messenger.EntityFrameworkCore.IntegrationTests;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using Npgsql;

using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

// One container per database server for the whole run; each test creates a database of its own in it.
[assembly: AssemblyFixture(typeof(PostgreSqlServer))]
[assembly: AssemblyFixture(typeof(SqlServerServer))]
[assembly: Trait("Category", "Integration")]

namespace ArielEspinoza.Messenger.EntityFrameworkCore.IntegrationTests;

public interface IDatabaseServer
{
    // Points the options at the named database, which EnsureCreated creates.
    void Use(DbContextOptionsBuilder options, string database);
}

public sealed class PostgreSqlServer : IDatabaseServer, IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public void Use(DbContextOptionsBuilder options, string database) =>
        options.UseNpgsql(new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString);

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed class SqlServerServer : IDatabaseServer, IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public void Use(DbContextOptionsBuilder options, string database) =>
        options.UseSqlServer(new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = database }.ConnectionString);

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}