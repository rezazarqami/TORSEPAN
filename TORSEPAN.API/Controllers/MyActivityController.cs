using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;
using TORSEPAN.Infrastructure.Persistence;

namespace TORSEPAN.API.Controllers;
[ApiController,Route("api/me/activity"),Authorize]
public sealed class MyActivityController(TORSEPANDbContext db, IConfiguration? configuration = null) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery]DateTime? from=null,[FromQuery]DateTime? to=null,
        [FromQuery]int page=1,CancellationToken ct=default)
    {
        var today=DateTime.UtcNow.AddHours(3.5).Date;
        var calendar=new PersianCalendar();
        var start=(from??calendar.ToDateTime(calendar.GetYear(today),calendar.GetMonth(today),1,0,0,0,0)).Date;
        var end=(to??today).Date;
        if(start.Year<1900||start>end||end-start>TimeSpan.FromDays(366)||page<1||page>100000||end.Year>=9999)
            return BadRequest("بازه معتبر تا حداکثر یک سال انتخاب کنید.");
        var startUtc=DateTime.SpecifyKind(start.AddHours(-3.5),DateTimeKind.Utc);
        var endUtc=DateTime.SpecifyKind(end.AddDays(1).AddHours(-3.5),DateTimeKind.Utc);
        var userId=Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        // The client cannot choose a user ID. Filtering happens before paging or aggregation.
        var query=db.ProductionEvents.AsNoTracking().Where(x=>x.UserId==userId&&x.EventDate>=startUtc&&x.EventDate<endUtc
            &&!x.Description.StartsWith("NOTE:") && !x.Description.StartsWith("LEGACY_STOCK:")&&x.Description!="Released from glue room"
            &&x.Action!=ProductionAction.Sale&&x.Action!=ProductionAction.Created&&x.Action!=ProductionAction.Packaging);
        var legacyRework = FineTuneRework.LegacyEvents(query, db.ProductionEvents).Select(e => e.Id);
        var classified = query.Select(e => new
        {
            Event = e,
            Action = e.Action == ProductionAction.FineTune && legacyRework.Contains(e.Id)
                ? ProductionAction.FineTuneRework : e.Action
        });
        var total=await query.CountAsync(ct);
        var completed=await query.CountAsync(x=>x.Result==EventResult.Completed,ct);
        var summaryRows=await classified.Where(x=>x.Event.Result==EventResult.Completed).GroupBy(x=>new{
                x.Action,
                BowlType=x.Event.Bowl!=null?(BowlType?)x.Event.Bowl.BowlType:null,
                IsExport=EF.Functions.ILike(x.Event.Description,"%export%")||
                    (x.Event.Handpan!=null&&x.Event.Handpan.ExportWarehouseLocation.HasValue)||
                    (x.Event.Bowl!=null&&x.Event.Bowl.ExportWarehouseLocation.HasValue)
            }).Select(x=>new{x.Key.Action,x.Key.BowlType,x.Key.IsExport,Count=x.Count()})
            .OrderByDescending(x=>x.Count).ToListAsync(ct);
        var rows=await classified.OrderByDescending(x=>x.Event.EventDate).ThenBy(x=>x.Event.Id)
            .Skip((page-1)*50).Take(50).Select(x=>new{
                x.Event.Id,x.Event.EventDate,x.Action,x.Event.Result,x.Event.Duration,x.Event.Description,
                Code=x.Event.Bowl!=null?x.Event.Bowl.ProductionCode:x.Event.Handpan!=null?x.Event.Handpan.SerialNumber:
                    x.Event.Assembly!=null?x.Event.Assembly.TopBowl.ProductionCode+" / "+x.Event.Assembly.BottomBowl.ProductionCode:"",
                BowlType=x.Event.Bowl!=null?(BowlType?)x.Event.Bowl.BowlType:null,
                IsExport=EF.Functions.ILike(x.Event.Description,"%export%")||
                    (x.Event.Handpan!=null&&x.Event.Handpan.ExportWarehouseLocation.HasValue)||
                    (x.Event.Bowl!=null&&x.Event.Bowl.ExportWarehouseLocation.HasValue)
            }).ToListAsync(ct);
        return Ok(new{From=start,To=end,Total=total,Completed=completed,Page=page,PageSize=50,
            Summary=summaryRows.Select(x=>new{Operation=OperationLabel(x.Action,x.BowlType,x.IsExport),x.Count}),
            Items=rows.Select(x=>new{
                x.Id,x.EventDate,x.Code,
                Operation=OperationLabel(x.Action,x.BowlType,x.IsExport),
                Result=Result(x.Result),
                Duration=x.Duration.HasValue?(x.Duration==OperationDuration.Over60?"بیش از ۶۰ دقیقه":$"{(int)x.Duration.Value*5} دقیقه"):"—",
                Details=Details(x.Description)
            })});
    }

    [HttpGet("payroll")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Payroll([FromQuery]DateTime? from=null,[FromQuery]DateTime? to=null,CancellationToken ct=default)
    {
        var userId=Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var account = await db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.ShowMyPayroll, x.FullName }).FirstOrDefaultAsync(ct);
        var enabled = account is { ShowMyPayroll: true } && !PayrollEligibility.IsWorkshopManager(account.FullName);
        var canManageExpenses = await CanManageExpensesAsync(db, configuration, User, userId, ct);
        if (!enabled && !canManageExpenses) return Ok(new { Enabled = false, Total = 0m, Lines = Array.Empty<object>() });
        var today=DateTime.UtcNow.AddHours(3.5).Date;var calendar=new PersianCalendar();
        var start=(from??calendar.ToDateTime(calendar.GetYear(today),calendar.GetMonth(today),1,0,0,0,0)).Date;var end=(to??today).Date;
        if(start.Year<1900||start>end||end-start>TimeSpan.FromDays(366))return BadRequest("بازه معتبر تا حداکثر یک سال انتخاب کنید.");
        var startUtc=DateTime.SpecifyKind(start.AddHours(-3.5),DateTimeKind.Utc);var endUtc=DateTime.SpecifyKind(end.AddDays(1).AddHours(-3.5),DateTimeKind.Utc);
        var startDate = DateOnly.FromDateTime(start);
        var endDate = DateOnly.FromDateTime(end);
        var expenses = canManageExpenses
            ? await db.PersonalExpenses.AsNoTracking()
                .Where(x => x.UserId == userId && x.ExpenseDate >= startDate && x.ExpenseDate <= endDate)
                .OrderByDescending(x => x.ExpenseDate).ThenBy(x => x.Id)
                .Select(x => new ExpenseResponse(x.Id, x.Title, x.AmountToman, x.ExpenseDate))
                .ToListAsync(ct)
            : [];
        var expenseTotal = expenses.Sum(x => x.AmountToman);
        if (!enabled)
            return Ok(new { Enabled = false, From = start, To = end, Total = 0m, Lines = Array.Empty<object>(), CanManageExpenses = true, Expenses = expenses, ExpenseTotal = expenseTotal });
        var paidIds=(await db.PayrollPayments.AsNoTracking().Select(x=>x.HandpanIdsJson).ToListAsync(ct)).SelectMany(ParsePaidIds).ToHashSet();
        var eligibleHandpanEvents=await db.ProductionEvents.AsNoTracking()
            .Where(x=>x.HandpanId.HasValue&&x.Action==ProductionAction.Packaging&&x.Result==EventResult.Completed&&x.EventDate>=startUtc&&x.EventDate<endUtc)
            .Select(x=>new{HandpanId=x.HandpanId!.Value,x.Description}).ToListAsync(ct);
        var eligibleHandpanIds=eligibleHandpanEvents.Select(x=>x.HandpanId).Distinct().Where(x=>!paidIds.Contains(x)).ToHashSet();
        var eligibleHandpans=await db.Handpans.AsNoTracking().Include(x=>x.Assembly).Where(x=>eligibleHandpanIds.Contains(x.Id)).ToListAsync(ct);
        var explicitlyExportedHandpanIds=eligibleHandpanEvents.Where(x=>x.Description.Contains("EXPORT_WAREHOUSE:",StringComparison.OrdinalIgnoreCase)).Select(x=>x.HandpanId).ToHashSet();
        var exportHandpanIds=eligibleHandpans.Where(x=>x.ExportWarehouseLocation.HasValue||explicitlyExportedHandpanIds.Contains(x.Id)).Select(x=>x.Id).ToHashSet();
        var eligibleAssemblyIds=eligibleHandpans.Select(x=>x.AssemblyId).ToHashSet();
        var exportAssemblyIds=eligibleHandpans.Where(x=>exportHandpanIds.Contains(x.Id)).Select(x=>x.AssemblyId).ToHashSet();
        var exportHandpanBowlIds=eligibleHandpans.Where(x=>exportHandpanIds.Contains(x.Id)).SelectMany(x=>new[]{x.Assembly.TopBowlId,x.Assembly.BottomBowlId}).ToHashSet();
        var exportBowlIds=(await db.ProductionEvents.AsNoTracking()
            .Where(x=>x.BowlId.HasValue&&!x.HandpanId.HasValue&&x.Action==ProductionAction.Packaging&&x.Result==EventResult.Completed&&
                x.EventDate>=startUtc&&x.EventDate<endUtc&&EF.Functions.ILike(x.Description,"%export%"))
            .Select(x=>x.BowlId!.Value).Distinct().ToListAsync(ct)).Where(x=>!paidIds.Contains(x)).ToHashSet();
        var eligibleBowlIds=eligibleHandpans.SelectMany(x=>new[]{x.Assembly.TopBowlId,x.Assembly.BottomBowlId}).Concat(exportBowlIds).ToHashSet();
        var events=await db.ProductionEvents.AsNoTracking().Include(x=>x.Bowl)!.ThenInclude(x=>x.Material).Include(x=>x.Bowl)!.ThenInclude(x=>x.Scale)
            .Include(x=>x.Assembly)!.ThenInclude(x=>x.TopBowl).ThenInclude(x=>x.Material).Include(x=>x.Handpan)!.ThenInclude(x=>x.Scale)
            .Include(x=>x.Handpan)!.ThenInclude(x=>x.Assembly).ThenInclude(x=>x.TopBowl).ThenInclude(x=>x.Material)
            .Where(x=>x.UserId==userId&&x.Result==EventResult.Completed&&!x.IsPayrollExcluded&&!x.Description.StartsWith("NOTE:") && !x.Description.StartsWith("LEGACY_STOCK:")&&x.Description!="Released from glue room"&&
                ((x.HandpanId.HasValue&&eligibleHandpanIds.Contains(x.HandpanId.Value))||(x.AssemblyId.HasValue&&eligibleAssemblyIds.Contains(x.AssemblyId.Value))||(x.BowlId.HasValue&&eligibleBowlIds.Contains(x.BowlId.Value)))&&
                (x.Action==ProductionAction.Dimple||x.Action==ProductionAction.Shape||x.Action==ProductionAction.Glue||x.Action==ProductionAction.Tune||x.Action==ProductionAction.FineTune||x.Action==ProductionAction.Design||x.Action==ProductionAction.QualityCheck)).WithoutFineTuneRework(db.ProductionEvents).ToListAsync(ct);
        var rates=await db.PayrollRates.AsNoTracking().ToListAsync(ct);var designs=await db.DesignTypes.AsNoTracking().ToDictionaryAsync(x=>x.Id,ct);
        var lines=events.GroupBy(x=>new{x.Action,IsExport=(x.HandpanId.HasValue&&exportHandpanIds.Contains(x.HandpanId.Value))||
                (x.AssemblyId.HasValue&&exportAssemblyIds.Contains(x.AssemblyId.Value))||
                (x.BowlId.HasValue&&(exportBowlIds.Contains(x.BowlId.Value)||exportHandpanBowlIds.Contains(x.BowlId.Value))),
            IsCustom=!((x.HandpanId.HasValue&&exportHandpanIds.Contains(x.HandpanId.Value))||
                (x.AssemblyId.HasValue&&exportAssemblyIds.Contains(x.AssemblyId.Value))||
                (x.BowlId.HasValue&&(exportBowlIds.Contains(x.BowlId.Value)||exportHandpanBowlIds.Contains(x.BowlId.Value))))&&
                (x.Handpan!=null?x.Handpan.Assembly.TopBowl.IsCustomScale:x.Assembly!=null?x.Assembly.TopBowl.IsCustomScale:x.Bowl!=null&&x.Bowl.IsCustomScale),
            MaterialId=x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck?(Guid?)null:x.Bowl!=null?x.Bowl.MaterialId:x.Assembly!=null?x.Assembly.TopBowl.MaterialId:x.Handpan!=null?x.Handpan.Assembly.TopBowl.MaterialId:null,
            Material=x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck?"":x.Bowl!=null?x.Bowl.Material.Name:x.Assembly!=null?x.Assembly.TopBowl.Material.Name:x.Handpan!=null?x.Handpan.Assembly.TopBowl.Material.Name:"—",
            BowlType=x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck||x.Bowl==null?(int?)null:(int)x.Bowl.BowlType,
            DesignId=x.Action==ProductionAction.Design?ParseDesignTypeId(x.Description):null,
            ScaleId=x.Action==ProductionAction.FineTune&&x.Handpan!=null?x.Handpan.ScaleId:(x.Action==ProductionAction.Dimple||x.Action==ProductionAction.Shape||x.Action==ProductionAction.Tune)&&x.Bowl!=null?x.Bowl.ScaleId:null,
            Scale=x.Action==ProductionAction.FineTune&&x.Handpan?.Scale!=null?x.Handpan.Scale.Name:(x.Action==ProductionAction.Dimple||x.Action==ProductionAction.Shape||x.Action==ProductionAction.Tune)&&x.Bowl?.Scale!=null?x.Bowl.Scale.Name:""})
            .Select(g=>{var rate=g.Key.Action==ProductionAction.Design&&g.Key.DesignId.HasValue&&designs.TryGetValue(g.Key.DesignId.Value,out var d)?(g.Key.IsExport?d.ExportRate:d.Rate):rates.Where(r=>r.Action==g.Key.Action&&((r.IsExport==g.Key.IsExport&&r.IsCustom==g.Key.IsCustom)||(g.Key.Action==ProductionAction.QualityCheck&&!r.IsExport&&!r.IsCustom))&&(!r.MaterialId.HasValue||r.MaterialId==g.Key.MaterialId)&&(!r.BowlType.HasValue||(int)r.BowlType==g.Key.BowlType)&&(!r.ScaleId.HasValue||r.ScaleId==g.Key.ScaleId)).OrderByDescending(r=>r.IsExport==g.Key.IsExport&&r.IsCustom==g.Key.IsCustom).ThenByDescending(r=>r.MaterialId.HasValue).ThenByDescending(r=>r.BowlType.HasValue).ThenByDescending(r=>r.ScaleId.HasValue).FirstOrDefault()?.Amount??0;var count=g.Key.Action==ProductionAction.Glue?g.Where(x=>x.HandpanId.HasValue).Select(x=>x.HandpanId).Distinct().Count():g.Count();return new{Operation=OperationLabel(g.Key.Action,g.Key.BowlType.HasValue?(BowlType?)g.Key.BowlType.Value:null,g.Key.IsExport),Description=string.Join(" — ",new[]{g.Key.Material,g.Key.Scale,g.Key.IsCustom?"Custom":""}.Where(x=>!string.IsNullOrWhiteSpace(x))),Count=count,Rate=rate,Total=count*rate};}).OrderBy(x=>x.Operation).ToList();
        var total = lines.Sum(x => x.Total);
        return Ok(new { Enabled = true, From = start, To = end, Total = total, Lines = lines,
            CanManageExpenses = canManageExpenses, Expenses = expenses, ExpenseTotal = expenseTotal,
            NetTotal = canManageExpenses ? total - expenseTotal : (decimal?)null });
    }

    [HttpPut("expenses/{id:guid}"), Authorize(Roles = "Administrator")]
    public async Task<IActionResult> SaveExpense(Guid id, ExpenseRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        if (!await CanManageExpensesAsync(db, configuration, User, userId, ct)) return Forbid();

        var title = request.Title.Trim();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3.5));
        if (id == Guid.Empty || title.Length == 0 || request.AmountToman <= 0 ||
            request.AmountToman != decimal.Truncate(request.AmountToman) || request.AmountToman > 999_999_999_999_999_999m ||
            request.ExpenseDate.Year < 1900 || request.ExpenseDate > today)
            return BadRequest();

        var existing = await db.PersonalExpenses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (existing is not null)
            return existing.Title == title && existing.AmountToman == request.AmountToman && existing.ExpenseDate == request.ExpenseDate
                ? NoContent() : Conflict();

        db.PersonalExpenses.Add(new(id, userId, title, request.AmountToman, request.ExpenseDate));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    internal static async Task<bool> CanManageExpensesAsync(TORSEPANDbContext db, IConfiguration? configuration, ClaimsPrincipal principal, Guid userId, CancellationToken ct)
    {
        if (!principal.IsInRole("Administrator")) return false;
        var administrators = db.Users.AsNoTracking().Where(x => x.UserRoles.Any(role => role.Role.Name == "Administrator"));
        var configuredOwner = configuration?["PersonalExpenses:OwnerUserId"];
        if (!string.IsNullOrWhiteSpace(configuredOwner))
            return Guid.TryParse(configuredOwner, out var ownerId) && ownerId == userId &&
                await administrators.AnyAsync(x => x.Id == userId, ct);

        var matches = await administrators
            .Where(x => x.FullName == "رضا ضرغامی" || x.FullName == "رضا زرگامی")
            .Select(x => x.Id).Take(2).ToListAsync(ct);
        return matches.Count == 1 && matches[0] == userId;
    }

    public sealed record ExpenseRequest([Required, MaxLength(120)] string Title, decimal AmountToman, DateOnly ExpenseDate);
    public sealed record ExpenseResponse(Guid Id, string Title, decimal AmountToman, DateOnly ExpenseDate);

    private static Guid? ParseDesignTypeId(string? value){if(string.IsNullOrWhiteSpace(value)||!value.StartsWith("DESIGN:"))return null;var parts=value.Split(':');return parts.Length>1&&Guid.TryParse(parts[1],out var id)?id:null;}
    private static List<Guid> ParsePaidIds(string json){try{return JsonSerializer.Deserialize<List<Guid>>(json)??[];}catch{return[];}}
    private static string OperationLabel(ProductionAction action,BowlType? bowlType,bool isExport)
    {
        var suffix=bowlType.HasValue?(bowlType==BowlType.Top?" کاسه رو":" کاسه زیر"):"";
        return action==ProductionAction.Packaging
            ? (isExport?"بسته‌بندی صادراتی":"بسته‌بندی عادی")+suffix
            : Operation(action)+suffix+(isExport?" صادراتی":"");
    }
    private static string Operation(ProductionAction a)=>a switch{
        ProductionAction.Created=>"ثبت اولیه",ProductionAction.Dimple=>"دیمپل",ProductionAction.Shape=>"شیپ",
        ProductionAction.Furnace=>"پخت",ProductionAction.Glue=>"چسب",ProductionAction.Tune=>"تیون",
        ProductionAction.FineTune=>"فاین‌تیون",ProductionAction.FineTuneRework=>FineTuneRework.Title,ProductionAction.QualityCheck=>"کنترل کیفیت",
        ProductionAction.Packaging=>"بسته‌بندی",ProductionAction.Design=>"دیزاین",ProductionAction.Sale=>"فروش",
        ProductionAction.WarehouseEntry=>"ورود به انبار",ProductionAction.Reject=>"برگشتی",_=>a.ToString()};
    private static string Result(EventResult r)=>r switch{
        EventResult.Completed=>"تکمیل‌شده",EventResult.Failed=>"ناموفق",EventResult.Rejected=>"ردشده",EventResult.Skipped=>"عبور از مرحله",_=>r.ToString()};
    private static string Details(string text)
    {
        if(text.StartsWith("DESIGN:")){var parts=text.Split(':',3);return parts.Length==3?"دیزاین: "+parts[2]:"دیزاین ثبت شد";}
        if(text.StartsWith("PACKAGING_ITEMS:"))return PackagingDetails(text[16..]);
        if(text.StartsWith("Glued with bowl "))return "جفت‌شده با کاسه "+text["Glued with bowl ".Length..];
        if(text.StartsWith("Shape completed"))return "شیپ تکمیل شد";
        return text switch{
            "Dimple completed"=>"دیمپل تکمیل شد","Tune completed"=>"تیون تکمیل شد",
            "Final tune rework completed"=>FineTuneRework.Title,"Bake completed"=>"پخت تکمیل شد","Final tune completed"=>"فاین‌تیون تکمیل شد",
            "Export packaging completed"=>"بسته‌بندی صادراتی تکمیل شد",_=>text};
    }
    private static string PackagingDetails(string value)
    {
        var parts=value.Split('|',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        var items=parts.Where(x=>!x.StartsWith("EXPORT_WAREHOUSE:",StringComparison.OrdinalIgnoreCase)).ToArray();
        var export=parts.FirstOrDefault(x=>x.StartsWith("EXPORT_WAREHOUSE:",StringComparison.OrdinalIgnoreCase));
        var detail=items.Length==0?"بسته‌بندی بدون اقلام مصرفی":"اقلام بسته‌بندی: "+string.Join("، ",items);
        if(export is null)return detail;
        var raw=export["EXPORT_WAREHOUSE:".Length..];
        var location=int.TryParse(raw,out var number)&&Enum.IsDefined(typeof(ExportWarehouseLocation),number)
            ? ((ExportWarehouseLocation)number) switch{ExportWarehouseLocation.Iran=>"ایران",ExportWarehouseLocation.Turkey=>"ترکیه",ExportWarehouseLocation.Germany=>"آلمان",ExportWarehouseLocation.London=>"لندن",ExportWarehouseLocation.Egypt=>"مصر 🇪🇬",ExportWarehouseLocation.Riyadh=>"ریاض 🇸🇦",ExportWarehouseLocation.Lebanon=>"لبنان 🇱🇧",_=>"صادراتی"}
            : "صادراتی";
        return $"{detail} — مقصد: {location}";
    }
}
