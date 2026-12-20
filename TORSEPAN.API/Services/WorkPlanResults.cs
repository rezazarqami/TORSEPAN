using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;
using TORSEPAN.Infrastructure.Persistence;
using static TORSEPAN.API.Controllers.WorkPlansController;

namespace TORSEPAN.API.Services;

internal sealed record WorkPlanTaskResult(string Key, string Label, int Target, int Actual, bool? Passed);
internal sealed record WorkPlanUserResult(Guid UserId, string FullName, string Title, bool IsActive, string[] Roles,
    bool HasPlan, Guid? Revision, DateTime? EffectiveDate, bool IsException, string Notes,
    List<TaskLine> Options, WorkPlanTaskResult[] Tasks);
internal sealed record WorkPlanPerson(WorkPlanUserResult Result, int TuneCount, int FineTuneCount);
internal sealed record WorkPlanDayResult(DateTime Date, WorkPlanPerson[] People);

internal sealed class WorkPlanResults(TORSEPANDbContext db)
{
    internal static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    internal async Task<WorkPlanDayResult> ReadAsync(DateTime day, Guid? ownId, bool recurringOnly,
        CancellationToken ct, DateTime? cutoffUtc = null)
    {
        day = day.Date;
        var localDay = DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
        var users = await db.Users.AsNoTracking().Include(x => x.UserRoles).ThenInclude(x => x.Role)
            .Where(x => !x.IsDeleted && (!ownId.HasValue || x.Id == ownId))
            .OrderBy(x => x.DisplayOrder).ThenBy(x => x.FullName).ThenBy(x => x.Id).ToListAsync(ct);
        users = users.Where(x => !Roles(x).Contains("ProductionManager")).ToList();
        var ids = users.Select(x => x.Id).ToArray();
        var plans = await db.WorkPlans.AsNoTracking()
            .Where(x => ids.Contains(x.UserId) && x.EffectiveDate <= day).ToListAsync(ct);
        var start = TimeZoneInfo.ConvertTimeToUtc(localDay, Tehran);
        var end = cutoffUtc ?? TimeZoneInfo.ConvertTimeToUtc(localDay.AddDays(1), Tehran);
        var actual = await db.ProductionEvents.AsNoTracking()
            .Where(x => ids.Contains(x.UserId) && x.EventDate >= start && x.EventDate < end
                && x.Result == EventResult.Completed && !x.Description.StartsWith("NOTE:")
                && !x.Description.StartsWith("LEGACY_STOCK:") && x.Description != "Released from glue room")
            .WithoutFineTuneRework(db.ProductionEvents)
            .GroupBy(x => new { x.UserId, x.Action, BowlType = x.Bowl != null ? (int)x.Bowl.BowlType : 0 })
            .Select(g => new { g.Key.UserId, g.Key.Action, g.Key.BowlType, Count = g.Count() }).ToListAsync(ct);
        var byUser = actual.ToLookup(x => x.UserId);
        var people = users.Select(user =>
        {
            var roles = Roles(user);
            var options = Options(roles);
            var plan = Resolve(plans, user.Id, day, recurringOnly);
            var tasks = plan is null ? options : JsonSerializer.Deserialize<List<TaskLine>>(plan.TasksJson)!;
            var userActual = byUser[user.Id];
            var results = tasks.Select(task =>
            {
                var parts = task.Key.Split(':');
                var action = int.Parse(parts[0]);
                var bowl = int.Parse(parts[1]);
                var count = userActual.Where(x => (int)x.Action == action && (bowl == 0 || x.BowlType == bowl))
                    .Sum(x => x.Count);
                return new WorkPlanTaskResult(task.Key, task.Label, task.Target, count,
                    plan is not null && task.Target > 0 ? count >= task.Target : null);
            }).ToArray();
            var result = new WorkPlanUserResult(user.Id, user.FullName, user.Title, user.IsActive, roles,
                plan is not null, plan?.Revision, plan?.EffectiveDate, plan?.IsException ?? false,
                plan?.Notes ?? "", options, results);
            return new WorkPlanPerson(result,
                userActual.Where(x => x.Action == ProductionAction.Tune).Sum(x => x.Count),
                userActual.Where(x => x.Action == ProductionAction.FineTune).Sum(x => x.Count));
        }).ToArray();

        return new WorkPlanDayResult(day, people);
    }
}
