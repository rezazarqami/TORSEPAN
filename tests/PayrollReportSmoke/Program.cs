using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Drawing;
using QuestPDF.Infrastructure;
using TORSEPAN.API.Controllers;
using TORSEPAN.API.Reporting;
using TORSEPAN.API.Services;
using TORSEPAN.Application.Bowls.Dimpling;
using TORSEPAN.Application.Common.Interfaces;
using TORSEPAN.Infrastructure.Persistence.Repositories;
using TORSEPAN.Domain.Entities;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Infrastructure.Persistence;

void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
if (OperatingSystem.IsLinux()) NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
    (n, _, _) => n == "sqlite3" ? NativeLibrary.Load("libsqlite3.so.0") : IntPtr.Zero);
SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
await using var db = new TORSEPANDbContext(new DbContextOptionsBuilder<TORSEPANDbContext>().UseSqlite(connection).Options);
await db.Database.EnsureCreatedAsync();
var user = new User("payroll-test", "کاربر آزمایشی");
var material = new Material("Stainless Steel", MaterialCategory.BowlMaterial);
var scale = new Scale("D Kurd", ScaleUsage.All);
db.AddRange(user, material, scale);
await db.SaveChangesAsync();
Handpan Add(string code, int? topNotes, int? bottomNotes, bool custom = false)
{
    var top = new Bowl(code, BowlType.Top, true, InstrumentType.Standard, material.Id);
    var bottom = new Bowl("B-" + code, BowlType.Bottom, true, InstrumentType.Standard, material.Id);
    if (custom) top.SetCustomScalePending();
    top.SetScale(scale.Id); bottom.SetScale(scale.Id);
    if (topNotes.HasValue) top.SetNoteCount(topNotes.Value);
    if (bottomNotes.HasValue) bottom.SetNoteCount(bottomNotes.Value);
    var assembly = new HandpanAssembly(top.Id, bottom.Id);
    var handpan = assembly.CreateHandpan(code);
    handpan.SetScale(scale.Id); handpan.SetNoteCountFromBowls(top, bottom);
    handpan.ChangeStage(ProductionStage.FinishedWarehouse);
    db.AddRange(top, bottom, assembly, handpan,
        new ProductionEvent(handpan.Id, assembly.Id, null, user.Id, ProductionAction.FineTune, EventResult.Completed, null, "test"),
        new ProductionEvent(handpan.Id, assembly.Id, null, user.Id, ProductionAction.Packaging, EventResult.Completed, null, "test"),
        new ProductionEvent(null, null, top.Id, user.Id, ProductionAction.Tune, EventResult.Completed, null, "test"),
        new ProductionEvent(null, null, bottom.Id, user.Id, ProductionAction.Tune, EventResult.Completed, null, "test"));
    return handpan;
}
var reworked = Add("TEST-92", 9, 2); Add("TEST-93", 9, 3, true); Add("TEST-102", 10, 2);
Add("TEST-UNKNOWN", null, 2); Add("TEST-UNKNOWN-BOTTOM", 9, null);
db.Add(new PayrollRate(ProductionAction.Tune, material.Id, BowlType.Top, null, false, false, 100));
var repairer = new User("repairer", "اصلاح‌کننده");
var qcUser = new User("quality", "کنترل کیفیت");
db.AddRange(repairer, qcUser);
var pair = db.HandpanAssemblies.Local.Single(x => x.Id == reworked.AssemblyId);
var pairedBowls = db.Bowls.Local.Where(x => x.Id == pair.TopBowlId || x.Id == pair.BottomBowlId).ToArray();
reworked.ChangeStage(ProductionStage.WaitingForQualityControl);
foreach (var bowl in pairedBowls) bowl.ChangeStage(ProductionStage.WaitingForQualityControl);
await db.SaveChangesAsync();
var unit = new UnitOfWork(db, new UserRepository(db), null!, null!, null!, new HandpanRepository(db),
    new HandpanAssemblyRepository(db), new BowlRepository(db), null!, new ScaleRepository(db), new ProductionEventRepository(db));
var qc = new CompleteHandpanQualityControlCommandHandler(unit, new FixtureUser(qcUser.Id));
var fineTune = new CompleteHandpanFinalTuneCommandHandler(unit, new FixtureUser(repairer.Id));
var passport = new GetBowlForDimpleQueryHandler(unit);
var code = reworked.SerialNumber;
var bowlIds = pairedBowls.Select(b => b.Id).ToArray();
Task<bool> BothBowlsAt(ProductionStage stage) => db.Bowls.AsNoTracking()
    .Where(b => bowlIds.Contains(b.Id)).AllAsync(b => b.Stage == stage);
db.ChangeTracker.Clear();

Check((await qc.Handle(new(code, false, "OutOfTune", null), default)).IsSuccess &&
    await BothBowlsAt(ProductionStage.WaitingForFinalTune), "QC rejection returns both bowls for rework");
Check((await passport.Handle(new(code), default)).Value!.History.Any(x => x.Action == 8 && x.Details == "رد شده"),
    "passport displays a pending QC rejection");

db.Add(new ProductionEvent(reworked.Id, pair.Id, null, repairer.Id, ProductionAction.FineTune,
    EventResult.Completed, null, "Final tune completed"));
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
Check((await fineTune.Handle(new(code, OperationDuration.Minutes10), default)).IsSuccess,
    "correction returns the instrument to QC");
db.ChangeTracker.Clear();
Check((await fineTune.Handle(new(code, OperationDuration.Minutes10), default)).IsSuccess,
    "retry succeeds without adding another record");
var repairs = await db.ProductionEvents.Where(x => x.HandpanId == reworked.Id && x.Action == ProductionAction.FineTuneRework).ToListAsync();
Check(repairs.Count == 1 && repairs[0].UserId == repairer.Id, "rework has a distinct event and records the correcting worker once");
Check((await qc.Handle(new(code, true, null, null), default)).IsSuccess &&
    await BothBowlsAt(ProductionStage.WaitingForPackaging), "QC approval advances both bowls to packaging");
foreach (var bowlCode in pairedBowls.Select(x => x.ProductionCode))
{
    var history = (await passport.Handle(new(bowlCode), default)).Value!.History;
    Check(history.Single(x => x.Action == 7).PerformedBy == user.FullName &&
        history.Single(x => x.Action == 8) is { Details: "" } approval && approval.PerformedBy == qcUser.FullName &&
        history.All(x => x.Action != 15 && x.Details != "رد شده"),
        "approved passport shows the original fine tuner and only the approved QC from " + bowlCode);
}
await new SaleProfitService(db).UpdateAsync(reworked, 100000m, MoneyCurrency.Toman);
await db.SaveChangesAsync();
Check((await db.SaleProfitEntries.SingleAsync(x => x.HandpanId == reworked.Id &&
    x.Action == ProductionAction.FineTune)).UserId == user.Id, "only the original fine tuner accrues the fine-tune profit share");
await db.SaveChangesAsync(); db.ChangeTracker.Clear();
var manager = new User("workshop-manager", "آبتین ترسه");
db.AddRange(manager, new ProductionEvent(reworked.Id, pair.Id, null, manager.Id,
    ProductionAction.QualityCheck, EventResult.Completed, null, "test"));
await db.SaveChangesAsync();
var controller = new PayrollController(db, null!, null!, null!, null!);
Check(await controller.SaveRate(new(null, 8, material.Id, 1, scale.Id, false, false, 250_000m), default) is NoContentResult,
    "quality control rate saves through the normal payroll endpoint");

var result = (OkObjectResult)await controller.Get(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
var c = (PayrollCalculation)result.Value!;
Check(c.Lines.All(x => x.UserId != manager.Id), "workshop manager has no payable operations");
Check(c.Rates.Single(x => x.Action == 8) is { MaterialId: null, BowlType: null, ScaleId: null } &&
    c.Lines.Single(x => x.Action == 8) is { Count: 1, Total: 250_000m } qcLine && qcLine.UserId == qcUser.Id,
    "only approved quality control pays the configured per-instrument rate to its performer");

Check(c.Lines.Where(x => x.Action == 7).Sum(x => x.Count) == 5 && c.Lines.All(x => x.UserId != repairer.Id),
    "payroll counts only original fine tunes, including records from before the fix");
Check(c.UnknownInstruments!.Select(x => x.Code).SequenceEqual(new[] { "TEST-UNKNOWN", "TEST-UNKNOWN-BOTTOM" }), "unknown notes return exact instrument and bowl codes");
Check(c.Lines.All(x => !x.IsCustom), "legacy Custom operations use ordinary classification");
Check(c.Lines.Where(x => x.Action == 6 && x.BowlType == 1).All(x => x.Rate == 100), "legacy Custom uses ordinary payroll rates");
var names = c.Lines.Where(x => x.Action == 7).Select(x => x.ScaleName).ToList();
Check(names.Any(x => x.Contains("(9+2)")) && names.Any(x => x.Contains("(9+3)")) && names.Any(x => x.Contains("(10+2)")), "completed summary distinguishes top and bottom combinations");
Check(c.Lines.Any(x => x.Action == 6 && x.BowlType == 2 && x.ScaleName.Contains("3 نوت")), "bottom note counts remain visible");
PayrollLine Line(string name, int count, bool custom = false) => new(user.Id, "کاربر آزمایشی", 0, 6, "تیون", material.Id, material.Name, 1, Guid.NewGuid(), name, count, 2000000, count * 2000000m, true, custom);
var originals = new[] { Line("D Kurd ۹", 9), Line("D Kurd 9 نوت", 5, true) };
var merged = PayrollReportGrouping.Merge(originals);
Check(merged.Count == 1 && merged[0].Count == 14 && merged[0].Total == 28000000, "9 plus 5 export aliases merge despite legacy IDs and Custom");
Check(PayrollReportGrouping.Merge([Line("2 نوت", 3) with { BowlType = 2 }, Line("3 نوت", 5) with { BowlType = 2 }]).Count == 2, "different bottom counts never merge");
Check(PayrollReportGrouping.Merge(c.Lines).Sum(x => x.Total) == c.Lines.Sum(x => x.Total), "report aggregation preserves exact payable totals");
Check(PayrollReportGrouping.Merge(c.Lines).Where(x => x.Action == 6).Select(x => x.BowlType).SequenceEqual(PayrollReportGrouping.Merge(c.Lines).Where(x => x.Action == 6).Select(x => x.BowlType).OrderBy(x => x)), "all tune top bowls precede bottom bowls");
Check(c.Lines.Where(x => x.ScaleName.Contains("نامشخص")).All(x => x.UnknownCodes is { Count: > 0 }), "each unknown operation row carries the exact source codes");
Check(c.Lines.Single(x => x.Action == 6 && x.BowlType == 1 && x.ScaleName.Contains("نامشخص")).UnknownCodes!.SequenceEqual(["TEST-UNKNOWN"]), "unknown tune row identifies its bowl, not unrelated instruments");
Check(c.Lines.Where(x => x.Action == 7 && x.ScaleName.Contains("نامشخص")).SelectMany(x => x.UnknownCodes!).OrderBy(x => x).SequenceEqual(["TEST-UNKNOWN", "TEST-UNKNOWN-BOTTOM"]), "fine tune rows identify instruments with either side unknown");
Check(c.Lines.Where(x => !x.ScaleName.Contains("نامشخص")).All(x => x.UnknownCodes is not { Count: > 0 }), "known rows do not receive unrelated warning codes");
var steel = Line("D Kurd — 9 نوت", 2);
var velvet = steel with { MaterialId = Guid.NewGuid(), MaterialName = "VELVET", Count = 3, Rate = 500_000m, Total = 1_500_000m };
var compact = PayrollReportGrouping.Merge(new[]
{
    steel, velvet, velvet with { ScaleName = "Hijaz — 9 نوت" },
    steel with { IsExport = false }, steel with { BowlType = 2 }, steel with { Action = 3 }
}.Select(PayrollReportGrouping.ForWageReport));
Check(compact.Count == 5 && compact.Single(x => x.Count == 5) is { Total: 5_500_000m, MaterialName: "" },
    "PDF combines steel and velvet for one operation, scale and note count while preserving payable amounts");
var fineTunes = PayrollReportGrouping.Merge(new[]
{
    steel with { Action = 7, BowlType = null, ScaleName = "D Kurd — 12 نوت \u200E(9+3)\u200E" },
    velvet with { Action = 7, BowlType = null, ScaleName = "D Kurd — 12 نوت (10+2)" }
}.Select(PayrollReportGrouping.ForWageReport));
Check(fineTunes.Single() is { Count: 5, ScaleName: "D Kurd — 12 نوت" },
    "PDF groups fine tuning by total note count and scale");
var unknownMerged = PayrollReportGrouping.Merge([
    Line("D Kurd — تعداد نوت نامشخص", 2) with { UnknownCodes = ["A-1", "A-2"] },
    Line("D Kurd — تعداد نوت نامشخص", 1) with { UnknownCodes = ["A-2", "A-3"] }]);
Check(unknownMerged.Single().Count == 3 && unknownMerged.Single().UnknownCodes!.SequenceEqual(["A-1", "A-2", "A-3"]), "merged report rows union and deduplicate all unknown codes without altering quantities");
var legacyLine = System.Text.Json.JsonSerializer.Deserialize<PayrollLine>(System.Text.Json.JsonSerializer.Serialize(originals[0]).Replace(",\"UnknownCodes\":null", ""));
Check(PayrollReportGrouping.Merge([legacyLine!]).Single().Count == 9, "old payment snapshots without code metadata remain readable");
QuestPDF.Settings.License = LicenseType.Community;
using (var font = typeof(PayrollController).Assembly.GetManifestResourceStream("TORSEPAN.API.Assets.Vazirmatn-Regular.ttf")!) FontManager.RegisterFont(font);
var charts = new ProductionAnalytics(c.From,c.To,0,0,0,0,0,0,0,0,[],[],[],0,0,0,0,[],[],[]);
var scaleTitle = typeof(PayrollController).GetMethod("PdfScaleTitle", BindingFlags.NonPublic | BindingFlags.Static)!;
string PdfScale(string title) => (string)scaleTitle.Invoke(null, [title])!;
Check(PdfScale("A2 Hijaz — 9 نوت") == "۹ نوت، \u2066A2 Hijaz\u2069" &&
      PdfScale("F# pygmy — 12 نوت") == "۱۲ نوت، \u2066F# pygmy\u2069",
    "RTL payroll text keeps the Persian note count together and isolates the scale name");
Check(PdfScale("2 نت") == "۲ نوت" && PdfScale("D Kurd — تعداد نوت نامشخص") == "تعداد نوت نامشخص، \u2066D Kurd\u2069",
    "count-only and unknown-note payroll text is readable");
var buildPdf = typeof(PayrollController).GetMethod("BuildPdf", BindingFlags.NonPublic | BindingFlags.Static)!;
var bytes = (byte[])buildPdf.Invoke(null, [c with { Lines = c.Lines.Concat(originals).ToList() }, charts, null, null])!;
Check(bytes.Length > 1000, "actual payroll PDF renders with unknown codes and grouped operations");

var output = Environment.GetEnvironmentVariable("PAYROLL_PDF_PREVIEW");
if (output is not null)
{
    var sampleNames = new[] { "رضا ضرغامی", "علی شاطریان", "فؤاد احمدفیض", "محمدرضا رنجبر", "امیر احمدی", "مهدی محمدی", "سعید رضایی", "حسین کریمی", "آبتین ترسه" };
    var people = sampleNames.Select((name, i) => new PayrollUser(Guid.NewGuid(), name, i)).ToList();
    var lines = people.SelectMany(person => Enumerable.Range(0, 4 + person.DisplayOrder % 3).Select(i =>
    {
        var action = person.DisplayOrder == 0 ? (i < 2 ? 6 : 7) : new[] { 2, 3, 5, 6, 7, 8 }[i];
        var label = action switch { 2 => "دیمپل", 3 => "شیپ", 5 => "چسب", 6 => "تیون", 7 => "فاین تیون", _ => "کنترل کیفیت" };
        var scaleName = person.DisplayOrder == 0 && i == 0 ? "A2 Hijaz" : i == 3 ? "F# pygmy" : "D Kurd";
        var notes = action is 2 or 3 or 6 or 7 ? $"{scaleName} — {9 + i} نوت" : "";
        var bowl = action is 2 or 3 or 6 ? (int?)(i % 2 + 1) : null;
        var count = 5 + i + person.DisplayOrder % 3;
        var rate = 300_000m + 125_000m * i;
        return new PayrollLine(person.Id, person.FullName, person.DisplayOrder, action, label, null,
            i == 1 ? "Stainless Steel" : "", bowl, null, notes, count, rate, count * rate, i == 5);
    })).ToList();
    var sampleOwnerLine = lines.First(x => x.UserId == people[0].Id);
    lines.Add(sampleOwnerLine with { MaterialId = Guid.NewGuid(), MaterialName = "VELVET", Count = 3, Total = 900_000m });
    var sample = c with { From = new(2026, 11, 22), To = new(2026, 12, 18), Users = people,
        Lines = lines, UnknownInstruments = [], HandpanCodes = ["TP-101", "TP-102", "TP-103", "TP-104"] };
    var expenses = new List<PersonalExpense>
    {
        new(Guid.NewGuid(), people[0].Id, "هزینه سرور", 580_000m, new(2026, 12, 10)),
        new(Guid.NewGuid(), people[0].Id, "هزینه جعبه و بسته‌بندی", 610_000m, new(2026, 12, 11))
    };
    var sampleCharts = new ProductionAnalytics(sample.From, sample.To, 52, 22, 74, 58, 16, 74, 67, 7,
        [new("آبان", 67, 67), new("آذر", 74, 67)], [], [], 28, 28, 24, 4,
        [new("آبان", 24, 24), new("آذر", 28, 24)], [], []);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
    await File.WriteAllBytesAsync(output, (byte[])buildPdf.Invoke(null, [sample, sampleCharts, people[0].Id, expenses])!);
}



sealed class FixtureUser(Guid id) : IUserContext
{
    public Guid? UserId => id;
    public string? UserName => null;
    public string? FullName => null;
    public bool IsAuthenticated => true;
    public IReadOnlyCollection<string> Roles => [];
    public bool IsInRole(string role) => false;
}
