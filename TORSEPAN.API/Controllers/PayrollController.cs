using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;
using TORSEPAN.Infrastructure.Persistence;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using TORSEPAN.API.Reporting;

namespace TORSEPAN.API.Controllers;

[ApiController, Route("api/payroll"), Authorize(Roles = "Administrator,ProductionManager")]
public sealed class PayrollController(TORSEPANDbContext db, IHttpClientFactory httpFactory, IConfiguration configuration,
    ILogger<PayrollController> logger, ManagementReportsController reports) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] bool readyForQc = false, [FromQuery] bool readyForPackaging = false,
        [FromQuery] bool enteredWarehouse = false, [FromQuery] bool readyForExportPackaging = false,
        [FromQuery] bool exportWarehouse = false, CancellationToken ct = default)
        => Ok(await CalculateAsync(from, to, readyForQc, readyForPackaging, enteredWarehouse,
            readyForExportPackaging, exportWarehouse, ct));

    [HttpPost("payments")]
    public async Task<IActionResult> MarkPaid(PayrollPaymentRequest request, CancellationToken ct)
    {
        var calculation = await CalculateAsync(request.From, request.To, request.ReadyForQc,
            request.ReadyForPackaging, request.EnteredWarehouse, request.ReadyForExportPackaging,
            request.ExportWarehouse, ct);
        if (calculation.HandpanIds.Count == 0 || calculation.Lines.Count == 0)
            return BadRequest("ساز پرداخت‌نشده‌ای در این بازه وجود ندارد.");
        var payment = new PayrollPayment(
            DateTime.SpecifyKind(calculation.From, DateTimeKind.Utc), DateTime.SpecifyKind(calculation.To, DateTimeKind.Utc),
            User.Identity?.Name ?? "کاربر سیستم", calculation.Lines.Sum(x => x.Total),
            JsonSerializer.Serialize(calculation.HandpanIds), JsonSerializer.Serialize(calculation.HandpanCodes),
            JsonSerializer.Serialize(calculation.Lines));
        db.PayrollPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        return Ok(new { payment.Id });
    }

    [HttpGet("report.pdf")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Pdf([FromQuery] DateTime? from,[FromQuery] DateTime? to,[FromQuery] bool readyForQc=false,[FromQuery] bool readyForPackaging=false,[FromQuery] bool enteredWarehouse=false,[FromQuery] bool readyForExportPackaging=false,[FromQuery] bool exportWarehouse=false,CancellationToken ct=default)
    {
        var c = await CalculateAsync(from, to, readyForQc, readyForPackaging, enteredWarehouse,
            readyForExportPackaging, exportWarehouse, ct, includeNonPayable: true);
        List<PersonalExpense> expenses = [];
        Guid? expenseOwnerId = null;
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) &&
            await MyActivityController.CanManageExpensesAsync(db, configuration, User, userId, ct))
        {
            expenseOwnerId = userId;
            var start = DateOnly.FromDateTime(c.From);
            var end = DateOnly.FromDateTime(c.To);
            expenses = await db.PersonalExpenses.AsNoTracking()
                .Where(x => x.UserId == userId && x.ExpenseDate >= start && x.ExpenseDate <= end)
                .OrderBy(x => x.ExpenseDate).ThenBy(x => x.Id).ToListAsync(ct);
        }
        var charts = await reports.BuildProductionForPayrollAsync(c.From, c.To, ct);
        return File(BuildPdf(c, charts, expenseOwnerId, expenses), "application/pdf",
            $"torsepan-payroll-{c.From:yyyyMMdd}-{c.To:yyyyMMdd}.pdf");
    }

    [HttpPost("report/telegram")]
    public async Task<IActionResult> SendPdf(PayrollPaymentRequest r,CancellationToken ct)
    {
        var c=await CalculateAsync(r.From,r.To,r.ReadyForQc,r.ReadyForPackaging,r.EnteredWarehouse,r.ReadyForExportPackaging,r.ExportWarehouse,ct, includeNonPayable: true);
        var charts = await reports.BuildProductionForPayrollAsync(c.From,c.To,ct);
        return await SendPdfToTelegramAsync(BuildPdf(c,charts), $"torsepan-payroll-{c.From:yyyyMMdd}-{c.To:yyyyMMdd}.pdf", ct);
    }

    [HttpPost("payments/{id:guid}/telegram")]
    public async Task<IActionResult> SendPaymentPdf(Guid id, CancellationToken ct)
    {
        var payment = await db.PayrollPayments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (payment is null) return NotFound();
        var calculation = new PayrollCalculation(payment.From, payment.To,
            Deserialize<PayrollLine>(payment.LinesJson), [], [], Deserialize<Guid>(payment.HandpanIdsJson),
            Deserialize<string>(payment.HandpanCodesJson), false, false, false, false, false);
        var charts = await reports.BuildProductionForPayrollAsync(payment.From.Date,payment.To.Date,ct);
        return await SendPdfToTelegramAsync(BuildPdf(calculation,charts), $"torsepan-payment-{payment.PaidAt:yyyyMMdd-HHmm}.pdf", ct);
    }

    private async Task<IActionResult> SendPdfToTelegramAsync(byte[] bytes, string fileName, CancellationToken ct)
    {
        var relay=configuration["Telegram:BackupRelayUrl"];
        if(string.IsNullOrWhiteSpace(relay))relay=configuration["Telegram:RelayUrl"];
        if(string.IsNullOrWhiteSpace(relay))return Problem("نشانی رلهٔ تلگرام در API تنظیم نشده است.", statusCode: 503);
        if(string.IsNullOrWhiteSpace(configuration["Telegram:RelaySecret"]))
            return Problem("کلید ارتباط با رلهٔ تلگرام در API تنظیم نشده است.", statusCode: 503);
        relay=relay.Replace("telegram-database-backup","telegram-payroll-report").Replace("telegram-inventory-alert","telegram-payroll-report")
            .Replace("/database-backup","/payroll-report").Replace("/inventory-alert","/payroll-report");
        if (!Uri.TryCreate(relay, UriKind.Absolute, out var relayUri) || relayUri.Scheme != Uri.UriSchemeHttps)
            return Problem("نشانی رلهٔ تلگرام برای گزارش دستمزد معتبر نیست.", statusCode: 503);
        using var form=new MultipartFormDataContent();form.Add(new ByteArrayContent(bytes),"report",fileName);
        using var request=new HttpRequestMessage(HttpMethod.Post,relay){Content=form};request.Headers.Add("X-Relay-Secret",configuration["Telegram:RelaySecret"]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(70));
        try
        {
            using var response = await httpFactory.CreateClient().SendAsync(request, timeout.Token);
            if (response.IsSuccessStatusCode) return Ok();
            var detail = response.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "کلید ارتباط API با رلهٔ تلگرام پذیرفته نشد.",
                System.Net.HttpStatusCode.NotFound => "مسیر ارسال گزارش دستمزد در رلهٔ تلگرام پیدا نشد.",
                _ => await RelayErrorAsync(response, timeout.Token)
            };
            logger.LogWarning("Payroll Telegram relay rejected report with HTTP {StatusCode}: {Detail}", (int)response.StatusCode, detail);
            return Problem(detail, statusCode: (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Payroll Telegram relay timed out after 70 seconds.");
            return Problem("پاسخ رلهٔ تلگرام تا ۷۰ ثانیه دریافت نشد.", statusCode: 504);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Payroll Telegram relay is unreachable.");
            return Problem("ارتباط API با رلهٔ تلگرام برقرار نشد.", statusCode: 502);
        }
    }

    private static async Task<string> RelayErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
            {
                var message = detail.GetString();
                if (!string.IsNullOrWhiteSpace(message)) return message[..Math.Min(message.Length, 240)];
            }
        }
        catch (JsonException) { }
        return $"رلهٔ تلگرام با کد {(int)response.StatusCode} پاسخ داد.";
    }

    [HttpGet("payments")]
    public async Task<IActionResult> Payments(CancellationToken ct)
    {
        var payments = await db.PayrollPayments.AsNoTracking().OrderByDescending(x => x.PaidAt).ToListAsync(ct);
        var accountingIds = (await db.AccountingDocuments.AsNoTracking()
            .Where(x => x.PayrollPaymentId.HasValue)
            .Select(x => x.PayrollPaymentId!.Value).ToListAsync(ct)).ToHashSet();
        return Ok(payments.Select(x => new PayrollPaymentDto(x.Id, x.From, x.To, x.PaidAt, x.PaidBy,
            x.TotalAmount, Deserialize<string>(x.HandpanCodesJson), Deserialize<PayrollLine>(x.LinesJson),
            accountingIds.Contains(x.Id))));
    }

    [HttpPost("payments/{id:guid}/accounting")]
    public async Task<IActionResult> SendPaymentToAccounting(Guid id, CancellationToken ct)
    {
        var payment = await db.PayrollPayments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (payment is null) return NotFound();
        if (await db.AccountingDocuments.AnyAsync(x => x.PayrollPaymentId == id, ct))
            return Conflict("این پرداخت قبلاً به حسابداری ارسال شده است.");

        var notes = $"بازه دستمزد: {payment.From:yyyy/MM/dd} تا {payment.To:yyyy/MM/dd} — ثبت‌کننده پرداخت: {payment.PaidBy}";
        db.AccountingDocuments.Add(new AccountingDocument(
            AccountingDocumentType.Expense, "دستمزد تولید", payment.TotalAmount, payment.TotalAmount,
            null, null, null, notes, UserId(), payment.Id));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private Guid UserId() => Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

    [HttpPost("rates")]
    public async Task<IActionResult> SaveRate(PayrollRateRequest request, CancellationToken ct)
    {
        var action = (ProductionAction)request.Action;
        var simpleRate = action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck;
        var materialId = simpleRate ? null : request.MaterialId;
        var bowlType = simpleRate ? null : request.BowlType.HasValue ? (BowlType?)request.BowlType.Value : null;
        var scaleId = simpleRate ? null : request.ScaleId;
        PayrollRate? rate = null;
        if (request.Id.HasValue)
        {
            rate = await db.PayrollRates.FirstOrDefaultAsync(x => x.Id == request.Id.Value, ct);
            if (rate is null) return NotFound();
            rate.Update(action, materialId, bowlType, scaleId, request.IsExport, request.IsCustom, request.Amount);
        }
        var matches = await db.PayrollRates.Where(x => x.Action == action && x.MaterialId == materialId &&
            x.BowlType == bowlType && x.ScaleId == scaleId && x.IsExport == request.IsExport && x.IsCustom == request.IsCustom &&
            (!request.Id.HasValue || x.Id != request.Id.Value)).ToListAsync(ct);
        if (rate is null && matches.Count > 0)
        {
            rate = matches[0];
            rate.SetAmount(request.Amount);
            matches.RemoveAt(0);
        }
        else if (rate is null)
        {
            db.PayrollRates.Add(new PayrollRate(action, materialId, bowlType, scaleId, request.IsExport, request.IsCustom, request.Amount));
        }
        db.PayrollRates.RemoveRange(matches);
        await db.SaveChangesAsync(ct); return NoContent();
    }

    [HttpDelete("rates/{id:guid}")]
    public async Task<IActionResult> DeleteRate(Guid id, CancellationToken ct)
    {
        var rate = await db.PayrollRates.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rate is null) return NotFound();
        db.PayrollRates.Remove(rate);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("users/order")]
    public async Task<IActionResult> SaveOrder(List<UserOrderRequest> items, CancellationToken ct)
    {
        var ids = items.Select(x => x.UserId).ToList();
        var users = await db.Users.Where(x => ids.Contains(x.Id)).ToListAsync(ct);
        foreach (var user in users) user.SetDisplayOrder(items.First(x => x.UserId == user.Id).Order);
        await db.SaveChangesAsync(ct); return NoContent();
    }

    private async Task<PayrollCalculation> CalculateAsync(DateTime? from, DateTime? to,
        bool readyForQc, bool readyForPackaging, bool enteredWarehouse,
        bool readyForExportPackaging, bool exportWarehouse, CancellationToken ct, bool includeNonPayable = false)
    {
        var now = DateTime.UtcNow.AddHours(3.5);
        var pc = new PersianCalendar();
        var start = from?.Date ?? pc.ToDateTime(pc.GetYear(now), pc.GetMonth(now), 1, 0, 0, 0, 0);
        var end = to?.Date.AddDays(1) ?? now.AddDays(1).Date;
        var startUtc = DateTime.SpecifyKind(start.AddHours(-3.5), DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(end.AddHours(-3.5), DateTimeKind.Utc);

        var handpanIds = new List<Guid>();
        var handpanCodes = new List<string>();
        var assemblyIds = new List<Guid>();
        var bowlIds = new List<Guid>();
        var exportBowlIds = new List<Guid>();
        var exportHandpanIds = new HashSet<Guid>();
        var exportAssemblyIds = new HashSet<Guid>();
        var exportHandpanBowlIds = new HashSet<Guid>();
        var alreadyPaid = (await db.PayrollPayments.AsNoTracking().Select(x => x.HandpanIdsJson).ToListAsync(ct))
            .SelectMany(Deserialize<Guid>).ToHashSet();
        var paidHandpans = await db.Handpans.AsNoTracking().Include(x => x.Assembly)
            .Where(x => alreadyPaid.Contains(x.Id)).ToListAsync(ct);
        var paidAssemblyIds = paidHandpans.Select(x => x.AssemblyId).ToHashSet();
        var paidBowlIds = paidHandpans.SelectMany(x => new[] { x.Assembly.TopBowlId, x.Assembly.BottomBowlId })
            .Concat(alreadyPaid).ToHashSet();
        var currentWarehousePeriod = !readyForQc && !readyForPackaging && !enteredWarehouse && !readyForExportPackaging && !exportWarehouse;
        var filterByHandpanStage = true;
        if (filterByHandpanStage)
        {
            var selectedActions = new List<ProductionAction>();
            if (readyForQc) selectedActions.Add(ProductionAction.FineTune);
            if (readyForPackaging) selectedActions.Add(ProductionAction.QualityCheck);
            if (enteredWarehouse || currentWarehousePeriod) selectedActions.Add(ProductionAction.Packaging);
            if (exportWarehouse) selectedActions.Add(ProductionAction.Packaging);
            var enteredIds = await db.ProductionEvents.AsNoTracking()
                .Where(x => x.EventDate >= startUtc && x.EventDate < endUtc && x.Result == EventResult.Completed &&
                            x.HandpanId.HasValue && !x.Description.StartsWith("LEGACY_STOCK:") && selectedActions.Contains(x.Action))
                .WithoutFineTuneRework(db.ProductionEvents)
                .Select(x => x.HandpanId!.Value).Distinct().ToListAsync(ct);
            handpanIds = enteredIds.Where(x => !alreadyPaid.Contains(x)).ToList();
            var handpans = await db.Handpans.AsNoTracking().Include(x => x.Assembly)
                .Where(x => handpanIds.Contains(x.Id)).ToListAsync(ct);
            var explicitlyExportedHandpanIds = (await db.ProductionEvents.AsNoTracking()
                .Where(x => x.HandpanId.HasValue && handpanIds.Contains(x.HandpanId.Value) &&
                            x.Action == ProductionAction.Packaging && x.Description.Contains("EXPORT_WAREHOUSE:"))
                .Select(x => x.HandpanId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
            exportHandpanIds = handpans
                .Where(x => x.ExportWarehouseLocation.HasValue || explicitlyExportedHandpanIds.Contains(x.Id))
                .Select(x => x.Id).ToHashSet();
            if (exportWarehouse && !enteredWarehouse && !currentWarehousePeriod)
            {
                handpans = handpans.Where(x => exportHandpanIds.Contains(x.Id)).ToList();
                handpanIds = handpans.Select(x => x.Id).ToList();
            }
            exportAssemblyIds = handpans.Where(x => exportHandpanIds.Contains(x.Id)).Select(x => x.AssemblyId).ToHashSet();
            exportHandpanBowlIds = handpans.Where(x => exportHandpanIds.Contains(x.Id))
                .SelectMany(x => new[] { x.Assembly.TopBowlId, x.Assembly.BottomBowlId }).ToHashSet();
            handpanCodes = handpans.Select(x => x.SerialNumber).OrderBy(x => x).ToList();
            assemblyIds = handpans.Select(x => x.AssemblyId).ToList();
            bowlIds = handpans.SelectMany(x => new[] { x.Assembly.TopBowlId, x.Assembly.BottomBowlId }).ToList();
            if (readyForExportPackaging || exportWarehouse || enteredWarehouse || currentWarehousePeriod)
            {
                exportBowlIds = await db.ProductionEvents.AsNoTracking()
                    .Where(x => x.EventDate >= startUtc && x.EventDate < endUtc && x.Result == EventResult.Completed &&
                                x.BowlId.HasValue && !x.HandpanId.HasValue && x.Bowl != null &&
                                ((readyForExportPackaging && x.Action == ProductionAction.Tune && x.Bowl.Stage == ProductionStage.WaitingForExportPackaging) ||
                                 ((exportWarehouse || enteredWarehouse || currentWarehousePeriod) && x.Action == ProductionAction.Packaging &&
                                  (x.Bowl.Stage == ProductionStage.ExportWarehouse || x.Description.Contains("Export packaging")))))
                    .Select(x => x.BowlId!.Value).Distinct().ToListAsync(ct);
                exportBowlIds = exportBowlIds.Where(x => !alreadyPaid.Contains(x)).ToList();
                bowlIds.AddRange(exportBowlIds);
                handpanIds.AddRange(exportBowlIds);
                var exportCodes = await db.Bowls.AsNoTracking().Where(x => exportBowlIds.Contains(x.Id)).Select(x => x.ProductionCode).ToListAsync(ct);
                handpanCodes.AddRange(exportCodes.Select(x => $"صادراتی {x}"));
            }
        }

        var eventQuery = db.ProductionEvents.AsNoTracking()
            .Include(x => x.User).Include(x => x.Bowl)!.ThenInclude(x => x.Material)
            .Include(x => x.Bowl)!.ThenInclude(x => x.Scale)
            .Include(x => x.Assembly)!.ThenInclude(x => x.TopBowl).ThenInclude(x => x.Material)
            .Include(x => x.Handpan)!.ThenInclude(x => x.Scale)
            .Include(x => x.Handpan)!.ThenInclude(x => x.Assembly).ThenInclude(x => x.TopBowl).ThenInclude(x => x.Material)
            .Include(x => x.Handpan)!.ThenInclude(x => x.Assembly).ThenInclude(x => x.BottomBowl)
            .Where(x => x.Result == EventResult.Completed && !x.IsPayrollExcluded && !x.Description.StartsWith("NOTE:") && !x.Description.StartsWith("LEGACY_STOCK:") &&
                x.Description != "Released from glue room" &&
                (x.Action == ProductionAction.Dimple || x.Action == ProductionAction.Shape || x.Action == ProductionAction.Glue || x.Action == ProductionAction.Tune || x.Action == ProductionAction.FineTune || x.Action == ProductionAction.Design || x.Action == ProductionAction.QualityCheck));
        eventQuery = eventQuery.Where(x =>
            (!x.HandpanId.HasValue || !alreadyPaid.Contains(x.HandpanId.Value)) &&
            (!x.AssemblyId.HasValue || !paidAssemblyIds.Contains(x.AssemblyId.Value)) &&
            (!x.BowlId.HasValue || !paidBowlIds.Contains(x.BowlId.Value)));
        eventQuery = filterByHandpanStage
            ? eventQuery.Where(x => (x.HandpanId.HasValue && handpanIds.Contains(x.HandpanId.Value)) ||
                                    (x.AssemblyId.HasValue && assemblyIds.Contains(x.AssemblyId.Value)) ||
                                    (x.BowlId.HasValue && bowlIds.Contains(x.BowlId.Value)))
            : eventQuery.Where(x => x.EventDate >= startUtc && x.EventDate < endUtc);

        var events = await eventQuery.WithoutFineTuneRework(db.ProductionEvents).ToListAsync(ct);
        var rates = await db.PayrollRates.AsNoTracking().Include(x => x.Material).Include(x => x.Scale).ToListAsync(ct);
        var designTypes = await db.DesignTypes.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        var lines = events.GroupBy(x => new
        {
            x.UserId, x.User.FullName, x.User.UserName, x.User.DisplayOrder, x.Action,
            IsExport = (x.HandpanId.HasValue && exportHandpanIds.Contains(x.HandpanId.Value)) ||
                (x.AssemblyId.HasValue && exportAssemblyIds.Contains(x.AssemblyId.Value)) ||
                (x.BowlId.HasValue && (exportBowlIds.Contains(x.BowlId.Value) || exportHandpanBowlIds.Contains(x.BowlId.Value))),
            IsCustom = x.Action == ProductionAction.QualityCheck &&
                !(x.HandpanId.HasValue && exportHandpanIds.Contains(x.HandpanId.Value)) &&
                !(x.AssemblyId.HasValue && exportAssemblyIds.Contains(x.AssemblyId.Value)) &&
                !(x.BowlId.HasValue && (exportBowlIds.Contains(x.BowlId.Value) || exportHandpanBowlIds.Contains(x.BowlId.Value))) &&
                (x.Handpan != null ? x.Handpan.Assembly.TopBowl.IsCustomScale :
                    x.Assembly != null ? x.Assembly.TopBowl.IsCustomScale : x.Bowl != null && x.Bowl.IsCustomScale),
            MaterialId = x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck ? (Guid?)null : x.Bowl != null ? x.Bowl.MaterialId : x.Assembly != null ? x.Assembly.TopBowl.MaterialId : x.Handpan != null ? x.Handpan.Assembly.TopBowl.MaterialId : (Guid?)null,
            Material = x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck ? "" : x.Bowl != null ? x.Bowl.Material.Name : x.Assembly != null ? x.Assembly.TopBowl.Material.Name : x.Handpan != null ? x.Handpan.Assembly.TopBowl.Material.Name : "—",
            BowlType = x.Action is ProductionAction.Glue or ProductionAction.Design or ProductionAction.QualityCheck || x.Bowl == null ? (int?)null : (int)x.Bowl.BowlType,
            DesignTypeId = x.Action == ProductionAction.Design ? ParseDesignTypeId(x.Description) : null,
            LegacyScaleId = (x.Action == ProductionAction.Dimple || x.Action == ProductionAction.Shape || x.Action == ProductionAction.Tune) && x.Bowl != null ? x.Bowl.LegacyScaleId : (Guid?)null,
            NoteCount = x.Action == ProductionAction.FineTune && x.Handpan != null ? x.Handpan.NoteCount
                : (x.Action == ProductionAction.Dimple || x.Action == ProductionAction.Shape || x.Action == ProductionAction.Tune) && x.Bowl != null ? x.Bowl.KnownNoteCount : (int?)null,
            ScaleId = x.Action == ProductionAction.FineTune && x.Handpan != null ? x.Handpan.ScaleId
                : (x.Action == ProductionAction.Dimple || x.Action == ProductionAction.Shape || x.Action == ProductionAction.Tune) && x.Bowl != null ? x.Bowl.ScaleId : (Guid?)null,
            Scale = x.Action == ProductionAction.Design && ParseDesignTypeId(x.Description).HasValue && designTypes.ContainsKey(ParseDesignTypeId(x.Description)!.Value) ? designTypes[ParseDesignTypeId(x.Description)!.Value].Name
                : x.Action == ProductionAction.FineTune && x.Handpan != null ? PayrollReportGrouping.HandpanTitle(x.Handpan)
                : (x.Action == ProductionAction.Dimple || x.Action == ProductionAction.Shape || x.Action == ProductionAction.Tune) && x.Bowl != null && x.Bowl.Scale != null ? PayrollReportGrouping.BowlTitle(x.Bowl)
                : x.Bowl != null && (x.Action is ProductionAction.Dimple or ProductionAction.Shape or ProductionAction.Tune) ? PayrollReportGrouping.BowlTitle(x.Bowl) : ""
        }).Select(g =>
        {
            var rate = g.Key.Action == ProductionAction.Design && g.Key.DesignTypeId.HasValue && designTypes.TryGetValue(g.Key.DesignTypeId.Value, out var designType)
                ? (g.Key.IsExport ? designType.ExportRate : designType.Rate)
                : rates.Where(r => r.Action == g.Key.Action &&
                    ((r.IsExport == g.Key.IsExport && r.IsCustom == g.Key.IsCustom) ||
                        (g.Key.Action == ProductionAction.QualityCheck && !r.IsExport && !r.IsCustom)) && (!r.MaterialId.HasValue || r.MaterialId == g.Key.MaterialId) && (!r.BowlType.HasValue || (int)r.BowlType == g.Key.BowlType) && TORSEPAN.Domain.Entities.ScaleFamilyNames.MatchesPayrollRate(r.Scale, g.Key.ScaleId, r.ScaleId, g.Key.NoteCount, g.Key.LegacyScaleId))
                    .OrderByDescending(r => r.IsExport == g.Key.IsExport && r.IsCustom == g.Key.IsCustom)
                    .ThenByDescending(r => r.MaterialId.HasValue).ThenByDescending(r => r.BowlType.HasValue).ThenByDescending(r => r.ScaleId.HasValue).ThenByDescending(r => r.ScaleId.HasValue && r.ScaleId == g.Key.LegacyScaleId).ThenByDescending(r => r.Scale?.LegacyNoteCount.HasValue == true || TORSEPAN.Domain.Entities.ScaleFamilyNames.GenericNoteCount(r.Scale?.Name).HasValue).FirstOrDefault()?.Amount ?? 0;
            var count = g.Key.Action == ProductionAction.Glue ? g.Where(x => x.HandpanId.HasValue).Select(x => x.HandpanId).Distinct().Count()
                : g.Count();
            return new PayrollLine(g.Key.UserId, string.IsNullOrWhiteSpace(g.Key.FullName) ? g.Key.UserName : g.Key.FullName, g.Key.DisplayOrder, (int)g.Key.Action, Title(g.Key.Action), g.Key.MaterialId, g.Key.Material, g.Key.BowlType, g.Key.ScaleId, g.Key.Scale, count, rate, count * rate, g.Key.IsExport, g.Key.IsCustom,
                g.Key.Scale.Contains("نامشخص")
                    ? g.Select(x => x.Handpan?.SerialNumber ?? x.Bowl?.ProductionCode)
                        .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!)
                        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList()
                    : []);
        }).OrderBy(x => x.DisplayOrder).ThenBy(x => x.UserName)
            .ThenBy(x => ActionOrder(x.Action)).ThenBy(x => x.MaterialName)
            .ThenBy(x => x.BowlType).ThenBy(x => x.ScaleName).ToList();

        var unknownInstruments = events.Where(x => x.Action == ProductionAction.FineTune && x.Handpan != null)
            .Select(x => x.Handpan!).DistinctBy(x => x.Id)
            .Where(x => !x.Assembly.TopBowl.KnownNoteCount.HasValue || !x.Assembly.BottomBowl.KnownNoteCount.HasValue)
            .Select(x => new PayrollUnknownInstrument(x.SerialNumber, x.Assembly.TopBowl.ProductionCode,
                x.Assembly.BottomBowl.ProductionCode, PayrollReportGrouping.HandpanTitle(x)))
            .OrderBy(x => x.Code).ToList();

        var users = await db.Users.AsNoTracking().OrderBy(x => x.DisplayOrder).ThenBy(x => x.FullName).Select(x => new PayrollUser(x.Id, x.FullName, x.DisplayOrder)).ToListAsync(ct);
        return new PayrollCalculation(start, end.AddDays(-1),
            includeNonPayable ? lines : lines.Where(x => !PayrollEligibility.IsWorkshopManager(x.UserName)).ToList(), users,
            rates.Select(r => new PayrollRateDto(r.Id, (int)r.Action, Title(r.Action), r.MaterialId, r.Material?.Name ?? "همه متریال‌ها", r.BowlType.HasValue ? (int)r.BowlType : null, r.ScaleId, r.Scale?.Name ?? "", r.IsExport, r.IsCustom, r.Amount)).ToList(),
            handpanIds, handpanCodes, readyForQc, readyForPackaging, enteredWarehouse,
            readyForExportPackaging, exportWarehouse, unknownInstruments);
    }

    private static List<T> Deserialize<T>(string json) { try { return JsonSerializer.Deserialize<List<T>>(json) ?? []; } catch { return []; } }
    private static Guid? ParseDesignTypeId(string? value)
    { if(string.IsNullOrWhiteSpace(value)||!value.StartsWith("DESIGN:"))return null;var parts=value.Split(':');return parts.Length>1&&Guid.TryParse(parts[1],out var id)?id:null; }
    private static byte[] BuildPdf(PayrollCalculation c, ProductionAnalytics charts,
        Guid? expenseOwnerId = null, IReadOnlyList<PersonalExpense>? expenses = null)
    {
        string Bowl(int? type) => type == 1 ? "کاسه رو" : type == 2 ? "کاسه زیر" : "";
        string Desc(PayrollLine x) => string.Join("، ", new[]
        {
            string.Join(" ", new[] { x.ActionTitle, Bowl(x.BowlType) }.Where(v => !string.IsNullOrWhiteSpace(v))),
            x.Action is 2 or 3 or 6 or 7 ? PdfScaleTitle(x.ScaleName) : IsolatePdfLatin(x.ScaleName)
        }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var reportLines = PayrollReportGrouping.Merge(c.Lines);
        var scales = reportLines.Where(x => !x.IsExport && x.Action == 7 && !string.IsNullOrWhiteSpace(x.ScaleName))
            .GroupBy(x => x.ScaleName).OrderBy(x => x.Key)
            .Select(x => new { x.Key, Count = x.Sum(y => y.Count), Codes = x.SelectMany(y => y.UnknownCodes ?? []).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(code => code).ToList() }).ToList();
        var wageLines = c.Lines.Where(x => !PayrollEligibility.IsWorkshopManager(x.UserName))
            .Select(PayrollReportGrouping.ForWageReport).ToList();
        var payable = PayrollReportGrouping.Merge(wageLines);
        var appliedRates = wageLines.OrderBy(x => x.IsExport).ThenBy(x => ActionOrder(x.Action))
            .ThenBy(x => x.BowlType).ThenBy(x => x.ScaleName)
            .GroupBy(x => new { Description = Desc(x), x.IsExport, x.Rate })
            .Select(x => new { Title = (x.Key.IsExport ? "صادراتی — " : "عادی — ") + x.Key.Description, x.Key.Rate, Codes = x.SelectMany(y => y.UnknownCodes ?? []).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(code => code).ToList() })
            .ToList();

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(16);
            page.DefaultTextStyle(x => x.FontFamily("Vazirmatn").FontSize(9));
            page.Header().Column(header =>
            {
                header.Item().AlignCenter().ContentFromRightToLeft().Text("TORSEPAN - گزارش عملکرد و دستمزد تولید").FontSize(15).Bold().FontColor(Colors.Green.Darken3);
                header.Item().AlignCenter().ContentFromRightToLeft().Text($"از {c.From:yyyy/MM/dd} تا {c.To:yyyy/MM/dd}").FontSize(9).FontColor(Colors.Grey.Darken1);
            });
            page.Content().PaddingTop(6).Column(col =>
            {
                var groups = payable.GroupBy(x => x.UserId).ToDictionary(x => x.Key, x => x.ToList());
                if (expenseOwnerId is Guid ownerId && expenses is { Count: > 0 })
                    groups.TryAdd(ownerId, []);
                var members = groups.Select(group =>
                {
                    var first = group.Value.FirstOrDefault();
                    var user = c.Users.FirstOrDefault(x => x.Id == group.Key);
                    return (Id: group.Key, Name: first?.UserName ?? user?.FullName ?? "",
                        Order: first?.DisplayOrder ?? user?.DisplayOrder ?? int.MaxValue, Lines: group.Value);
                }).OrderBy(x => x.Order).ThenBy(x => x.Name).ToList();

                if (members.Count > 0)
                {
                    col.Item().PaddingBottom(7).AlignRight().ContentFromRightToLeft()
                        .Text("دستمزد اعضا").FontSize(12).Bold().FontColor(Colors.Green.Darken3);
                    foreach (var pair in members.Chunk(2))
                    {
                        col.Item().PaddingBottom(7).ContentFromRightToLeft().Row(row =>
                        {
                            row.Spacing(8);
                            foreach (var member in pair)
                            {
                                var memberExpenses = member.Id == expenseOwnerId ? expenses ?? [] : [];
                                row.RelativeItem().Border(0.7f).BorderColor(Colors.Green.Lighten2)
                                    .Element(card => PayrollMemberTable(card, member.Name, member.Lines, memberExpenses, Desc));
                            }
                            if (pair.Length == 1) row.RelativeItem();
                        });
                    }
                    if (scales.Count > 0 || c.UnknownInstruments is { Count: > 0 } || c.HandpanCodes.Count > 0 || appliedRates.Count > 0)
                        col.Item().PageBreak();
                }

                if (scales.Count > 0)
                {
                    col.Item().PaddingTop(6).Background(Colors.Green.Lighten4).Border(1.5f).BorderColor(Colors.Green.Darken2).Padding(6).Column(summary =>
                    {
                        summary.Item().AlignRight().ContentFromRightToLeft().Text("خلاصه سازهای تکمیل‌شده").FontSize(12).Bold().FontColor(Colors.Green.Darken3);
                        summary.Item().PaddingTop(4).Table(table =>
                        {
                            table.ColumnsDefinition(columns => { for (var i = 0; i < 3; i++) columns.RelativeColumn(); });
                            foreach (var scale in scales)
                                table.Cell().Border(1).BorderColor(Colors.Green.Lighten2).Background(Colors.White).Padding(5).ContentFromRightToLeft().Column(cell =>
                                {
                                    cell.Item().AlignCenter().Text($"{PdfScaleTitle(scale.Key)}\n{scale.Count:N0} عدد").FontSize(9).Bold();
                                    if (scale.Codes.Count > 0)
                                        cell.Item().PaddingTop(2).AlignRight().Text("کد ساز: " + string.Join("، ", scale.Codes.Select(code => $"\u200E{code}\u200E"))).FontSize(7);
                                });
                        });
                        summary.Item().PaddingTop(4).AlignCenter().ContentFromRightToLeft().Text($"جمع کل ساخت: {scales.Sum(x => x.Count):N0} عدد").FontSize(10).Bold();
                    });
                }

                if (c.UnknownInstruments is { Count: > 0 })
                {
                    col.Item().PaddingTop(6).ContentFromRightToLeft().Column(unknown =>
                    {
                        unknown.Item().Text("سازهای نیازمند اصلاح تعداد نوت").Bold();
                        foreach (var instrument in c.UnknownInstruments)
                            unknown.Item().Text($"کد ساز: {instrument.Code} — کاسه رو: {instrument.TopCode} — کاسه زیر: {instrument.BottomCode} — {instrument.ScaleName}");
                    });
                }

                if (c.HandpanCodes.Count > 0)
                {
                    col.Item().PaddingTop(6).BorderTop(1).BorderColor(Colors.Green.Lighten2).PaddingTop(5)
                        .ContentFromRightToLeft().Column(codes =>
                        {
                            codes.Item().AlignRight().Text("کد سازهای تسویه‌شده").FontSize(11).Bold().FontColor(Colors.Green.Darken3);
                            codes.Item().PaddingTop(3).AlignRight().Text(string.Join("، ", c.HandpanCodes))
                                .FontSize(9).LineHeight(1.3f).FontColor(Colors.Grey.Darken3);
                        });
                }

                if (appliedRates.Count > 0)
                {
                    col.Item().PaddingTop(6).Background(Colors.Grey.Lighten4).Border(1).BorderColor(Colors.Grey.Lighten2).Padding(6)
                        .ContentFromRightToLeft().Column(rateSection =>
                        {
                            rateSection.Item().AlignRight().Text("نرخ‌های اعمال‌شده در این محاسبه").FontSize(11).Bold().FontColor(Colors.Green.Darken3);
                            rateSection.Item().PaddingTop(4).Table(table =>
                            {
                                table.ColumnsDefinition(columns => { for (var i = 0; i < 2; i++) columns.RelativeColumn(); });
                                foreach (var rate in appliedRates)
                                {
                                    table.Cell().Border(1).BorderColor(Colors.Grey.Lighten2).Background(Colors.White).Padding(4)
                                        .ContentFromRightToLeft().Column(cell =>
                                        {
                                            cell.Item().AlignRight().Text(rate.Title).FontSize(8).Bold();
                                            if (rate.Codes.Count > 0)
                                                cell.Item().PaddingTop(2).AlignRight().Text("کد ساز/کاسه: " + string.Join("، ", rate.Codes.Select(code => $"\u200E{code}\u200E"))).FontSize(7);
                                            cell.Item().PaddingTop(2).AlignRight().Text($"نرخ واحد: {rate.Rate:N0}").FontSize(8).FontColor(Colors.Green.Darken3);
                                        });
                                }
                            });
                        });
                }
                col.Item().PageBreak();
                col.Item().ShowEntire().Element(container => ManagementReportPdfBuilder.PayrollChartsPage(container,charts));
            });
            page.Footer().AlignCenter().Text(text =>
            {
                text.Span("صفحه ");
                text.CurrentPageNumber();
                text.Span(" از ");
                text.TotalPages();
            });
        })).GeneratePdf();
    }
    private static void PayrollMemberTable(IContainer container, string name, IReadOnlyList<PayrollLine> lines,
        IReadOnlyList<PersonalExpense> expenses, Func<PayrollLine, string> describe)
    {
        container.ContentFromRightToLeft().Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(55);
                columns.RelativeColumn(13);
                columns.RelativeColumn(32);
            });
            table.Header(header =>
            {
                header.Cell().ColumnSpan(3).Background(Colors.Green.Darken3).PaddingVertical(4).PaddingHorizontal(6)
                    .Text(name).FontSize(9).Bold().FontColor(Colors.White);
                header.Cell().Element(Cell).Text("عملیات").FontSize(7).Bold();
                header.Cell().Element(Cell).AlignCenter().Text("تعداد").FontSize(7).Bold();
                header.Cell().Element(Cell).AlignLeft().Text("مبلغ (تومان)").FontSize(7).Bold();
            });

            void Item(string title, string count, decimal amount, IReadOnlyList<string>? codes = null)
            {
                table.Cell().Element(Cell).Column(description =>
                {
                    description.Item().Text(title).FontSize(7.5f);
                    if (codes is { Count: > 0 })
                        description.Item().Text("کد: " + string.Join("، ", codes.Select(code => $"\u200E{code}\u200E")))
                            .FontSize(6.5f).FontColor(Colors.Grey.Darken2);
                });
                table.Cell().Element(Cell).AlignCenter().Text(count).FontSize(7.5f);
                table.Cell().Element(Cell).AlignLeft().ContentFromLeftToRight().Text(amount.ToString("N0")).FontSize(7.5f);
            }

            foreach (var line in lines)
                Item((line.IsExport ? "صادراتی — " : "") + describe(line), line.Count.ToString("N0"), line.Total, line.UnknownCodes);
            foreach (var expense in expenses)
                Item(expense.Title, "—", expense.AmountToman);

            table.Cell().ColumnSpan(2).Background(Colors.Green.Lighten4).Element(Cell)
                .Text(expenses.Count > 0 ? "جمع قابل پرداخت با هزینه‌ها" : "جمع دستمزد").FontSize(8).Bold();
            table.Cell().Background(Colors.Green.Lighten4).Element(Cell).AlignLeft().ContentFromLeftToRight()
                .Text((lines.Sum(x => x.Total) + expenses.Sum(x => x.AmountToman)).ToString("N0")).FontSize(8).Bold();
        });

        static IContainer Cell(IContainer cell) => cell.BorderBottom(0.5f).BorderColor(Colors.Green.Lighten3)
            .PaddingHorizontal(4).PaddingVertical(2);
    }

    private static string PdfScaleTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = value.Trim();
        var match = Regex.Match(text,
            @"^(?:(?<scale>.+?)\s+—\s+)?(?:(?<count>[0-9۰-۹٠-٩]+)\s*ن(?:و)?ت|(?<unknown>تعداد ن(?:و)?ت نامشخص))(?<detail>\s+.*)?$");
        if (!match.Success) return IsolatePdfLatin(text);

        var notes = match.Groups["unknown"].Success ? "تعداد نوت نامشخص" : $"{PersianDigits(match.Groups["count"].Value)} نوت";
        var detail = match.Groups["detail"].Value.Trim();
        if (detail.Length > 0) notes += " " + IsolatePdfLatin(detail);
        var scale = IsolatePdfLatin(match.Groups["scale"].Value);
        return scale.Length == 0 ? notes : $"{notes}، {scale}";
    }

    private static string PersianDigits(string value) =>
        string.Concat(value.Select(digit => (char)('۰' + (int)char.GetNumericValue(digit))));

    // Keep English scale names and their pitch numbers in a single left-to-right run inside the RTL line.
    private static string IsolatePdfLatin(string value) => Regex.Replace(value,
        @"[A-Za-z][A-Za-z0-9#♯♭+./-]*(?:[ \t]+[A-Za-z0-9#♯♭+./-]+)*",
        run => $"\u2066{run.Value}\u2069");

    private static int ActionOrder(int action) => action switch { 2 => 1, 3 => 2, 13 => 3, 5 => 4, 6 => 5, 7 => 6, 8 => 7, _ => 99 };
    private static string Title(ProductionAction action) => action switch { ProductionAction.Dimple => "دیمپل", ProductionAction.Shape => "شیپ", ProductionAction.Design => "دیزاین", ProductionAction.Glue => "چسب", ProductionAction.Tune => "تیون", ProductionAction.FineTune => "فاین تیون", ProductionAction.QualityCheck => "کنترل کیفیت", _ => action.ToString() };
}

public sealed record PayrollCalculation(DateTime From, DateTime To, List<PayrollLine> Lines, List<PayrollUser> Users, List<PayrollRateDto> Rates, List<Guid> HandpanIds, List<string> HandpanCodes, bool ReadyForQc, bool ReadyForPackaging, bool EnteredWarehouse, bool ReadyForExportPackaging, bool ExportWarehouse, List<PayrollUnknownInstrument>? UnknownInstruments = null);
public sealed record PayrollUnknownInstrument(string Code, string TopCode, string BottomCode, string ScaleName);
public sealed record PayrollLine(Guid UserId, string UserName, int DisplayOrder, int Action, string ActionTitle, Guid? MaterialId, string MaterialName, int? BowlType, Guid? ScaleId, string ScaleName, int Count, decimal Rate, decimal Total, bool IsExport = false, bool IsCustom = false, List<string>? UnknownCodes = null);
public sealed record PayrollUser(Guid Id, string FullName, int DisplayOrder);
public sealed record PayrollRateDto(Guid Id, int Action, string ActionTitle, Guid? MaterialId, string MaterialName, int? BowlType, Guid? ScaleId, string ScaleName, bool IsExport, bool IsCustom, decimal Amount);
public sealed record PayrollRateRequest(Guid? Id, int Action, Guid? MaterialId, int? BowlType, Guid? ScaleId, bool IsExport, bool IsCustom, decimal Amount);
public sealed record UserOrderRequest(Guid UserId, int Order);
public sealed record PayrollPaymentRequest(DateTime From, DateTime To, bool ReadyForQc, bool ReadyForPackaging, bool EnteredWarehouse, bool ReadyForExportPackaging, bool ExportWarehouse);
public sealed record PayrollPaymentDto(Guid Id, DateTime From, DateTime To, DateTime PaidAt, string PaidBy, decimal TotalAmount, List<string> HandpanCodes, List<PayrollLine> Lines, bool SentToAccounting);
