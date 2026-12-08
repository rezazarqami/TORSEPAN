using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;

namespace TORSEPAN.Domain.Production;

public static class FineTuneRework
{
    public const string Title = "فاین تیون مجدد";

    public static bool IsPastQualityControl(this ProductionStage stage) =>
        stage is ProductionStage.WaitingForPackaging or ProductionStage.Packaging or
            ProductionStage.FinishedWarehouse or ProductionStage.Sold or ProductionStage.ExportWarehouse;

    public static ProductionEvent? LatestQualityDecision(IEnumerable<ProductionEvent> history, bool approvedOnly = false) =>
        history.Where(e => e.Action == ProductionAction.QualityCheck &&
                (e.Result == EventResult.Completed || !approvedOnly && e.Result == EventResult.Rejected) &&
                !e.Description.StartsWith("NOTE:"))
            .OrderByDescending(e => e.EventDate).ThenByDescending(e => e.Id).FirstOrDefault();

    // Previous versions stored a correction as an ordinary fine tune. A rejected
    // QC opens a rework period and an approved QC closes it.
    public static IQueryable<ProductionEvent> LegacyEvents(
        IQueryable<ProductionEvent> events, IQueryable<ProductionEvent> history)
    {
        var decisions = history.Where(e => e.Action == ProductionAction.QualityCheck &&
            !e.Description.StartsWith("NOTE:") && !e.Description.StartsWith(LegacyStockRecord.Prefix));
        return events.Where(e => e.Action == ProductionAction.FineTune &&
            e.Result == EventResult.Completed && e.HandpanId.HasValue &&
            !e.Description.StartsWith("NOTE:") && !e.Description.StartsWith(LegacyStockRecord.Prefix) &&
            decisions.Any(rejection => rejection.HandpanId == e.HandpanId &&
                rejection.Result == EventResult.Rejected && rejection.EventDate < e.EventDate &&
                !decisions.Any(approval => approval.HandpanId == e.HandpanId &&
                    approval.Result == EventResult.Completed &&
                    approval.EventDate >= rejection.EventDate && approval.EventDate < e.EventDate)));
    }

    public static HashSet<Guid> LegacyIds(IEnumerable<ProductionEvent> history)
    {
        var result = new HashSet<Guid>();
        var awaitingApproval = new HashSet<Guid>();
        foreach (var e in history.Where(e => e.HandpanId.HasValue &&
                     (e.Action is ProductionAction.QualityCheck or ProductionAction.FineTune) &&
                     !e.Description.StartsWith("NOTE:") && !LegacyStockRecord.IsHistorical(e.Description))
                     .OrderBy(e => e.EventDate).ThenBy(e => e.Action == ProductionAction.QualityCheck ? 1 : 0)
                     .ThenBy(e => e.Result == EventResult.Completed ? 1 : 0))
        {
            var id = e.HandpanId!.Value;
            if (e.Action == ProductionAction.QualityCheck)
            {
                if (e.Result == EventResult.Rejected) awaitingApproval.Add(id);
                else if (e.Result == EventResult.Completed) awaitingApproval.Remove(id);
            }
            else if (e.Result == EventResult.Completed && awaitingApproval.Contains(id))
                result.Add(e.Id);
        }

        return result;
    }

    public static IQueryable<ProductionEvent> WithoutFineTuneRework(
        this IQueryable<ProductionEvent> events, IQueryable<ProductionEvent> history)
    {
        var legacyIds = LegacyEvents(events, history).Select(e => e.Id);
        return events.Where(e => e.Action != ProductionAction.FineTuneRework &&
            (e.Action != ProductionAction.FineTune || !legacyIds.Contains(e.Id)));
    }
}
