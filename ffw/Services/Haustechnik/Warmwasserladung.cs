using System.Globalization;

namespace ffw.Services.Haustechnik;

public enum Ladezustand
{
    Laeuft,
    Fertig,

    /// <summary>Die Anforderung wurde nach der Höchstdauer zurückgenommen, bevor die Zieltemperatur erreicht war.</summary>
    Zeitlimit
}

/// <summary>Eine über die Seite gestartete Warmwasserladung. Unveränderlich, jede Prüfung erzeugt einen neuen Stand.</summary>
public sealed record Warmwasserladung(
    Guid Id, DateTimeOffset Start, DateTimeOffset Bis, double StartTemperatur, double Temperatur, double Ziel)
{
    public Ladezustand Zustand { get; init; } = Ladezustand.Laeuft;

    /// <summary>Seit wann die Wärmepumpe wirklich Warmwasser macht (null: sie hat noch nicht begonnen).</summary>
    public DateTimeOffset? LaedtSeit { get; init; }

    public DateTimeOffset? Ende { get; init; }

    public double Fehlend => Math.Max(0, Ziel - Temperatur);

    /// <summary>Fortschritt von 0 bis 1.</summary>
    public double Anteil => Ziel <= StartTemperatur ? 1 : Math.Clamp((Temperatur - StartTemperatur) / (Ziel - StartTemperatur), 0, 1);

    /// <summary>Geschätzte Restdauer aus dem bisherigen Anstieg, erst ab 1 °C Anstieg brauchbar.</summary>
    public TimeSpan? Restdauer(DateTimeOffset jetzt)
    {
        var anstieg = Temperatur - StartTemperatur;
        return anstieg < 1 ? null : (jetzt - (LaedtSeit ?? Start)) * (Fehlend / anstieg);
    }
}

/// <summary>Einschalttemperatur ("Lädt ab") und Ausschalttemperatur ("Lädt bis") in °C.</summary>
public sealed record Ladetemperaturen(int Ab, int Bis);

/// <summary>Regeln für die Warmwasser-Temperaturen (Register 1033 und 1034 der IDM).</summary>
public static class WarmwasserRegeln
{
    // Festgelegt sind EinMin, AusMax und Abstand, die beiden anderen Grenzen ergeben sich daraus.
    public const int EinMin = 30, AusMax = 48, Abstand = 2;
    public const int EinMax = AusMax - Abstand, AusMin = EinMin + Abstand;

    /// <summary>Der Zeitplan lädt, wenn das Warmwasser so viele Grad unter der Einschalttemperatur liegt ...</summary>
    public const double PlanDifferenz = 0.5;

    /// <summary>... und zwar so lange am Stück.</summary>
    public static readonly TimeSpan PlanDauer = TimeSpan.FromMinutes(10);

    /// <summary>
    /// So lange startet der Zeitplan nach dem Ende einer Ladung keine neue. Das verhindert ständiges Ein- und Ausschalten,
    /// wenn die Wärmepumpe aufhört, bevor es am Fühler warm genug ist, oder wenn jemand die Ladung von Hand beendet hat.
    /// </summary>
    public static readonly TimeSpan PlanPause = TimeSpan.FromMinutes(60);

    public static bool ZuKalt(double temperatur, double einschalt) => temperatur <= einschalt - PlanDifferenz;

    /// <summary>Gibt den Grund zurück, warum die Wärmepumpe nicht laden würde, oder null.</summary>
    public static string? StartHindernis(double temperatur, double einschalt)
        => temperatur < einschalt
            ? null
            : string.Create(CultureInfo.GetCultureInfo("de-DE"),
                $"Das Warmwasser hat {temperatur:0.0} °C und liegt damit nicht unter der Einschalttemperatur von {einschalt:0} °C. "
                + $"Die Wärmepumpe würde nicht laden, deshalb wurde nichts gestartet. "
                + $"Wenn du trotzdem laden willst, stelle die Einschalttemperatur höher ein.");

    /// <summary>Gibt den Fehler in den gewünschten Temperaturen zurück, oder null.</summary>
    public static string? EingabeFehler(int ein, int aus)
        => ein is < EinMin or > EinMax ? $"Die Einschalttemperatur muss zwischen {EinMin} und {EinMax} °C liegen."
            : aus is < AusMin or > AusMax ? $"Die Ausschalttemperatur muss zwischen {AusMin} und {AusMax} °C liegen."
            : aus - ein < Abstand ? $"Die Ausschalttemperatur muss mindestens {Abstand} °C über der Einschalttemperatur liegen."
            : null;
}
