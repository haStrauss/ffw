namespace ffw.Services.Haustechnik;

/// <summary>
/// Wochenplan für das Warmwasser: 7 Tage (Montag zuerst) mit je 24 Stunden in deutscher Ortszeit. Unveränderlich.
/// </summary>
public sealed class Warmwasserplan
{
    public const int Tage = 7, Stunden = 24, Felder = Tage * Stunden;

    public static readonly Warmwasserplan Leer = new(new string('0', Felder));

    // Der Container läuft in UTC, geplant wird aber nach der Uhr an der Wand.
    private static readonly TimeZoneInfo Zeitzone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private readonly string _felder;

    private Warmwasserplan(string felder) => _felder = felder;

    /// <summary>Liest einen Plan aus 168 Zeichen (1 = geplant, 0 = nicht), Montag 0 Uhr zuerst. Null, wenn der Text nicht passt.</summary>
    public static Warmwasserplan? Lesen(string? text)
        => text?.Length == Felder && text.All(z => z is '0' or '1') ? new(text) : null;

    /// <summary>Alle Stunden, die in mindestens einem der Zeitpläne vorkommen.</summary>
    public static Warmwasserplan Vereinigt(IEnumerable<Warmwasserplan> plaene)
        => plaene.Aggregate(Leer, (a, b) => new(string.Concat(a._felder.Zip(b._felder, (x, y) => x == '1' || y == '1' ? '1' : '0'))));

    public static DateTime Ortszeit(DateTimeOffset zeit) => TimeZoneInfo.ConvertTime(zeit, Zeitzone).DateTime;

    /// <summary>0 Uhr deutscher Zeit an diesem Tag, in UTC.</summary>
    public static DateTimeOffset Tagesbeginn(DateOnly tag) => new(TimeZoneInfo.ConvertTimeToUtc(tag.ToDateTime(TimeOnly.MinValue), Zeitzone));

    /// <summary>Wochentag von 0 (Montag) bis 6 (Sonntag).</summary>
    public static int Tag(DateTime ortszeit) => ((int)ortszeit.DayOfWeek + 6) % Tage;

    public bool IstLeer => !_felder.Contains('1');

    public bool Geplant(DateTime ortszeit) => _felder[Tag(ortszeit) * Stunden + ortszeit.Hour] == '1';

    /// <summary>Volle Stunde, zu der das nächste Zeitfenster beginnt oder das laufende endet. Null, wenn sich nie etwas ändert.</summary>
    public DateTime? NaechsterWechsel(DateTime ortszeit)
    {
        var stunde = ortszeit.Date.AddHours(ortszeit.Hour);
        for (var i = 1; i < Felder; i++)
        {
            if (Geplant(stunde.AddHours(i)) != Geplant(ortszeit))
            {
                return stunde.AddHours(i);
            }
        }

        return null;
    }

    /// <summary>Die 168 Zeichen, die <see cref="Lesen"/> versteht.</summary>
    public override string ToString() => _felder;
}
