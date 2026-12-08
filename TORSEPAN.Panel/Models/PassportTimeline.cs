using TORSEPAN.Domain.Enums;
using TORSEPAN.Domain.Production;

namespace TORSEPAN.Panel.Models;

public static class PassportTimeline
{
    // The production process reads from the bottom of the timeline upward.
    private static readonly (int Action, string Title, bool SplitByBowl)[] Stages =
    [
        (12, "ثبت فروش", false),
        (13, "دیزاین", true),
        (9, "بسته‌بندی", false),
        (8, "QC", false),
        (7, "فاین تیون", false),
        (5, "چسب", false),
        (6, "تیون", true),
        (4, "پخت", true),
        (3, "شیپ", true),
        (2, "دیمپل", true),
        (1, "ثبت کاسه", true)
    ];

    public static List<BowlStageHistoryDto> Build(DimpleBowlDto bowl)
    {
        var history = bowl.History.Where(item => item.ActionTitle != "خروج از اتاق چسب")
            .ToLookup(item => item.Action);
        var paired = !string.IsNullOrWhiteSpace(bowl.HandpanCode);
        var timeline = new List<BowlStageHistoryDto>();

        foreach (var (action, title, splitByBowl) in Stages)
        {
            if (!history.Contains(action)) continue;

            var events = history[action];
            if (action == (int)ProductionAction.QualityCheck)
            {
                var pastQc = paired && ((ProductionStage)bowl.Stage).IsPastQualityControl();
                var latest = events.Where(item => !pastQc || string.IsNullOrWhiteSpace(item.Details))
                    .MaxBy(item => item.PerformedAt);
                if (latest is null) continue;
                events = [latest];
            }

            var parts = events.SelectMany(Expand).ToList();
            timeline.Add(new BowlStageHistoryDto
            {
                Action = action,
                ActionTitle = title,
                PerformedAt = events.Max(item => item.PerformedAt),
                PerformedBy = JoinDistinct(parts.Select(part => part.PerformedBy)),
                Details = JoinDistinct(parts.Select(part => part.Details)),
                BowlPerformers = paired && splitByBowl
                    ? parts.OrderBy(part => part.Label == "کاسه رو" ? 0 : part.Label == "کاسه زیر" ? 1 : 2)
                        .ThenByDescending(part => part.PerformedAt).ToList()
                    : []
            });
        }

        return timeline;
    }

    private static IEnumerable<BowlStagePerformerDto> Expand(BowlStageHistoryDto item)
    {
        if (item.BowlPerformers.Count == 0)
        {
            yield return new BowlStagePerformerDto
            {
                Label = Side(item.ActionTitle),
                PerformedBy = item.PerformedBy,
                Details = item.Details,
                PerformedAt = item.PerformedAt == default ? null : item.PerformedAt
            };
            yield break;
        }

        foreach (var part in item.BowlPerformers)
        {
            yield return new BowlStagePerformerDto
            {
                Label = Side(part.Label),
                PerformedBy = part.PerformedBy,
                Details = part.Details,
                PerformedAt = part.PerformedAt ??
                    (item.BowlPerformers.Count == 1 && item.PerformedAt != default ? item.PerformedAt : null)
            };
        }
    }

    private static string Side(string label) => label.Contains("کاسه زیر") ? "کاسه زیر"
        : label.Contains("کاسه رو") ? "کاسه رو" : "انجام‌دهنده";

    private static string JoinDistinct(IEnumerable<string> values) =>
        string.Join("، ", values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct());
}
