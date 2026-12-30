namespace KsefCli;

/// <summary>
/// Czas polski (<c>Europe/Warsaw</c>) używany przez KSeF — niezależnie od strefy maszyny (np. cron na serwerze w UTC).
/// Gdy w systemie nie ma bazy stref (pakiet tzdata — np. czyste obrazy Alpine i Ubuntu), działa na <see cref="BuiltIn"/>.
/// </summary>
public static class KsefTime
{
    public static TimeZoneInfo Poland { get; } =
        TimeZoneInfo.TryFindSystemTimeZoneById("Europe/Warsaw", out TimeZoneInfo? warsaw) ? warsaw : BuiltIn();

    /// <summary>
    /// Czas polski bez tzdata: UTC+1, latem UTC+2 od ostatniej niedzieli marca (2:00) do ostatniej niedzieli października
    /// (3:00) — dyrektywa 2000/84/WE. Reguły obowiązują od 1996 r., a KSeF nie ma starszych dat.
    /// </summary>
    public static TimeZoneInfo BuiltIn()
    {
        TimeZoneInfo.AdjustmentRule summerTime = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            LastSunday(hour: 2, month: 3),
            LastSunday(hour: 3, month: 10));
        return TimeZoneInfo.CreateCustomTimeZone("Europe/Warsaw", TimeSpan.FromHours(1), "Europe/Warsaw", "CET", "CEST", [summerTime]);

        static TimeZoneInfo.TransitionTime LastSunday(int hour, int month) =>
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, hour, 0, 0), month, week: 5, DayOfWeek.Sunday);
    }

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
