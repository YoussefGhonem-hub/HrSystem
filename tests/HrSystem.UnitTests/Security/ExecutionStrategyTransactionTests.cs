using System.Text.RegularExpressions;
using FluentAssertions;

namespace HrSystem.UnitTests.Security;

/// <summary>
/// ORG-01 (variant analysis): the DbContext runs with a retrying execution strategy, and EF Core refuses a
/// user-started transaction outside it ("does not support user-initiated transactions"), so such a call always
/// fails with 500. Every BeginTransactionAsync must sit inside CreateExecutionStrategy().ExecuteAsync.
/// </summary>
public sealed class ExecutionStrategyTransactionTests
{
    private static readonly Regex Begin = new(@"\bBeginTransaction(Async)?\s*\(", RegexOptions.Compiled);

    [Fact]
    public void All_User_Transactions_Run_Inside_Execution_Strategy()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var project in new[] { "HrSystem.API", "HrSystem.Application", "HrSystem.Infrustructure" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/bin/") || relative.Contains("/obj/") || relative.Contains("/Migrations/"))
                    continue;

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!Begin.IsMatch(lines[i]) || lines[i].TrimStart().StartsWith("//"))
                        continue;

                    // The strategy lambda opens a few lines above the transaction in every reviewed handler.
                    var window = string.Join('\n', lines.Skip(Math.Max(0, i - 30)).Take(Math.Min(i, 30) + 1));
                    if (!window.Contains("CreateExecutionStrategy") && !window.Contains(".ExecuteAsync("))
                        offenders.Add($"{relative}:{i + 1}");
                }
            }
        }

        offenders.Should().BeEmpty("a transaction outside the retrying execution strategy always throws (ORG-01)");
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HR-System.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("HR-System.sln not found above the test output.");
    }
}
