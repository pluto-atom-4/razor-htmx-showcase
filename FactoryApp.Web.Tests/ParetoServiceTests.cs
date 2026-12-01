using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using FactoryApp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Tests;

[Trait("Category", "Integration")]
public class ParetoServiceTests(SqlFixture sql) : IClassFixture<SqlFixture>
{
    [Fact]
    public async Task Counts_only_failed_runs_per_code()
    {
        await ResetAsync();
        await SeedAsync(
            (TestStatus.Failed, "LEAK"), (TestStatus.Failed, "LEAK"), (TestStatus.Failed, "LEAK"),
            (TestStatus.Failed, "TIMEOUT"), (TestStatus.Failed, "TIMEOUT"),
            (TestStatus.Failed, "OTHER"),
            (TestStatus.Passed, null), (TestStatus.Running, "LEAK"), (TestStatus.Pending, null));

        var items = await ReadAsync();

        Assert.Collection(items,
            i => AssertItem(i, "LEAK", 3, 0.5, 0.5),
            i => AssertItem(i, "TIMEOUT", 2, 1.0 / 3, 5.0 / 6),
            i => AssertItem(i, "OTHER", 1, 1.0 / 6, 1.0));
    }

    [Fact]
    public async Task Shares_sum_to_one_and_cumulative_ends_at_one()
    {
        await ResetAsync();
        await SeedAsync((TestStatus.Failed, "LEAK"), (TestStatus.Failed, "OTHER"), (TestStatus.Failed, "TIMEOUT"));

        var items = await ReadAsync();

        Assert.Equal(1.0, items.Sum(i => i.Share), 10);
        Assert.Equal(1.0, items.Last().CumulativeShare);
    }

    [Fact]
    public async Task Equal_counts_are_ordered_by_code()
    {
        await ResetAsync();
        await SeedAsync(
            (TestStatus.Failed, "TIMEOUT"), (TestStatus.Failed, null), (TestStatus.Failed, "LEAK"),
            (TestStatus.Failed, "OTHER"), (TestStatus.Failed, "OTHER"));

        var items = await ReadAsync();

        Assert.Equal(new[] { "OTHER", "LEAK", "TIMEOUT", "UNKNOWN" }, items.Select(i => i.Code).ToArray());
    }

    [Fact]
    public async Task Failed_runs_without_a_code_count_as_UNKNOWN()
    {
        await ResetAsync();
        await SeedAsync((TestStatus.Failed, null), (TestStatus.Failed, ""), (TestStatus.Failed, "   "), (TestStatus.Failed, "LEAK"));

        var items = await ReadAsync();

        Assert.Collection(items,
            i => AssertItem(i, "UNKNOWN", 3, 0.75, 0.75),
            i => AssertItem(i, "LEAK", 1, 0.25, 1.0));
    }

    [Fact]
    public async Task No_failed_runs_returns_an_empty_list()
    {
        await ResetAsync();
        await SeedAsync((TestStatus.Passed, null));

        Assert.Empty(await ReadAsync());
    }

    private FactoryDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FactoryDbContext>().UseSqlServer(sql.ConnectionString).Options);

    private async Task ResetAsync()
    {
        await using var ctx = CreateContext();
        await ctx.WorkflowHistory.ExecuteDeleteAsync();
        await ctx.TestRuns.ExecuteDeleteAsync();
        await ctx.Parts.ExecuteDeleteAsync();
        await ctx.Builds.ExecuteDeleteAsync();
    }

    private async Task SeedAsync(params (TestStatus Status, string? FailureCode)[] runs)
    {
        await using var ctx = CreateContext();
        var build = new Build { Id = Guid.NewGuid(), Name = "Test build", WorkflowInstanceId = Guid.NewGuid() };
        ctx.Builds.Add(build);
        foreach (var run in runs)
        {
            ctx.TestRuns.Add(new TestRun
            {
                Id = Guid.NewGuid(),
                BuildId = build.Id,
                Status = run.Status,
                FailureCode = run.FailureCode,
            });
        }
        await ctx.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<ParetoItem>> ReadAsync()
    {
        await using var ctx = CreateContext();
        return await new ParetoService(ctx).GetAsync();
    }

    private static void AssertItem(ParetoItem item, string code, int count, double share, double cumulativeShare)
    {
        Assert.Equal(code, item.Code);
        Assert.Equal(count, item.Count);
        Assert.Equal(share, item.Share, 10);
        Assert.Equal(cumulativeShare, item.CumulativeShare, 10);
    }
}
