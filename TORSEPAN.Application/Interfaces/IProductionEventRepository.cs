using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;

namespace TORSEPAN.Application.Interfaces;

public interface IProductionEventRepository
{
    Task<ProductionEvent?> GetByIdAsync(Guid id);
    Task<List<ProductionEvent>> GetByHandpanIdAsync(Guid handpanId);
    Task<List<ProductionEvent>> GetByBowlIdAsync(Guid bowlId);
    Task<List<ProductionEvent>> GetReportAsync(
        DateTime? from, DateTime? to, Guid? userId,
        ProductionAction? action, EventResult? result);
    // All results and dates are retained; only unrelated instruments are excluded.
    async Task<List<ProductionEvent>> GetInstrumentEventsAsync(IReadOnlyCollection<Guid> bowlIds,
        Guid? handpanId, CancellationToken cancellationToken = default)
    {
        var rows = await GetReportAsync(null, null, null, null, null);
        return rows.Where(x => x.BowlId.HasValue && bowlIds.Contains(x.BowlId.Value) ||
            handpanId.HasValue && x.HandpanId == handpanId).ToList();
    }
    // Bounded dashboard read: current reporting period plus history only for
    // bowls whose active queue age/performer needs it. Keep a default for adapters.
    async Task<List<ProductionEvent>> GetDashboardEventsAsync(DateTime from, DateTime? to,
        IReadOnlyCollection<Guid> stageBowlIds, bool warehouseOnly, CancellationToken cancellationToken = default)
    {
        var rows = await GetReportAsync(stageBowlIds.Count == 0 ? from : null,
            stageBowlIds.Count == 0 ? to : null, null, null, EventResult.Completed);
        return rows.Where(x => !x.Description.StartsWith("NOTE:") &&
            ((x.EventDate >= from && (!to.HasValue || x.EventDate < to.Value) &&
                (!warehouseOnly || x.Action == ProductionAction.Packaging && !x.BowlId.HasValue)) ||
             x.BowlId.HasValue && stageBowlIds.Contains(x.BowlId.Value))).ToList();
    }
    async Task<List<ProductionEvent>> GetFineTuneHistoryAsync(IReadOnlyCollection<Guid> handpanIds,
        DateTime before, CancellationToken cancellationToken = default)
    {
        if (handpanIds.Count == 0) return [];
        var fineTune = await GetReportAsync(null, before, null, ProductionAction.FineTune, EventResult.Completed);
        var quality = await GetReportAsync(null, before, null, ProductionAction.QualityCheck, null);
        return fineTune.Concat(quality)
            .Where(x => x.EventDate < before && x.HandpanId is Guid id && handpanIds.Contains(id))
            .ToList();
    }

    async Task<HashSet<Guid>> GetLegacyStockHandpanIdsAsync(IReadOnlyCollection<Guid> handpanIds,
        CancellationToken cancellationToken = default)
    {
        if (handpanIds.Count == 0) return [];
        var rows = await GetReportAsync(null, null, null, ProductionAction.Created, EventResult.Completed);
        return rows.Where(x => x.HandpanId.HasValue && handpanIds.Contains(x.HandpanId.Value) &&
                x.Description.StartsWith(LegacyStockRecord.ImportPrefix, StringComparison.Ordinal))
            .Select(x => x.HandpanId!.Value).ToHashSet();
    }

    Task AddAsync(ProductionEvent productionEvent);
    void Update(ProductionEvent productionEvent);
    void Remove(ProductionEvent productionEvent);
}
