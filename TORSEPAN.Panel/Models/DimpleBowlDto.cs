namespace TORSEPAN.Panel.Models;

public sealed class DimpleBowlDto
{
    public Guid Id { get; set; }
    public Guid? HandpanId { get; set; }
    public int? PackagingExportLocation { get; set; }
    public string ProductionCode { get; set; } = string.Empty;
    public int BowlType { get; set; }
    public bool HasNotes { get; set; }
    public int? NoteCount { get; set; }
    public int? TopNoteCount { get; set; }
    public int? BottomNoteCount { get; set; }
    public int? InstrumentNoteCount { get; set; }
    public int InstrumentType { get; set; }
    public int Status { get; set; }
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
    public List<string> Notes { get; set; } = [];
    public List<string> InstrumentNotes { get; set; } = [];
    public List<BowlStageHistoryDto> History { get; set; } = [];
}

public sealed class BowlStageHistoryDto
{
    public List<BowlStagePerformerDto> BowlPerformers { get; set; } = [];
    public int Action { get; set; }
    public string ActionTitle { get; set; } = string.Empty;
    public string PerformedBy { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public DateTime PerformedAt { get; set; }
}

public sealed class BowlStagePerformerDto
{
    public DateTime? PerformedAt { get; set; }
    public string Label { get; set; } = string.Empty;
    public string PerformedBy { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}
