using FactoryApp.Domain;
using FactoryApp.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FactoryApp.Web.Services;

public sealed record ParetoItem(string Code, int Count, double Share, double CumulativeShare);

public sealed class ParetoService(FactoryDbContext db)
{
    public const string UnknownCode = "UNKNOWN";
    // Tests match this SQL tag to fail only this query.
    public const string QueryTag = "failure-pareto";

    public async Task<IReadOnlyList<ParetoItem>> GetAsync(CancellationToken ct = default)
    {
        var rows = await db.TestRuns.AsNoTracking()
            .TagWith(QueryTag)
            .Where(t => t.Status == TestStatus.Failed)
            .GroupBy(t => t.FailureCode)
            .Select(g => new { Code = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var ordered = rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Code) ? UnknownCode : r.Code, StringComparer.Ordinal)
            .Select(g => (Code: g.Key, Count: g.Sum(r => r.Count)))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Code, StringComparer.Ordinal)
            .ToList();

        var total = ordered.Sum(r => r.Count);
        if (total == 0)
        {
            return [];
        }

        var items = new List<ParetoItem>(ordered.Count);
        var running = 0;
        foreach (var row in ordered)
        {
            running += row.Count;
            items.Add(new ParetoItem(row.Code, row.Count, (double)row.Count / total, (double)running / total));
        }

        return items;
    }
}
