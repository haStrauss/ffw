namespace ffw.Data;

/// <summary>
/// Warmwasser-Zeitplan eines Benutzers mit eigenen Temperaturen und eigener Farbe. Das Profil ohne Benutzer gehört dem
/// "Haus", also allen, die die Haustechnik im Heimnetz ohne Anmeldung öffnen.
/// </summary>
public class WarmwasserProfil
{
    public const string HausName = "Haus", HausFarbe = "gruen";

    public int Id { get; set; }

    /// <summary>Null beim Haus. Wird der Benutzer gelöscht, verschwindet auch sein Profil.</summary>
    public string? BenutzerId { get; set; }

    /// <summary>Name, unter dem die anderen den Zeitplan sehen (nicht die E-Mail-Adresse).</summary>
    public string Name { get; set; } = "";

    /// <summary>Kennung der Farbe. Jede ist nur einmal vergeben, damit die Zeitpläne unterscheidbar bleiben.</summary>
    public string Farbe { get; set; } = "";

    /// <summary>168 Zeichen, siehe <see cref="ffw.Services.Haustechnik.Warmwasserplan"/>.</summary>
    public string Plan { get; set; } = "";

    /// <summary>Einschalttemperatur in °C. Null beim Haus, für das die Einstellung der Wärmepumpe selbst gilt.</summary>
    public int? LaedtAb { get; set; }

    /// <summary>Ausschalttemperatur in °C. Null beim Haus, für das die Einstellung der Wärmepumpe selbst gilt.</summary>
    public int? LaedtBis { get; set; }
}
