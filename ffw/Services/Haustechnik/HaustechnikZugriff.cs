namespace ffw.Services.Haustechnik;

/// <summary>
/// Die Haustechnik ist privat. Sie hängt deshalb nicht an einer Rechtegruppe der Feuerwehr-Website,
/// sondern nur an der einen E-Mail-Adresse aus Haustechnik:Benutzer.
/// </summary>
public static class HaustechnikZugriff
{
    public const string Policy = "Haustechnik";

    public static bool Erlaubt(string? benutzerName, string? konfiguriert)
        => !string.IsNullOrWhiteSpace(konfiguriert)
           && string.Equals(benutzerName, konfiguriert.Trim(), StringComparison.OrdinalIgnoreCase);
}
