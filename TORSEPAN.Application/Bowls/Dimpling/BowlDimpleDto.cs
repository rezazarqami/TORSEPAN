namespace TORSEPAN.Application.Bowls.Dimpling;

public sealed class BowlDimpleDto
{
    public Guid Id { get; init; }
    public Guid? HandpanId { get; set; }
    public int? PackagingExportLocation { get; set; }
    public string ProductionCode { get; init; } = string.Empty;
    public int BowlType { get; init; }
    public int? NoteCount { get; set; }
    public int? TopNoteCount { get; set; }
    public int? BottomNoteCount { get; set; }
    public int? InstrumentNoteCount { get; set; }
    public bool HasNotes { get; init; }
    public int InstrumentType { get; init; }
    public int Status { get; init; }
    public int Stage { get; set; }
    public string? OrderCustomerName { get; set; }
    public string ScaleName { get; set; } = "نامشخص";
    public bool IsCustomScale { get; set; }
    public bool IsHandpanScale { get; set; }
    public string HandpanCode { get; set; } = string.Empty;
    public string TopBowlCode { get; set; } = string.Empty;
    public string BottomBowlCode { get; set; } = string.Empty;
    public string DesignName { get; set; } = "ساده";
    public string BottomDesignName { get; set; } = "ساده";
    public List<string> Notes { get; init; } = [];
    public List<string> InstrumentNotes { get; init; } = [];
    public List<BowlStageHistoryDto> History { get; init; } = [];
}

public sealed class BowlStageHistoryDto
{
    public List<BowlStagePerformerDto> BowlPerformers { get; init; } = [];
    public int Action { get; init; }
    public string ActionTitle { get; init; } = string.Empty;
    public string PerformedBy { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
    public DateTime PerformedAt { get; init; }
}

public sealed class BowlStagePerformerDto
{
    public DateTime? PerformedAt { get; set; }
    public string Label { get; init; } = string.Empty;
    public string PerformedBy { get; init; } = string.Empty;
    public string Details { get; init; } = string.Empty;
}
