namespace TORSEPAN.Domain.Production;

public static class PayrollEligibility
{
    public static bool IsWorkshopManager(string name) =>
        string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            is "آبتین ترسه" or "آپتین ترسه";
}
