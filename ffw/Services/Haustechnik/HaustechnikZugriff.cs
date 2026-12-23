using System.Security.Claims;
using ffw.Data;

namespace ffw.Services.Haustechnik;

/// <summary>
/// Die Haustechnik ist privat. Zugriff haben nur die Gruppe Haustechnik und die eine E-Mail-Adresse aus
/// Haustechnik:Benutzer (unabhängig von deren Gruppe), andere Admins der Feuerwehr-Website dagegen nicht.
/// Zu Hause geht es zusätzlich ohne Anmeldung, siehe <see cref="LokalerZugang"/>.
/// </summary>
public static class HaustechnikZugriff
{
    public const string Policy = Rechte.Haustechnik;

    public static bool Erlaubt(ClaimsPrincipal benutzer, string? konfiguriert)
        => benutzer.HasClaim(Rechte.ClaimTyp, Rechte.Haustechnik) || Erlaubt(benutzer.Identity?.Name, konfiguriert);

    public static bool Erlaubt(string? benutzerName, string? konfiguriert)
        => !string.IsNullOrWhiteSpace(konfiguriert)
           && string.Equals(benutzerName, konfiguriert.Trim(), StringComparison.OrdinalIgnoreCase);
}
