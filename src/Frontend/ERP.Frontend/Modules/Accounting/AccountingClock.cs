using System.Globalization;

namespace ERP.Frontend.Modules.Accounting;

/// <summary>Calendario y formato local de Ecuador (<c>America/Guayaquil</c>, UTC-5).</summary>
internal static class AccountingClock
{
    public static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");

    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public static DateOnly EcuadorToday(TimeProvider time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), EcuadorTimeZone).DateTime);

    public static (DateOnly From, DateOnly To) EcuadorCurrentMonth(TimeProvider time)
    {
        var today = EcuadorToday(time);
        return (new DateOnly(today.Year, today.Month, 1),
            new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)));
    }
}
