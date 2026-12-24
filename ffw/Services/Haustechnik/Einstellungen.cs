namespace ffw.Services.Haustechnik;

/// <summary>Abschnitt "Haustechnik" der Konfiguration. Zugriff regelt <see cref="HaustechnikZugriff"/>.</summary>
public sealed class HaustechnikEinstellungen
{
    /// <summary>E-Mail des Benutzers, der die Seite zusätzlich zur Gruppe Haustechnik öffnen darf.</summary>
    public string? Benutzer { get; set; }

    /// <summary>
    /// Port, über den die Seite im Heimnetz ohne Anmeldung erreichbar ist (siehe <see cref="LokalerZugang"/>).
    /// Er darf weder im Router freigegeben noch vom Reverse Proxy weitergeleitet werden. Leer: kein solcher Zugang.
    /// </summary>
    public int? LokalerPort { get; set; }

    public GeraetEinstellungen Waermepumpe { get; set; } = new();
    public GeraetEinstellungen Pv { get; set; } = new();

    /// <summary>Register, das die Warmwasserladung anfordert (IDM Navigator 2.0: 1712).</summary>
    public ushort WarmwasserRegister { get; set; } = 1712;

    /// <summary>Nach so vielen Minuten nimmt die Anwendung die Anforderung wieder zurück.</summary>
    public int WarmwasserMaxMinuten { get; set; } = 60;

    /// <summary>Verzeichnis für den Zeitplan und den Merker einer offenen Warmwasser-Anforderung (leer: data/haustechnik neben der Anwendung).</summary>
    public string? Speicherpfad { get; set; }

    /// <summary>So oft wird während einer Ladung und in den geplanten Stunden die Temperatur geprüft.</summary>
    public int WarmwasserPruefSekunden { get; set; } = 30;

    public string Verzeichnis(IHostEnvironment umgebung)
        => string.IsNullOrWhiteSpace(Speicherpfad) ? Path.Combine(umgebung.ContentRootPath, "data", "haustechnik") : Speicherpfad;
}

public sealed class GeraetEinstellungen
{
    public string? Host { get; set; }
    public int Port { get; set; } = 502;
    public byte UnitId { get; set; } = 1;
    public List<RegisterEinstellung> Register { get; set; } = [];
}

public sealed class RegisterEinstellung
{
    public string Name { get; set; } = "";

    /// <summary>Kennung, unter der Grafik, Steuerung und Aufzeichnung den Wert finden (leer: nur in der Liste).</summary>
    public string? Schluessel { get; set; }

    /// <summary>Wert nicht in der Liste zeigen, nur für die Grafik, die Steuerung oder die Aufzeichnung.</summary>
    public bool NurGrafik { get; set; }

    public ushort Adresse { get; set; }

    /// <summary>float, int16, uint16, uint8, int32 oder uint32.</summary>
    public string Typ { get; set; } = "uint16";

    public string Einheit { get; set; } = "";
    public double Faktor { get; set; } = 1;

    /// <summary>Bei 32-Bit-Werten: kommt das niederwertige Wort zuerst? (IDM: ja)</summary>
    public bool NiederwertigZuerst { get; set; } = true;

    /// <summary>Mit Funktion 4 (Input Register) statt 3 (Holding Register) lesen.</summary>
    public bool Eingangsregister { get; set; }
}
