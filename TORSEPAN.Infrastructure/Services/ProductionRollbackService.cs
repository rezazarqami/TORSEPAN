using Microsoft.EntityFrameworkCore;
using TORSEPAN.Application.Interfaces;
using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;
using TORSEPAN.Infrastructure.Persistence;

namespace TORSEPAN.Infrastructure.Services;

public sealed class ProductionRollbackService(TORSEPANDbContext db) : IProductionRollbackService
{
    public async Task<bool> RollbackBowlAsync(Guid bowlId, CancellationToken ct, ProductionStage? expectedStage = null)
    {
        var bowl = await db.Bowls.Include(x => x.TopAssemblies).Include(x => x.BottomAssemblies)
            .FirstOrDefaultAsync(x => x.Id == bowlId, ct);
        if (bowl is null || (expectedStage.HasValue && bowl.Stage != expectedStage.Value) ||
            bowl.TopAssemblies.Any() || bowl.BottomAssemblies.Any()) return false;
        var transition = bowl.Stage switch
        {
            ProductionStage.WaitingForShape => (ProductionStage.WaitingForDimple, ProductionAction.Dimple),
            ProductionStage.WaitingForBake => (ProductionStage.WaitingForShape, ProductionAction.Shape),
            ProductionStage.WaitingForTune => (ProductionStage.WaitingForBake, ProductionAction.Furnace),
            ProductionStage.WaitingForGlue => (ProductionStage.WaitingForTune, ProductionAction.Tune),
            ProductionStage.WaitingForExportPackaging => (ProductionStage.WaitingForTune, ProductionAction.Tune),
            ProductionStage.ExportWarehouse => (ProductionStage.WaitingForExportPackaging, ProductionAction.Packaging),
            ProductionStage.Sold => (ProductionStage.ExportWarehouse, ProductionAction.Sale),
            _ => ((ProductionStage)(-1), (ProductionAction)(-1))
        };
        if ((int)transition.Item1 < 0) return false;
        var lastEvent = await db.ProductionEvents.Where(x => x.BowlId == bowl.Id && x.Action == transition.Item2 && !x.Description.StartsWith("NOTE:"))
            .OrderByDescending(x => x.EventDate).FirstOrDefaultAsync(ct);
        if (lastEvent is not null) db.ProductionEvents.Remove(lastEvent);
        if (bowl.Stage == ProductionStage.WaitingForShape) bowl.ResetScaleSelection();
        bowl.ChangeStage(transition.Item1);
        if (transition.Item1 == ProductionStage.ExportWarehouse) bowl.CompleteProduction();
        else bowl.MarkAsWaiting();
        await db.SaveChangesAsync(ct); return true;
    }

    public async Task<bool> RollbackHandpanAsync(Guid handpanId, CancellationToken ct)
    {
        var handpan = await db.Handpans.Include(x => x.Assembly).FirstOrDefaultAsync(x => x.Id == handpanId, ct);
        if (handpan is null) return false;
        var bowls = await db.Bowls.Where(x => x.Id == handpan.Assembly.TopBowlId || x.Id == handpan.Assembly.BottomBowlId).ToListAsync(ct);
        if (handpan.Stage == ProductionStage.Sold)
        {
            var saleEvents = await db.ProductionEvents
                .Where(x => x.HandpanId == handpan.Id && x.Action == ProductionAction.Sale &&
                            !x.Description.StartsWith("NOTE:"))
                .ToListAsync(ct);
            var saleDocuments = await db.AccountingDocuments
                .Where(x => x.HandpanId == handpan.Id && x.Type == AccountingDocumentType.Revenue)
                .ToListAsync(ct);
            db.ProductionEvents.RemoveRange(saleEvents);
            db.AccountingDocuments.RemoveRange(saleDocuments);
            foreach(var share in await db.SaleProfitEntries.Where(x=>x.HandpanId==handpan.Id&&x.ReversedAt==null).ToListAsync(ct))share.Reverse();
            handpan.ReturnToWarehouse();
            await db.SaveChangesAsync(ct);
            return true;
        }
        if (handpan.Stage == ProductionStage.FinishedWarehouse)
        {
            const string packagingPrefix = "PACKAGING_ITEMS:";
            var packagingEvent = await db.ProductionEvents
                .Where(x => x.HandpanId == handpan.Id && x.Action == ProductionAction.Packaging &&
                            x.Description.StartsWith(packagingPrefix))
                .OrderByDescending(x => x.EventDate)
                .FirstOrDefaultAsync(ct);
            if (packagingEvent is null) return false;

            var usedMaterials = packagingEvent.Description[packagingPrefix.Length..]
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
            if (usedMaterials.Count > 0)
            {
                var names = usedMaterials.Keys.ToArray();
                var materials = await db.Materials.Where(x => names.Contains(x.Name)).ToListAsync(ct);
                if (materials.Count != usedMaterials.Count) return false;
                foreach (var material in materials)
                    material.AddStock(usedMaterials[material.Name]);
            }

            db.ProductionEvents.Remove(packagingEvent);
            handpan.ChangeStage(ProductionStage.WaitingForPackaging);
            handpan.ChangeStatus(ProductionStatus.Waiting);
            foreach (var bowl in bowls)
            {
                bowl.ChangeStage(ProductionStage.WaitingForPackaging);
                bowl.MarkAsWaiting();
            }
            await db.SaveChangesAsync(ct);
            return true;
        }
        if (handpan.Stage == ProductionStage.GlueRoom)
        {
            var glueEvents = await db.ProductionEvents.Where(x => x.HandpanId == handpan.Id && x.Action == ProductionAction.Glue).ToListAsync(ct);
            db.ProductionEvents.RemoveRange(glueEvents);
            foreach (var bowl in bowls) { bowl.ChangeStage(ProductionStage.WaitingForGlue); bowl.MarkAsWaiting(); }
            db.Handpans.Remove(handpan); db.HandpanAssemblies.Remove(handpan.Assembly);
            await db.SaveChangesAsync(ct); return true;
        }
        var history = await db.ProductionEvents.Where(x => x.HandpanId == handpan.Id &&
                !x.Description.StartsWith("NOTE:"))
            .OrderByDescending(x => x.EventDate).ThenByDescending(x => x.Id).ToListAsync(ct);
        var latestQc = FineTuneRework.LatestQualityDecision(history);
        ProductionStage previous;
        ProductionEvent? undone;
        switch (handpan.Stage)
        {
            case ProductionStage.WaitingForFinalTune when latestQc?.Result == EventResult.Rejected:
                previous = ProductionStage.WaitingForQualityControl;
                undone = latestQc;
                break;
            case ProductionStage.WaitingForFinalTune:
                previous = ProductionStage.GlueRoom;
                undone = history.FirstOrDefault(e => e.Description == "Released from glue room");
                break;
            case ProductionStage.WaitingForQualityControl:
                previous = ProductionStage.WaitingForFinalTune;
                undone = history.FirstOrDefault(e => e.Result == EventResult.Completed &&
                    e.Action is ProductionAction.FineTune or ProductionAction.FineTuneRework);
                break;
            case ProductionStage.WaitingForPackaging:
                previous = ProductionStage.WaitingForQualityControl;
                undone = latestQc?.Result == EventResult.Completed ? latestQc : null;
                break;
            default:
                return false;
        }
        if (undone is not null) db.ProductionEvents.Remove(undone);
        handpan.ChangeStage(previous); handpan.ChangeStatus(ProductionStatus.Waiting);
        foreach (var bowl in bowls) { bowl.ChangeStage(previous); bowl.MarkAsWaiting(); }
        await db.SaveChangesAsync(ct); return true;
    }
}
