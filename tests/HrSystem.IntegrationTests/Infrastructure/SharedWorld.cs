namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// One API + database with the <see cref="TenantWorld"/> built, shared by the tests of a run.
/// Tests may add rows to it, but never change or delete fixture rows; such tests create their own database.
/// </summary>
public sealed class SharedWorld : IAsyncDisposable
{
    private SharedWorld(HrApiFactory factory, TenantWorld world)
    {
        Factory = factory;
        World = world;
        Api = new ApiClient(factory);
    }

    public HrApiFactory Factory { get; }
    public TenantWorld World { get; }
    public ApiClient Api { get; }

    public static async Task<SharedWorld> CreateAsync(SqlServerFixture sql, string environment = "Testing")
    {
        var factory = new HrApiFactory(sql.NewDatabaseConnectionString(), environment, seedDemoFlag: false);
        factory.Start();
        var world = await TenantFixture.BuildAsync(factory);
        return new SharedWorld(factory, world);
    }

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}
