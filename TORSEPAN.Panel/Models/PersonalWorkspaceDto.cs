namespace TORSEPAN.Panel.Models;
public sealed class MessagePushKeyDto { public string PublicKey { get; set; } = ""; public Guid UserId { get; set; } }
public sealed class MessagePushSubscriptionDto { public string Endpoint { get; set; } = ""; public string P256dh { get; set; } = ""; public string Auth { get; set; } = ""; }
public sealed class MyActivityDto
{
    public DateTime From {get;set;}
    public DateTime To {get;set;}
    public int Total {get;set;}
    public int Completed {get;set;}
    public int Page {get;set;} = 1;
    public int PageSize {get;set;} = 50;
    public List<MyActivitySummaryRow> Summary {get;set;} = [];
    public List<MyActivityRow> Items {get;set;} = [];
}
public sealed class MyActivitySummaryRow { public string Operation {get;set;} = ""; public int Count {get;set;} }
public sealed class MyActivityRow
{
    public Guid Id {get;set;}
    public DateTime EventDate {get;set;}
    public string Code {get;set;} = "";
    public string Operation {get;set;} = "";
    public string Result {get;set;} = "";
    public string Duration {get;set;} = "";
    public string Details {get;set;} = "";
}
public sealed class MyPayrollDto
{
    public bool Enabled { get; set; }
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public decimal Total { get; set; }
    public List<MyPayrollLineDto> Lines { get; set; } = [];
    public bool CanManageExpenses { get; set; }
    public List<PersonalExpenseDto> Expenses { get; set; } = [];
    public decimal ExpenseTotal { get; set; }
    public decimal? NetTotal { get; set; }
}

public sealed record PersonalExpenseDto(Guid Id, string Title, decimal AmountToman, DateOnly ExpenseDate);
public sealed record PersonalExpenseWriteDto(string Title, decimal AmountToman, DateOnly ExpenseDate);
public sealed class MyPayrollLineDto { public string Operation {get;set;}=""; public string Description {get;set;}=""; public int Count {get;set;} public decimal Rate {get;set;} public decimal Total {get;set;} }
public sealed class InboxDto
{
    public int Total {get;set;}
    public int Page {get;set;} = 1;
    public int PageSize {get;set;} = 20;
    public List<InboxMessageDto> Items {get;set;} = [];
}
public sealed class InboxMessageDto
{
    public bool IsMine {get;set;}
    public Guid Id {get;set;}
    public string Title {get;set;} = "";
    public string Body {get;set;} = "";
    public string SenderName {get;set;} = "";
    public DateTime CreatedAt {get;set;}
    public DateTime? ReadAt {get;set;}
}
public sealed class MessageRecipientDto { public Guid Id {get;set;} public string Name {get;set;} = ""; }
public sealed class UnreadDto { public int Count {get;set;} public Guid UserId {get;set;} public long? TotalIncoming {get;set;} }
public sealed class ConversationListDto { public List<ConversationDto> Items {get;set;}=[]; }
public sealed class ConversationDto
{
    public Guid? AvatarVersion {get;set;}
    public Guid Id {get;set;}
    public string Name {get;set;}="";
    public bool IsActive {get;set;}=true;
    public int UnreadCount {get;set;}
    public string? LastBody {get;set;}
    public DateTime? LastAt {get;set;}
}
public sealed class ChatHistoryDto
{
    public int Page {get;set;}=1;
    public int PageSize {get;set;}=50;
    public int Total {get;set;}
    public List<ChatMessageDto> Items {get;set;}=[];
}
public sealed class ChatMessageDto
{
    public Guid Id {get;set;}
    public string Title {get;set;}="";
    public string Body {get;set;}="";
    public DateTime CreatedAt {get;set;}
    public DateTime? ReadAt {get;set;}
    public bool IsMine {get;set;}
}
public sealed class ChatReadDto { public int Changed {get;set;} public DateTime ReadAt {get;set;} }
