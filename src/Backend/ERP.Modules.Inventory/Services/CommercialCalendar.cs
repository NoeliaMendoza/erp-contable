namespace ERP.Modules.Inventory.Services;

/// <summary>Fechas comerciales de Ecuador que mueven las ventas del comercio, con una sugerencia para cada una.</summary>
public static class CommercialCalendar
{
    public sealed record CommercialDate(string Name, DateOnly Date, string Tip);

    /// <summary>Fechas entre <paramref name="from"/> y <paramref name="from"/> + <paramref name="days"/>, en orden.</summary>
    public static IReadOnlyList<CommercialDate> Upcoming(DateOnly from, int days)
    {
        var until = from.AddDays(days);
        return Enumerable.Range(from.Year, until.Year - from.Year + 1)
            .SelectMany(DatesOf)
            .Where(d => d.Date >= from && d.Date <= until)
            .OrderBy(d => d.Date)
            .ToList();
    }

    public static IEnumerable<CommercialDate> DatesOf(int year)
    {
        var easter = EasterSunday(year);
        yield return new("Día de San Valentín", new DateOnly(year, 2, 14),
            "Arme combos de regalo con lo que tiene en exceso y anúncielos la semana anterior.");
        yield return new("Carnaval", easter.AddDays(-48),
            "Feriado largo: el cliente compra antes de viajar. Adelante las ofertas a la semana previa.");
        yield return new("Día de la Madre", NthWeekday(year, 5, DayOfWeek.Sunday, 2),
            "Una de las fechas de mayor venta del año: impulse lo que tiene parado con precio especial.");
        yield return new("Día del Padre", NthWeekday(year, 6, DayOfWeek.Sunday, 3),
            "Ofertas en herramientas, ferretería y artículos para el campo.");
        yield return new("Fiestas de cantonización de Santo Domingo", new DateOnly(year, 7, 3),
            "Más movimiento en el centro de la ciudad: buen momento para liquidar existencias.");
        yield return new("Black Friday", NthWeekday(year, 11, DayOfWeek.Thursday, 4).AddDays(1),
            "El cliente espera descuentos: use esta fecha para sacar lo que está quieto o por vencer.");
        yield return new("Navidad", new DateOnly(year, 12, 25),
            "Ofertas en la semana previa; después del 25 la venta cae.");
        yield return new("Fin de año", new DateOnly(year, 12, 31),
            "Liquide antes del inventario de cierre: lo que se vende ahora no se cuenta ni se deprecia.");
    }

    /// <summary>Domingo de Pascua (algoritmo gregoriano anónimo).</summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }

    private static DateOnly NthWeekday(int year, int month, DayOfWeek weekday, int n)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)weekday - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(offset + 7 * (n - 1));
    }
}
