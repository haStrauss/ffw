using ffw.Data;

namespace ffw.Services.Haustechnik;

/// <summary>Zeitplan des Hauses oder eines Benutzers.</summary>
/// <param name="BenutzerId">Null beim Haus.</param>
/// <param name="Temperaturen">Null beim Haus, für das die Einstellung der Wärmepumpe selbst gilt.</param>
/// <param name="Aktiv">False, solange der Benutzer gesperrt ist oder keinen Zugriff auf die Haustechnik mehr hat.</param>
public sealed record Zeitplanprofil(
    string? BenutzerId, string Name, string Farbe, Warmwasserplan Plan, Ladetemperaturen? Temperaturen, bool Aktiv = true)
{
    public const int MaxName = 30;

    public static Zeitplanprofil Haus(Warmwasserplan plan)
        => new(null, WarmwasserProfil.HausName, WarmwasserProfil.HausFarbe, plan, null);

    /// <summary>Gibt zurück, was an den Angaben eines Benutzers nicht passt, oder null.</summary>
    public string? Fehler(IEnumerable<Zeitplanprofil> andere)
        => Name.Length is 0 or > MaxName || Name.Any(char.IsControl) ? $"Der Name muss 1 bis {MaxName} Zeichen lang sein."
            : andere.Any(a => string.Equals(a.Name, Name, StringComparison.OrdinalIgnoreCase)) ? $"Den Namen {Name} gibt es schon."
            : Planfarbe.Waehlbar.All(f => f.Kennung != Farbe) ? "Bitte eine Farbe aussuchen."
            : andere.Any(a => a.Farbe == Farbe) ? "Diese Farbe hat schon jemand anderes."
            : Temperaturen is null ? "Bitte beide Temperaturen angeben."
            : WarmwasserRegeln.EingabeFehler(Temperaturen.Ab, Temperaturen.Bis);

    /// <summary>
    /// Welche Temperaturen für mehrere Zeitpläne zugleich gelten: jeweils die höchste. So bekommt jeder mindestens das, was
    /// er eingestellt hat, und der Abstand zwischen Ein- und Ausschalttemperatur bleibt groß genug. Null ohne Zeitplan.
    /// </summary>
    public static Ladetemperaturen? Hoechste(IEnumerable<Zeitplanprofil> profile, Ladetemperaturen haus)
    {
        var alle = profile.Select(p => p.Temperaturen ?? haus).ToList();
        if (alle.Count == 0)
        {
            return null;
        }

        var hoechste = new Ladetemperaturen(alle.Max(t => t.Ab), alle.Max(t => t.Bis));
        if (hoechste == haus)
        {
            return haus;
        }

        // Am Gerät lassen sich für das Haus auch Werte außerhalb unserer Grenzen einstellen, gemischt werden sie nicht übernommen.
        var bis = Math.Min(hoechste.Bis, WarmwasserRegeln.AusMax);
        return new(Math.Min(hoechste.Ab, bis - WarmwasserRegeln.Abstand), bis);
    }
}
