namespace ERP.Frontend.Modules.Accounting;

/// <summary>Calendario contable en hora local de Ecuador (<c>America/Guayaquil</c>, UTC-5).</summary>
internal static class AccountingClock
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public static DateOnly EcuadorToday(TimeProvider time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), EcuadorTimeZone).DateTime);
}
