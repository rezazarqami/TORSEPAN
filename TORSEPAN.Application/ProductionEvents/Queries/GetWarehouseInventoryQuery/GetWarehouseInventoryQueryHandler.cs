using MediatR;
using TORSEPAN.Application.Interfaces;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;

namespace TORSEPAN.Application.ProductionEvents.Queries.GetWarehouseInventory;

public sealed class GetWarehouseInventoryQueryHandler
    : IRequestHandler<GetWarehouseInventoryQuery, IReadOnlyCollection<GetWarehouseInventoryResponse>>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IOrderCustomerLookup? _orderCustomers;

    public GetWarehouseInventoryQueryHandler(
        IUnitOfWork unitOfWork, IOrderCustomerLookup? orderCustomers = null)
    {
        _unitOfWork = unitOfWork;
        _orderCustomers = orderCustomers;
    }

    public async Task<IReadOnlyCollection<GetWarehouseInventoryResponse>> Handle(
        GetWarehouseInventoryQuery request,
        CancellationToken cancellationToken)
    {
        IEnumerable<TORSEPAN.Domain.Entities.Handpan> handpans;
        if (request.HandpanId.HasValue)
        {
            var item = await _unitOfWork.Handpans.GetWarehouseInventoryItemAsync(request.HandpanId.Value);
            handpans = item is null ? [] : [item];
        }
        else
        {
            handpans = await _unitOfWork.Handpans.GetWarehouseInventorySummaryAsync();
        }

        var result = handpans.Select(x =>
        {
            var history = x.ProductionEvents
                .Concat(x.Assembly.ProductionEvents)
                .Concat(x.Assembly.TopBowl.ProductionEvents)
                .Concat(x.Assembly.BottomBowl.ProductionEvents)
                .DistinctBy(e => e.Id).ToList();
            var legacyRework = FineTuneRework.LegacyIds(history);
            var events = history.Where(e => !legacyRework.Contains(e.Id) &&
                    (e.Action != ProductionAction.QualityCheck || e.Result == EventResult.Completed))
                .Where(e => e.Action is ProductionAction.Dimple
                    or ProductionAction.Shape
                    or ProductionAction.Tune
                    or ProductionAction.FineTune
                    or ProductionAction.QualityCheck
                    or ProductionAction.Packaging)
                .GroupBy(e => e.Action)
                .ToDictionary(g => g.Key, g => g.ToList());

            var operations = new[]
            {
                (ProductionAction.Dimple, "دیمپل"),
                (ProductionAction.Shape, "شیپ"),
                (ProductionAction.Tune, "تیون"),
                (ProductionAction.FineTune, "فاین تیون"),
                (ProductionAction.QualityCheck, "QC"),
                (ProductionAction.Packaging, "بسته‌بندی")
            }.Select(operation =>
            {
                events.TryGetValue(operation.Item1, out var actionEvents);
                actionEvents ??= [];
                var latest = actionEvents.OrderByDescending(e => e.EventDate).FirstOrDefault();
                var names = actionEvents
                    .Select(e => string.IsNullOrWhiteSpace(e.User.FullName) ? e.User.UserName : e.User.FullName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct()
                    .ToList();

                return new WarehouseOperationResponse
                {
                    Operation = operation.Item2,
                    PerformedBy = names.Count == 0 ? "ثبت نشده" : string.Join("، ", names),
                    PerformedAt = latest?.EventDate ?? default
                };
            }).ToList();

            var packagingItems = x.ProductionEvents
                .Concat(x.Assembly.ProductionEvents)
                .Concat(x.Assembly.TopBowl.ProductionEvents)
                .Concat(x.Assembly.BottomBowl.ProductionEvents)
                .Where(e => e.Action == ProductionAction.Packaging &&
                    e.Description.StartsWith("PACKAGING_ITEMS:"))
                .OrderByDescending(e => e.EventDate)
                .SelectMany(e => e.Description["PACKAGING_ITEMS:".Length..]
                    .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct()
                .ToList();

            return new GetWarehouseInventoryResponse
            {
                HandpanId = x.Id,
                QualityWarehouseId = x.QualityWarehouseId,
                Version = x.OfflineVersion,
                SerialNumber = x.SerialNumber,
                Stage = x.Stage.ToString(),
                TopBowlCode = x.Assembly.TopBowl.ProductionCode,
                BottomBowlCode = TORSEPAN.Domain.Entities.LegacyStockRecord.DisplayCode(x.Assembly.BottomBowl.ProductionCode),
                HasDesign = DesignNames(x.Assembly.TopBowl.ProductionEvents) != "ساده",
                DesignName = request.HandpanId.HasValue ? DesignNames(x.Assembly.TopBowl.ProductionEvents) : null,
                BottomDesignName = request.HandpanId.HasValue ? DesignNames(x.Assembly.BottomBowl.ProductionEvents) : null,
                MaterialName = x.Assembly.TopBowl.Material.Name,
                ScaleName = x.FormatScaleName(x.Scale?.Name) + (x.Assembly.TopBowl.KnownNoteCount is int topNotes && x.Assembly.BottomBowl.KnownNoteCount is int bottomNotes ? $" ({topNotes}+{bottomNotes})" : ""),
                TopNoteCount = x.Assembly.TopBowl.KnownNoteCount,
                BottomNoteCount = x.Assembly.BottomBowl.KnownNoteCount,
                NoteCount = x.NoteCount ?? TORSEPAN.Domain.Entities.ScaleFamilyNames.Parse(x.Scale?.Name??"").NoteCount,
                CreatedAt = x.CreatedAt,
                WarehouseEntryDate = x.UpdatedAt,
                Operations = operations,
                PackagingItems = packagingItems
            };
        }).ToList();
        if (_orderCustomers is not null && result.Count > 0)
        {
            var names = await _orderCustomers.GetHandpanCustomerNamesAsync(result.Select(x => x.HandpanId).ToArray(), cancellationToken);
            foreach (var item in result)
                item.OrderCustomerName = names.GetValueOrDefault(item.HandpanId);
        }
        return result;
    }
    private static string DesignNames(IEnumerable<TORSEPAN.Domain.Entities.ProductionEvent> events)
    {
        var names = events.Where(e => e.Action == ProductionAction.Design && e.Result == EventResult.Completed)
            .OrderBy(e => e.EventDate).Select(e =>
            {
                var description = e.Description.StartsWith(TORSEPAN.Domain.Entities.LegacyStockRecord.Prefix)
                    ? e.Description[TORSEPAN.Domain.Entities.LegacyStockRecord.Prefix.Length..] : e.Description;
                var parts = description.Split(':');
                return parts.Length >= 3 ? parts[2] : "دیزاین‌شده";
            }).Distinct().ToList();
        return names.Count == 0 ? "ساده" : string.Join("، ", names);
    }

}
