namespace TORSEPAN.Panel.Models;

public sealed record PersonalNoteDto(Guid Id, string Title, string Body, DateTime UpdatedUtc, Guid Version);
public sealed record PersonalNoteWriteDto(string Title, string Body, Guid? Version);
