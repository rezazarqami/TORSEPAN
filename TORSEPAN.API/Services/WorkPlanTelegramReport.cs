using System.Globalization;
using TORSEPAN.Infrastructure.Persistence;
using TORSEPAN.Infrastructure.Services;

namespace TORSEPAN.API.Services;

internal sealed class WorkPlanTelegramReport(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<WorkPlanTelegramReport> logger) : BackgroundService
{
    // The relay accepts 16 KiB of JSON. A UTF-16 code unit can take six bytes when escaped.
    internal const int MaxMessageLength = 2500;
    private static readonly TimeSpan ReportTime = TimeSpan.FromHours(20);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    internal static DateTime CutoffUtc(DateTime day) => TimeZoneInfo.ConvertTimeToUtc(
        DateTime.SpecifyKind(day.Date + ReportTime, DateTimeKind.Unspecified), WorkPlanResults.Tehran);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTime? reportDay = null;
        IReadOnlyList<string>? messages = null;
        var nextPart = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            var day = TimeZoneInfo.ConvertTime(now, WorkPlanResults.Tehran).Date;
            var cutoff = CutoffUtc(day);
            var delay = cutoff - now.UtcDateTime;
            if (delay <= TimeSpan.Zero)
            {
                if (reportDay != day)
                {
                    reportDay = day;
                    messages = null;
                    nextPart = 0;
                }

                delay = CutoffUtc(day.AddDays(1)) - now.UtcDateTime;
                if (messages is null || nextPart < messages.Count)
                {
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (messages is null)
                        {
                            var db = scope.ServiceProvider.GetRequiredService<TORSEPANDbContext>();
                            var result = await new WorkPlanResults(db).ReadAsync(day, null, false, stoppingToken, cutoff);
                            messages = BuildMessages(result);
                        }

                        var sender = scope.ServiceProvider.GetRequiredService<IOrderReminderSender>();
                        while (nextPart < messages.Count)
                        {
                            var key = FormattableString.Invariant($"work-plan:{day:yyyyMMdd}:{nextPart + 1}");
                            await sender.SendAsync(key, messages[nextPart], stoppingToken);
                            nextPart++;
                        }
                        logger.LogInformation("Telegram work plan report delivered for {Day:yyyy-MM-dd}.", day);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception ex)
                    {
                        logger.LogWarning("Telegram work plan report for {Day:yyyy-MM-dd} will retry: {FailureType}.",
                            day, ex.GetType().Name);
                        delay = RetryInterval;
                    }
                }
            }

            try
            {
                var elapsed = clock.GetUtcNow() - now;
                await Task.Delay(delay > elapsed ? delay - elapsed : TimeSpan.Zero, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    internal static IReadOnlyList<string> BuildMessages(WorkPlanDayResult report)
    {
        var date = report.Date.ToString("yyyy/MM/dd", CultureInfo.GetCultureInfo("fa-IR"));
        var title = $"📋 نتیجهٔ برنامهٔ کاری | {date}";
        var summary = $"{title}\nتا ساعت ۲۰:۰۰ تهران\n" +
            $"تیون: {report.People.Sum(person => person.TuneCount)} | فاین‌تیون: {report.People.Sum(person => person.FineTuneCount)}";
        var parts = new List<string>();
        var current = summary;
        var personCount = 0;
        foreach (var person in report.People)
        {
            var row = person.Result;
            var tasks = row.Tasks.Where(task => task.Target > 0 || task.Actual > 0).ToArray();
            var hasActivity = tasks.Any(task => task.Actual > 0) || person.TuneCount > 0 || person.FineTuneCount > 0;
            if (!hasActivity && (!row.IsActive || !row.HasPlan))
                continue;

            personCount++;
            var heading = SingleLine(row.FullName, 120);
            if (person.TuneCount > 0 || person.FineTuneCount > 0)
                heading += $" | تیون: {person.TuneCount}، فاین‌تیون: {person.FineTuneCount}";

            var lines = tasks.Select(task =>
            {
                var label = SingleLine(task.Label, 100);
                return task.Passed switch
                {
                    true => $"✅ {label} — {task.Actual} از {task.Target}",
                    false => $"❌ {label} — {task.Actual} از {task.Target}",
                    null => $"• {label} — {task.Actual} ثبت‌شده، بدون هدف"
                };
            }).ToList();
            if (!tasks.Any(task => task.Passed.HasValue))
            {
                lines.Add(row.HasPlan ? "• برنامهٔ بدون هدف تعدادی" : "• برنامه تعیین نشده");
                if (!string.IsNullOrWhiteSpace(row.Notes))
                    lines.Add($"• {SingleLine(row.Notes, 180)}");
            }

            var block = heading + "\n" + string.Join("\n", lines);
            if (current.Length + block.Length + 2 > MaxMessageLength)
            {
                parts.Add(current);
                current = title + " (ادامه)";
            }
            current += "\n\n" + block;
        }

        if (personCount == 0)
            current += "\n\nبرای امروز برنامه یا عملکردی ثبت نشده است.";
        parts.Add(current);
        return parts;
    }

    private static string SingleLine(string value, int limit)
    {
        var line = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (line.Length <= limit) return line;
        var length = char.IsHighSurrogate(line[limit - 1]) ? limit - 1 : limit;
        return line[..length] + "…";
    }
}
