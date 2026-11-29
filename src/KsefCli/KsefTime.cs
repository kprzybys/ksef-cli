namespace KsefCli;

/// <summary>
/// Czas polski (<c>Europe/Warsaw</c>) używany przez KSeF — niezależnie od strefy maszyny (np. cron na serwerze w UTC).
/// Gdy w systemie brakuje strefy <c>Europe/Warsaw</c>, wraca do strefy lokalnej maszyny.
/// </summary>
public static class KsefTime
{
    public static TimeZoneInfo Poland { get; } =
        TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Warsaw", out TimeZoneInfo? warsaw) ? warsaw : TimeZoneInfo.Local;

    /// <summary>Bieżąca chwila w czasie polskim (ta sama chwila UTC, z przesunięciem dla Polski).</summary>
    public static DateTimeOffset Now() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Poland);

    /// <summary>Bieżący dzień (data bez godziny) w czasie polskim.</summary>
    public static DateTime Today() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Poland).Date;

    /// <summary>
    /// Interpretuje czas zegarowy bez strefy w podanej strefie (domyślnie <see cref="Poland"/>).
    /// Zgodne z <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/> — nie rzuca wyjątkiem przy zmianie czasu:
    /// dla godziny nieistniejącej (wiosenna zmiana czasu, np. 02:30 w ostatnią niedzielę marca) i podwójnej
    /// (jesienna zmiana czasu, np. 02:30 w ostatnią niedzielę października) stosuje przesunięcie czasu
    /// standardowego (zimowego, +01:00 w Polsce).
    /// </summary>
    public static DateTimeOffset ToDateTimeOffset(DateTime wallTime, TimeZoneInfo? zone = null)
    {
        TimeZoneInfo target = zone ?? Poland;
        // Unspecified jest konieczne: dla DateTimeKind.Local GetUtcOffset przeliczałoby najpierw ze strefy maszyny.
        DateTime unspecified = DateTime.SpecifyKind(wallTime, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, target.GetUtcOffset(unspecified));
    }
}
