using System.Globalization;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Ein gelesener Wert. Zahl ist null, wenn das Gerät den Wert nicht geliefert hat.</summary>
public sealed record Messwert(string Name, string Wert, double? Zahl, RegisterEinstellung Register);

public sealed record Geraetestand(IReadOnlyList<Messwert> Werte, string? Fehler);

/// <summary>Was der Zeitplan wissen muss. Nicht lesbare Werte sind null.</summary>
public sealed record Warmwasserstand(double? Temperatur, double? Einschalttemperatur, bool Laedt);

/// <summary>Liest Wärmepumpe und PV-Anlage, steuert und überwacht die Warmwasserladung.</summary>
public sealed class HaustechnikDienst(
    IOptions<HaustechnikEinstellungen> optionen, IHostEnvironment umgebung, ILogger<HaustechnikDienst> logger)
    : IHostedService
{
    private static readonly TimeSpan Zeitlimit = TimeSpan.FromSeconds(5);
    private readonly HaustechnikEinstellungen _e = optionen.Value;

    // Die Geräte vertragen nur wenige gleichzeitige Verbindungen.
    private readonly SemaphoreSlim _sperre = new(1, 1);
    private readonly SemaphoreSlim _schalten = new(1, 1);
    private CancellationTokenSource? _ueberwachung;

    // Solange die Anforderung an der Wärmepumpe steht, liegt diese Datei im Datenverzeichnis. Nach einem Absturz oder einem
    // Neustart ohne erreichbare Wärmepumpe weiß die Anwendung dadurch, dass sie noch etwas zurücknehmen muss.
    private readonly string _merker = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-angefordert");
    private volatile bool _angefordert;

    // Betriebsart der Wärmepumpe (Register 1090): 0 aus, 1 heizen, 2 kühlen, 4 Warmwasser, 8 abtauen.
    public const int BetriebsartHeizen = 1;
    public const int BetriebsartWarmwasser = 4;
    private const int BetriebsartAbtauen = 8;

    /// <summary>Die zuletzt über die Seite oder vom Zeitplan gestartete Ladung, auch wenn sie schon fertig ist.</summary>
    public Warmwasserladung? Ladung { get; private set; }

    /// <summary>Wann die letzte Ladung geendet hat, auch wenn sie von Hand beendet wurde.</summary>
    public DateTimeOffset? ZuletztBeendet => _beendet?.Ende;

    private volatile Warmwasserladung? _beendet;

    public Task<Geraetestand> WaermepumpeAsync(CancellationToken ct) => LesenAsync(_e.Waermepumpe, ct);

    public Task<Geraetestand> PvAsync(CancellationToken ct) => LesenAsync(_e.Pv, ct);

    public async Task<Warmwasserstand> WarmwasserstandAsync(CancellationToken ct)
    {
        var werte = await WerteAsync(ct, "warmwasser", "ww-ein", "betriebsart");
        return new(werte["warmwasser"], werte["ww-ein"], werte["betriebsart"] == BetriebsartWarmwasser);
    }

    /// <summary>Startet die Ladung. Gibt einen Hinweis zurück, wenn sie nichts bewirken würde und deshalb nicht gestartet wurde.</summary>
    public async Task<string?> WarmwasserStartenAsync(CancellationToken ct)
    {
        await _schalten.WaitAsync(ct);
        try
        {
            if (Ladung is { Zustand: Ladezustand.Laeuft })
            {
                return "Die Warmwasserladung läuft bereits.";
            }

            var werte = await WerteAsync(ct, "warmwasser", "ww-ein", "ww-aus");
            if (werte["warmwasser"] is not { } temperatur || werte["ww-ein"] is not { } ein || werte["ww-aus"] is not { } aus)
            {
                return "Die Warmwasser-Temperaturen konnten nicht gelesen werden, deshalb wurde nichts gestartet. Bitte gleich noch einmal versuchen.";
            }

            if (WarmwasserRegeln.StartHindernis(temperatur, ein) is { } hindernis)
            {
                return hindernis;
            }

            _ueberwachung?.Cancel();
            _ueberwachung = new CancellationTokenSource();
            try
            {
                await AnfordernAsync(1, ct);
            }
            catch
            {
                // Vielleicht ging nur die Antwort verloren: sicherheitshalber zurücknehmen.
                Ladung = null;
                _ = ZuruecknehmenAsync(_ueberwachung.Token);
                throw;
            }

            var jetzt = DateTimeOffset.UtcNow;
            var dauer = TimeSpan.FromMinutes(Math.Clamp(_e.WarmwasserMaxMinuten, 1, 240));
            Ladung = new(Guid.NewGuid(), jetzt, jetzt + dauer, temperatur, temperatur, aus);
            _ = UeberwachenAsync(Ladung, _ueberwachung.Token);
            return null;
        }
        finally
        {
            _schalten.Release();
        }
    }

    public async Task WarmwasserStoppenAsync(CancellationToken ct)
    {
        await _schalten.WaitAsync(ct);
        try
        {
            await AnfordernAsync(0, ct);
            _ueberwachung?.Cancel();
            if (Ladung is { Zustand: Ladezustand.Laeuft } laufend)
            {
                _beendet = laufend with { Ende = DateTimeOffset.UtcNow };
            }

            Ladung = null;
        }
        finally
        {
            _schalten.Release();
        }
    }

    /// <summary>Schreibt Ein- und Ausschalttemperatur und prüft durch Zurücklesen, ob sie übernommen wurden.</summary>
    public async Task<bool> WarmwasserTemperaturenSetzenAsync(int ein, int aus, CancellationToken ct)
    {
        if (WarmwasserRegeln.EingabeFehler(ein, aus) is { } fehler)
        {
            throw new ArgumentException(fehler);
        }

        var alt = await WerteAsync(ct, "ww-ein", "ww-aus");

        // Reihenfolge so, dass die Einschalttemperatur nie über der Ausschalttemperatur liegt.
        (string Schluessel, int Wert)[] schritte = alt["ww-aus"] is { } altAus && ein >= altAus
            ? [("ww-aus", aus), ("ww-ein", ein)]
            : [("ww-ein", ein), ("ww-aus", aus)];
        foreach (var (schluessel, wert) in schritte)
        {
            // Unveränderte Werte nicht schreiben, der Speicher der Regelung verträgt nur begrenzt viele Schreibvorgänge.
            if (alt[schluessel] != wert)
            {
                var register = _e.Waermepumpe.Register.FirstOrDefault(r => r.Schluessel == schluessel)
                    ?? throw new IOException($"Register {schluessel} ist nicht konfiguriert.");
                await SchreibenAsync(register.Adresse, (ushort)wert, ct);
            }
        }

        var neu = await WerteAsync(ct, "ww-ein", "ww-aus");
        return neu["ww-ein"] == ein && neu["ww-aus"] == aus;
    }

    // Steht vom letzten Lauf noch eine Anforderung an (Absturz, Wärmepumpe war beim Beenden nicht erreichbar)? Dann zurücknehmen.
    public Task StartAsync(CancellationToken ct)
    {
        if (File.Exists(_merker) && !string.IsNullOrWhiteSpace(_e.Waermepumpe.Host))
        {
            logger.LogWarning("Eine Warmwasser-Anforderung vom letzten Lauf ist noch offen und wird zurückgenommen.");
            _angefordert = true;
            _ueberwachung = new CancellationTokenSource();
            _ = ZuruecknehmenAsync(_ueberwachung.Token);
        }

        return Task.CompletedTask;
    }

    // Bei einem Neustart (Deploy) ginge die Überwachung verloren, deshalb die Anforderung vorher zurücknehmen.
    public async Task StopAsync(CancellationToken ct)
    {
        if (!_angefordert)
        {
            return;
        }

        try
        {
            await WarmwasserStoppenAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            logger.LogError(ex, "Warmwasser-Anforderung konnte beim Beenden nicht zurückgenommen werden, das wird beim nächsten Start nachgeholt.");
        }
    }

    // Verfolgt die Temperatur, bis das Ziel erreicht ist, die Wärmepumpe von selbst aufhört oder die Höchstdauer abläuft.
    private async Task UeberwachenAsync(Warmwasserladung ladung, CancellationToken abbruch)
    {
        try
        {
            var pausen = 0;
            while (ladung.Zustand == Ladezustand.Laeuft)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_e.WarmwasserPruefSekunden, 1, 300)), abbruch);
                var werte = await WerteAsync(abbruch, "warmwasser", "ww-aus", "betriebsart");
                var jetzt = DateTimeOffset.UtcNow;

                ladung = ladung with
                {
                    Temperatur = werte["warmwasser"] ?? ladung.Temperatur,
                    Ziel = werte["ww-aus"] ?? ladung.Ziel
                };

                if (werte["betriebsart"] is { } art)
                {
                    if (art == BetriebsartWarmwasser)
                    {
                        pausen = 0;
                        ladung = ladung with { LaedtSeit = ladung.LaedtSeit ?? jetzt };
                    }
                    else if (ladung.LaedtSeit is not null && art != BetriebsartAbtauen)
                    {
                        // Die Regelung misst mit eigenem Fühler und kann etwas vor der angezeigten Zieltemperatur aufhören.
                        pausen++;
                    }
                }

                if (ladung.Fehlend <= 0 || pausen >= 2)
                {
                    ladung = ladung with { Zustand = Ladezustand.Fertig, Ende = jetzt };
                }
                else if (jetzt >= ladung.Bis)
                {
                    ladung = ladung with { Zustand = Ladezustand.Zeitlimit, Ende = jetzt };
                }

                abbruch.ThrowIfCancellationRequested();
                if (ladung.Ende is not null)
                {
                    _beendet = ladung;
                }

                Ladung = ladung;
            }

            await ZuruecknehmenAsync(abbruch);
        }
        catch (OperationCanceledException)
        {
            // Neu gestartet oder von Hand gestoppt.
        }
    }

    private async Task ZuruecknehmenAsync(CancellationToken abbruch)
    {
        while (!abbruch.IsCancellationRequested)
        {
            try
            {
                await AnfordernAsync(0, abbruch);
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                if (abbruch.IsCancellationRequested)
                {
                    return;
                }

                logger.LogError(ex, "Warmwasser-Anforderung konnte nicht zurückgenommen werden, neuer Versuch in 1 Minute.");
                await Task.Delay(TimeSpan.FromMinutes(1), abbruch).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>Liest einzelne Werte der Wärmepumpe. Nicht lesbare Werte sind null.</summary>
    private async Task<Dictionary<string, double?>> WerteAsync(CancellationToken ct, params string[] schluessel)
    {
        var stand = await LesenAsync(new GeraetEinstellungen
        {
            Host = _e.Waermepumpe.Host,
            Port = _e.Waermepumpe.Port,
            UnitId = _e.Waermepumpe.UnitId,
            Register = _e.Waermepumpe.Register.Where(r => schluessel.Contains(r.Schluessel)).ToList()
        }, ct);

        return schluessel.ToDictionary(s => s, s => stand.Werte.FirstOrDefault(w => w.Register.Schluessel == s)?.Zahl is { } zahl
            && double.IsFinite(zahl) ? zahl : (double?)null);
    }

    // Der Merker wird vor dem Anfordern gesetzt und erst nach der bestätigten Rücknahme gelöscht, beides unter derselben
    // Sperre wie der Schreibzugriff. So passt er auch dann, wenn Rücknahme und neuer Start zusammentreffen.
    private Task AnfordernAsync(ushort wert, CancellationToken ct) => wert == 0
        ? SchreibenAsync(_e.WarmwasserRegister, wert, ct, nachher: () => MerkerSetzen(false))
        : SchreibenAsync(_e.WarmwasserRegister, wert, ct, vorher: () => MerkerSetzen(true));

    private void MerkerSetzen(bool angefordert)
    {
        _angefordert = angefordert;
        try
        {
            if (angefordert)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_merker)!);
                File.WriteAllText(_merker, "");
            }
            else if (File.Exists(_merker))
            {
                File.Delete(_merker);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Die Steuerung funktioniert auch ohne die Datei, nur die Rücknahme nach einem Absturz nicht.
            logger.LogError(ex, "Der Merker für die Warmwasser-Anforderung konnte nicht geschrieben werden.");
        }
    }

    private async Task SchreibenAsync(
        ushort adresse, ushort wert, CancellationToken ct, Action? vorher = null, Action? nachher = null)
    {
        var geraet = _e.Waermepumpe;
        if (string.IsNullOrWhiteSpace(geraet.Host))
        {
            throw new IOException("Für die Wärmepumpe ist keine Adresse konfiguriert.");
        }

        using var zeit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        zeit.CancelAfter(Zeitlimit);
        await _sperre.WaitAsync(zeit.Token);
        try
        {
            vorher?.Invoke();
            using var client = await ModbusTcpClient.VerbindenAsync(geraet.Host, geraet.Port, geraet.UnitId, zeit.Token);
            await client.SchreibenAsync(adresse, wert, zeit.Token);
            nachher?.Invoke();
            logger.LogInformation("Register {Register} der Wärmepumpe auf {Wert} gesetzt.", adresse, wert);
        }
        finally
        {
            _sperre.Release();
        }
    }

    private async Task<Geraetestand> LesenAsync(GeraetEinstellungen geraet, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(geraet.Host) || geraet.Register.Count == 0)
        {
            return new([], "Noch nicht eingerichtet (Adresse oder Register fehlen).");
        }

        var werte = new List<Messwert>();
        using var zeit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        zeit.CancelAfter(Zeitlimit);
        try
        {
            await _sperre.WaitAsync(zeit.Token);
            try
            {
                using var client = await ModbusTcpClient.VerbindenAsync(geraet.Host, geraet.Port, geraet.UnitId, zeit.Token);
                foreach (var register in geraet.Register)
                {
                    try
                    {
                        var roh = await client.LesenAsync(register.Adresse, Laenge(register), register.Eingangsregister, zeit.Token);
                        werte.Add(new(register.Name, Formatieren(register, roh), Umrechnen(register, roh), register));
                    }
                    catch (ModbusFehler ex)
                    {
                        logger.LogWarning("{Meldung}", ex.Message);
                        werte.Add(new(register.Name, "nicht verfügbar", null, register));
                    }
                }
            }
            finally
            {
                _sperre.Release();
            }

            return new(werte, null);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Gerät {Host} konnte nicht gelesen werden.", geraet.Host);
            return new(werte, "Gerät nicht erreichbar.");
        }
    }

    private static ushort Laenge(RegisterEinstellung register)
        => register.Typ.ToLowerInvariant() is "float" or "int32" or "uint32" ? (ushort)2 : (ushort)1;

    public static double Umrechnen(RegisterEinstellung register, ushort[] roh)
    {
        uint Lang() => register.NiederwertigZuerst
            ? (uint)(roh[1] << 16 | roh[0])
            : (uint)(roh[0] << 16 | roh[1]);

        double wert = register.Typ.ToLowerInvariant() switch
        {
            "float" => BitConverter.UInt32BitsToSingle(Lang()),
            "int32" => unchecked((int)Lang()),
            "uint32" => Lang(),
            "int16" => unchecked((short)roh[0]),
            "uint8" => roh[0] & 0xFF,
            _ => roh[0]
        };

        return wert * register.Faktor;
    }

    public static string Formatieren(RegisterEinstellung register, ushort[] roh)
    {
        var text = Umrechnen(register, roh).ToString("0.##", CultureInfo.GetCultureInfo("de-DE"));
        return string.IsNullOrEmpty(register.Einheit) ? text : $"{text} {register.Einheit}";
    }
}
