namespace TORSEPAN.Domain.Entities;

public sealed class PersonalNote
{
    private PersonalNote() { }

    public PersonalNote(Guid userId, string title, string body)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Edit(title, body);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Title { get; private set; } = "";
    public string Body { get; private set; } = "";
    public DateTime UpdatedUtc { get; private set; }
    public Guid Version { get; private set; }

    public void Edit(string title, string body)
    {
        Title = title;
        Body = body;
        UpdatedUtc = DateTime.UtcNow;
        Version = Guid.NewGuid();
    }
}
