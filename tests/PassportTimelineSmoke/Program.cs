using TORSEPAN.Domain.Enums;
using TORSEPAN.Panel.Models;
var b=new DimpleBowlDto {HandpanCode="0773"};
foreach(var (action,label,name) in new[]{(1,"ثبت کاسه رو","الف"),(1,"ثبت کاسه زیر","ب"),(2,"دیمپل کاسه رو","الف"),(2,"دیمپل کاسه زیر","ب"),(9,"بسته‌بندی عادی","پ"),(10,"ورود به انبار","پ"),(10,"ورود به انبار","پ"),(14,"انتقال انبار","ت"),(5,"خروج از اتاق چسب","پ")})
b.History.Add(new(){Action=action,ActionTitle=label,PerformedBy=name,PerformedAt=DateTime.UtcNow});
var rows=PassportTimeline.Build(b);
if(rows.Count!=3||rows.Single(x=>x.Action==1).BowlPerformers.Count!=2||rows.Any(x=>x.Action==10||x.Action==14||x.Action==5))throw new Exception("Unexpected stages");
b.HandpanCode="";
if(PassportTimeline.Build(b).Any(x=>x.BowlPerformers.Count>0))throw new Exception("Single bowl must not repeat side labels");
Console.WriteLine("PASS paired stages merge, warehouse noise excluded, single bowl labels compact");


var earlier = new DateTime(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);
var later = earlier.AddDays(3).AddHours(2);
var paired = new DimpleBowlDto { HandpanCode = "S10208" };
paired.History.AddRange(new[] { 9, 8, 7, 5, 6, 4, 3, 2 }
    .Select(action => new BowlStageHistoryDto { Action = action, PerformedAt = earlier }));
paired.History.Add(new() { Action = 1, ActionTitle = "ثبت کاسه زیر", PerformedBy = "ب", PerformedAt = later });
paired.History.Add(new() { Action = 1, ActionTitle = "ثبت کاسه رو", PerformedBy = "الف", PerformedAt = earlier });
paired.History.Single(row => row.Action == 4).BowlPerformers =
[
    new() { Label = "پخت کاسه زیر", PerformedBy = "ب", PerformedAt = later },
    new() { Label = "پخت کاسه رو", PerformedBy = "الف", PerformedAt = earlier }
];
var ordered = PassportTimeline.Build(paired);
if (!ordered.Select(row => row.Action).SequenceEqual(new[] { 9, 8, 7, 5, 6, 4, 3, 2, 1 }))
    throw new Exception("Production order must not depend on dates");
foreach (var action in new[] { 1, 4 })
{
    var parts = ordered.Single(row => row.Action == action).BowlPerformers;
    if (parts.Count != 2 || parts[0].Label != "کاسه رو" || parts[0].PerformedAt != earlier ||
        parts[1].Label != "کاسه زیر" || parts[1].PerformedAt != later)
        throw new Exception("Each bowl must keep its own timestamp");
}
Console.WriteLine("PASS production order and separate dates and times for both bowls");

var approved = new DimpleBowlDto
{
    HandpanCode = "QC-123",
    Stage = (int)ProductionStage.WaitingForPackaging
};
approved.History.Add(new() { Action = 8, PerformedBy = "ردکننده", Details = "رد شده", PerformedAt = earlier });
if (PassportTimeline.Build(approved).Any(row => row.Action == 8))
    throw new Exception("A stale rejection must not appear once packaging is pending");
approved.History.Add(new() { Action = 8, PerformedBy = "تأییدکننده", PerformedAt = later });
var currentQc = PassportTimeline.Build(approved).Single(row => row.Action == 8);
if (currentQc.PerformedBy != "تأییدکننده" || currentQc.Details != "")
    throw new Exception("Passport must display only the current QC decision");
Console.WriteLine("PASS approved passport suppresses stale QC rejections");
