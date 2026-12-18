using System.Security.Claims;
using TORSEPAN.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;
using TORSEPAN.Infrastructure.Persistence;

namespace TORSEPAN.API.Controllers;

[ApiController, Route("api/payroll-exclusions"), Authorize(Roles = "Administrator,ProductionManager")]
public sealed class PayrollExclusionsController(TORSEPANDbContext db) : ControllerBase
{
    private static readonly ProductionAction[] Allowed = [ProductionAction.Dimple, ProductionAction.Shape, ProductionAction.Tune, ProductionAction.Glue, ProductionAction.Design, ProductionAction.FineTune, ProductionAction.QualityCheck];

    [HttpGet("lookup")]
    public async Task<IActionResult> Lookup([FromQuery] string code, CancellationToken ct)
    {
        code = TORSEPAN.Application.ProductionCodeNormalizer.Normalize(code);
        if (code.Length == 0) return BadRequest("کد ساز یا کاسه را وارد کنید.");
        var bowl = await db.Bowls.AsNoTracking().FirstOrDefaultAsync(x => x.ProductionCode.Trim().ToUpper() == code, ct);
        var handpan = await db.Handpans.AsNoTracking().Include(x => x.Assembly)
            .FirstOrDefaultAsync(x => x.SerialNumber.Trim().ToUpper() == code || (bowl != null && (x.Assembly.TopBowlId == bowl.Id || x.Assembly.BottomBowlId == bowl.Id)), ct);
        if (bowl is null && handpan is null) return NotFound("کدی با این مشخصات پیدا نشد.");
        var bowlIds = handpan is null ? new[] { bowl!.Id } : new[] { handpan.Assembly.TopBowlId, handpan.Assembly.BottomBowlId };
        var assemblyId = handpan?.AssemblyId;
        var handpanId = handpan?.Id;
        var rows = await db.ProductionEvents.AsNoTracking().Include(x => x.User).Include(x => x.Bowl)
            .Where(x => x.Result == EventResult.Completed && Allowed.Contains(x.Action) &&
                ((x.BowlId.HasValue && bowlIds.Contains(x.BowlId.Value)) ||
                 (assemblyId.HasValue && x.AssemblyId == assemblyId) ||
                 (handpanId.HasValue && x.HandpanId == handpanId)))
            .WithoutFineTuneRework(db.ProductionEvents)
            .OrderBy(x => x.EventDate).Select(x => new { x.Id, x.Action, BowlCode = x.Bowl != null ? x.Bowl.ProductionCode : null, Performer = x.User.FullName, x.EventDate, x.IsPayrollExcluded }).ToListAsync(ct);
        var events = rows.Select(x => new { x.Id, Action = x.Action.ToString(), ActionTitle = Title(x.Action), x.BowlCode, x.Performer, x.EventDate, x.IsPayrollExcluded });
        return Ok(new { Code = handpan?.SerialNumber ?? bowl!.ProductionCode, Events = events });
    }

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] PayrollExclusionSave request, CancellationToken ct)
    {
        var ids = request.EventIds.Distinct().ToArray();
        var events = await db.ProductionEvents.Where(x => ids.Contains(x.Id) && Allowed.Contains(x.Action) && x.Result == EventResult.Completed).ToListAsync(ct);
        if (events.Count != ids.Length) return BadRequest("یک یا چند عملیات معتبر نیست.");
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (!request.Excluded && events.Any(x => x.Description.StartsWith(LegacyStockRecord.Prefix)))
            return BadRequest("دستمزد سازهای قدیمی قبلاً محاسبه شده و دوباره قابل محاسبه نیست.");
        foreach (var item in events) item.SetPayrollExcluded(request.Excluded, userId);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("batch")]
    public async Task<IActionResult> SaveBatch([FromBody] PayrollExclusionBatchSave request, CancellationToken ct)
    {
        if (request.Changes is null || request.Changes.Count == 0)
            return BadRequest("حداقل یک تغییر را انتخاب کنید.");
        if (request.Changes.Count > 500)
            return BadRequest("در هر مرحله حداکثر ۵۰۰ عملیات قابل تغییر است.");
        var ids = request.Changes.Select(x => x.EventId).Distinct().ToArray();
        if (ids.Length != request.Changes.Count)
            return BadRequest("هر عملیات فقط یک بار قابل انتخاب است.");
        var events = await db.ProductionEvents.Where(x => ids.Contains(x.Id) && Allowed.Contains(x.Action)
            && x.Result == EventResult.Completed).ToListAsync(ct);
        if (events.Count != ids.Length) return BadRequest("یک یا چند عملیات معتبر نیست.");
        var changes = request.Changes.ToDictionary(x => x.EventId, x => x.Excluded);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (events.Any(x => !changes[x.Id] && x.Description.StartsWith(LegacyStockRecord.Prefix)))
            return BadRequest("دستمزد سازهای قدیمی قبلاً محاسبه شده و دوباره قابل محاسبه نیست.");
        foreach (var item in events) item.SetPayrollExcluded(changes[item.Id], userId);
        // One SaveChanges call commits exclusions and restorations atomically.
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static string Title(ProductionAction action) => action switch { ProductionAction.Dimple => "Dimple", ProductionAction.Shape => "Shape", ProductionAction.Tune => "Tune", ProductionAction.Glue => "چسب", ProductionAction.Design => "Design", ProductionAction.FineTune => "Fine Tune", ProductionAction.QualityCheck => "کنترل کیفیت", _ => action.ToString() };
}
public sealed record PayrollExclusionSave(IReadOnlyCollection<Guid> EventIds, bool Excluded);

public sealed record PayrollExclusionChange(Guid EventId, bool Excluded);
public sealed record PayrollExclusionBatchSave(IReadOnlyCollection<PayrollExclusionChange> Changes);
