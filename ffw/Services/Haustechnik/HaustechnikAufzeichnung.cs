using ffw.Data;

namespace ffw.Services.Haustechnik;

/// <summary>
/// Zeichnet alle 15 Sekunden die Werte von Wärmepumpe und PV-Anlage in der Datenbank auf (Tabelle HaustechnikMessungen), damit
/// sie sich später auswerten lassen. Liest nur und ändert nichts an den Geräten.
/// </summary>
public sealed class HaustechnikAufzeichnung(
    HaustechnikDienst haustechnik, IServiceScopeFactory scopes, ILogger<HaustechnikAufzeichnung> logger)
    : BackgroundService
{
    /// <summary>So oft wird gemessen. Noch kürzer belastet Wärmepumpe und Wechselrichter unnötig.</summary>
    public static readonly TimeSpan Abstand = TimeSpan.FromSeconds(15);

    // Der Wechselrichter meldet einen fehlenden 32-Bit-Wert als 0x7FFFFFFF. Echte Werte kommen nie auch nur in die Nähe.
    private const double Unplausibel = 1e8;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var takt = new PeriodicTimer(Abstand);
        do
        {
            try
            {
                await AufzeichnenAsync(DateTimeOffset.UtcNow, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Eine fehlende Messung darf weder die Aufzeichnung noch die ganze Website beenden.
                logger.LogError(ex, "Die Haustechnik-Werte konnten nicht aufgezeichnet werden.");
            }
        }
        while (await takt.WaitForNextTickAsync(ct));
    }

    /// <summary>Liest beide Geräte und speichert eine Messung. Ist nur eines erreichbar, werden dessen Werte gespeichert.</summary>
    public async Task AufzeichnenAsync(DateTimeOffset zeit, CancellationToken ct)
    {
        var waermepumpe = haustechnik.WaermepumpeAsync(ct);
        var pv = haustechnik.PvAsync(ct);
        await Task.WhenAll(waermepumpe, pv);
        if (Messung(zeit, [.. waermepumpe.Result.Werte, .. pv.Result.Werte]) is not { } messung)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.HaustechnikMessungen.Add(messung);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ordnet die gelesenen Werte über ihre Kennung zu. Null, wenn kein einziger Wert gelesen wurde.</summary>
    public static HaustechnikMessung? Messung(DateTimeOffset zeit, IReadOnlyList<Messwert> werte)
    {
        var gelesen = false;

        double? Zahl(string schluessel)
        {
            if (werte.FirstOrDefault(w => w.Register.Schluessel == schluessel)?.Zahl is not { } zahl
                || !double.IsFinite(zahl) || Math.Abs(zahl) >= Unplausibel)
            {
                return null;
            }

            gelesen = true;
            return zahl;
        }

        var messung = new HaustechnikMessung
        {
            Zeit = zeit,
            Betriebsart = (int?)Zahl("betriebsart"),
            Verdichter = (int?)Zahl("verdichter"),
            WaermepumpeLeistung = Zahl("wp-leistung"),
            Waermeleistung = Zahl("wp-thermisch"),
            Aussentemperatur = Zahl("aussen"),
            Speichertemperatur = Zahl("speicher"),
            Warmwassertemperatur = Zahl("warmwasser"),
            PvLeistung = Zahl("pv"),
            NetzLeistung = Zahl("netz"),
            BatterieLeistung = Zahl("batterie-leistung"),
            BatterieStand = Zahl("batterie"),
            Verbrauch = Zahl("verbrauch"),
            ZaehlerPv = Zahl("zaehler-pv"),
            ZaehlerBezug = Zahl("zaehler-bezug"),
            ZaehlerEinspeisung = Zahl("zaehler-einspeisung"),
            ZaehlerBatterieGeladen = Zahl("zaehler-batterie-geladen"),
            ZaehlerBatterieEntladen = Zahl("zaehler-batterie-entladen")
        };
        return gelesen ? messung : null;
    }
}
