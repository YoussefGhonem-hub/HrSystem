using FluentAssertions;
using HrSystem.Domain.Common;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Model;

/// <summary>
/// P0 model rules for multi-tenancy (PHASES_ROADMAP.md section 4). They read the EF model the API runs with.
/// Red ones are known failures, fixed in the phase named on them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ModelTests
{
    /// <summary>Reference data shared by every tenant on purpose (section 4.1). Adding to this list is a design decision.</summary>
    private static readonly HashSet<string> SharedLookups = new(StringComparer.Ordinal)
    {
        "Gender", "MaritalStatus", "EmployeeStatus", "ContractType", "AttendanceStatus",
        "PayrollStatus", "ReviewType", "ReviewStatus", "InvoiceStatus", "Country",
        "SubscriptionPlan", // MT-04: the platform plan catalog
        "TaxBracket", "SocialInsuranceRate", "GoalStatus", "GoalPriority", // MT-03
        "TaxYearSetting" // P7: per country and year, like TaxBracket
    };

    /// <summary>Platform-level tables: unique across the whole system on purpose.</summary>
    private static readonly HashSet<string> PlatformEntities = new(StringComparer.Ordinal)
    {
        "Organization", "SubscriptionPlan", "OrganizationInvoice",
        "RefreshToken", // a token hash is global by nature (P4)
        "UserDevice" // an FCM token is global by nature; registering moves it to the caller (P12)
    };

    private readonly SqlServerFixture _sql;

    public ModelTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Model_Every_Tenant_Entity_Has_Tenant_Query_Filter()
    {
        var model = await ModelAsync();

        var missing = TenantEntities(model)
            .Where(e => !SharedLookups.Contains(e.ClrType.Name))
            .Where(e => e.GetQueryFilter()?.Body.ToString().Contains(nameof(BaseEntity.TenantId)) != true)
            .Select(e => e.ClrType.Name);

        Lines(missing).Should().BeEmpty("every BaseEntity outside the shared-lookup list must be filtered by tenant");
    }

    [Fact]
    public async Task Model_Every_Entity_Has_Soft_Delete_Filter()
    {
        var model = await ModelAsync();

        var missing = SoftDeletableEntities(model)
            .Where(e => e.GetQueryFilter()?.Body.ToString().Contains(nameof(BaseEntity.IsDeleted)) != true)
            .Select(e => e.ClrType.Name);

        Lines(missing).Should().BeEmpty("soft-deleted rows must not come back in queries");
    }

    [Fact]
    public async Task Model_Unique_Indexes_On_Tenant_Entities_Include_TenantId()
    {
        var model = await ModelAsync();

        // An index is tenant-safe when it has TenantId, or a foreign key to a row that belongs to one tenant
        // (EmployeeId, BranchId, UserId...): two companies can never share that row.
        var offenders = TenantEntities(model)
            .Where(e => !SharedLookups.Contains(e.ClrType.Name) && !PlatformEntities.Contains(e.ClrType.Name))
            .SelectMany(e => e.GetIndexes().Where(i => i.IsUnique).Select(i => (Entity: e, Index: i)))
            .Where(x => !x.Index.Properties.Any(p => p.Name == nameof(BaseEntity.TenantId) || PointsToTenantRow(p)))
            .Select(x => Describe(x.Entity, x.Index));

        Lines(offenders).Should().BeEmpty("a unique index without TenantId lets one company block another (MT-08, MT-03)");
    }

    [Fact]
    public async Task Model_Unique_Indexes_On_Soft_Deletable_Entities_Filter_IsDeleted()
    {
        var model = await ModelAsync();

        var offenders = SoftDeletableEntities(model)
            .SelectMany(e => e.GetIndexes().Where(i => i.IsUnique).Select(i => (Entity: e, Index: i)))
            .Where(x => x.Index.GetFilter()?.Contains(nameof(BaseEntity.IsDeleted)) != true)
            .Select(x => Describe(x.Entity, x.Index));

        Lines(offenders).Should().BeEmpty("a deleted row must not block re-creating the same code or name");
    }

    [Fact]
    public void Model_No_Entity_Has_More_Than_One_Configuration()
    {
        var configType = typeof(IEntityTypeConfiguration<>);

        var duplicates = typeof(ApplicationDbContext).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false })
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == configType)
                .Select(i => (Entity: i.GetGenericArguments()[0], Config: t)))
            .GroupBy(x => x.Entity)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Name}: {string.Join(", ", g.Select(x => x.Config.FullName))}");

        Lines(duplicates).Should().BeEmpty("with two configurations the last one applied silently wins");
    }

    /// <summary>P3: columns removed by Cleanup_RemoveUnusedColumns. Bringing one back is a decision, not an accident.</summary>
    [Theory]
    [InlineData("Attendance", "OvertimeCalculation")]
    [InlineData("Attendance", "CheckOutPoint")]
    [InlineData("Branch", "WorkStartTime")]
    [InlineData("Branch", "WorkEndTime")]
    [InlineData("Branch", "WorkingDays")]
    [InlineData("Branch", "MaxEmployeeCapacity")]
    [InlineData("Branch", "AttendanceSetting")]
    [InlineData("Payslip", "PdfFilePath")]
    [InlineData("Payslip", "PdfFileUrl")]
    [InlineData("PayrollCycle", "Notes")]
    [InlineData("EmployeeLeaveTransaction", "LeaveBalance")]
    [InlineData("PermissionRequestDetail", "LeaveDeduction")]
    [InlineData("PermissionRequestDetail", "RejectionReason")]
    public async Task Model_Snapshot_Has_No_Removed_Columns(string entity, string member)
    {
        var model = await ModelAsync();
        var type = model.GetEntityTypes().Single(e => e.ClrType.Name == entity);

        type.FindProperty(member).Should().BeNull();
        type.FindNavigation(member).Should().BeNull();
        type.ClrType.GetProperty(member).Should().BeNull("the property was removed from the entity as well");
    }

    /// <summary>
    /// The model the API runs with must equal the last migration's snapshot: a configuration change
    /// with no migration (for example INF-02's duplicate configurations) fails here, not in production.
    /// </summary>
    [Fact]
    public async Task Model_Has_No_Changes_Missing_A_Migration()
    {
        var shared = await _sql.WorldAsync();
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel mutable)
        {
            snapshot = mutable.FinalizeModel();
        }

        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(),
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());

        Lines(differences.Select(d => d is Microsoft.EntityFrameworkCore.Migrations.Operations.ColumnOperation c
            ? $"{d.GetType().Name} {c.Schema}.{c.Table}.{c.Name}"
            : d.GetType().Name)).Should().BeEmpty("run dotnet ef migrations add for the model change");
    }

    private async Task<IModel> ModelAsync()
    {
        var shared = await _sql.WorldAsync();
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model;
    }

    private static IEnumerable<IEntityType> TenantEntities(IModel model) =>
        model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.BaseType is null && typeof(BaseEntity).IsAssignableFrom(e.ClrType));

    /// <summary>Entities whose deletes ApplyAuditing turns into IsDeleted = true. Plain BaseEntity rows are hard-deleted.</summary>
    private static IEnumerable<IEntityType> SoftDeletableEntities(IModel model) =>
        TenantEntities(model).Where(e => typeof(BaseAuditableEntity).IsAssignableFrom(e.ClrType));

    private static bool PointsToTenantRow(IProperty property) =>
        property.GetContainingForeignKeys().Any(fk =>
        {
            var principal = fk.PrincipalEntityType;
            return principal.ClrType == typeof(ApplicationUser) ||
                   (typeof(BaseEntity).IsAssignableFrom(principal.ClrType) &&
                    !SharedLookups.Contains(principal.ClrType.Name) &&
                    !PlatformEntities.Contains(principal.ClrType.Name));
        });

    private static string Describe(IEntityType entity, IIndex index) =>
        $"{entity.ClrType.Name}({string.Join(", ", index.Properties.Select(p => p.Name))})";

    /// <summary>One string, so a failure prints every offender, not only the first.</summary>
    private static string Lines(IEnumerable<string> items) => string.Join(Environment.NewLine, items);
}
