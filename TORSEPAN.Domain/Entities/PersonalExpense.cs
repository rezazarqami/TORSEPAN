namespace TORSEPAN.Domain.Entities;

public sealed class PersonalExpense
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Title { get; private set; } = "";
    public decimal AmountToman { get; private set; }
    public DateOnly ExpenseDate { get; private set; }

    private PersonalExpense() { }

    public PersonalExpense(Guid id, Guid userId, string title, decimal amountToman, DateOnly expenseDate)
    {
        Id = id;
        UserId = userId;
        Title = title;
        AmountToman = amountToman;
        ExpenseDate = expenseDate;
    }
}
