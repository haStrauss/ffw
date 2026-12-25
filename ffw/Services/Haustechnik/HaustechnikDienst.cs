using System.Globalization;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Ein gelesener Wert. Zahl ist null, wenn das Gerät den Wert nicht geliefert hat.</summary>
public sealed record Messwert(string Name, string Wert, double? Zahl, RegisterEinstellung Register);

public sealed record Geraetestand(IReadOnlyList<Messwert> Werte, string? Fehler);

/// <summary>Was der Zeitplan wissen muss. Nicht lesbare Werte sind null.</summary>
/// <param name="Haus">Die Temperaturen des Hauses, auch wenn an der Wärmepumpe gerade die eines anderen Zeitplans stehen.</param>
public sealed record Warmwasserstand(double? Temperatur, Ladetemperaturen? Haus, bool Laedt);

/// <summary>Liest Wärmepumpe und PV-Anlage, steuert und überwacht die Warmwasserladung.</summary>
public sealed class HaustechnikDienst(
    IOptions<HaustechnikEinstellungen> optionen, IHostEnvironment umgebung, ILogger<HaustechnikDienst> logger)
    : IHostedService
{
    private const string NichtVerfuegbar = "nicht verfügbar";
    private static readonly TimeSpan Zeitlimit = TimeSpan.FromSeconds(5);
    private readonly HaustechnikEinstellungen _e = optionen.Value;

    // Die Geräte vertragen nur wenige gleichzeitige Verbindungen. Jedes hat seine eigene Sperre, damit ein nicht erreichbarer
    // Wechselrichter die Steuerung der Wärmepumpe nicht aufhält.
    private readonly SemaphoreSlim _sperre = new(1, 1);
    private readonly SemaphoreSlim _sperrePv = new(1, 1);
    private readonly SemaphoreSlim _schalten = new(1, 1);
    private CancellationTokenSource? _ueberwachung;

    // Solange die Anforderung an der Wärmepumpe steht, liegt diese Datei im Datenverzeichnis. Nach einem Absturz oder einem
    // Neustart ohne erreichbare Wärmepumpe weiß die Anwendung dadurch, dass sie noch etwas zurücknehmen muss.
    private readonly string _merker = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-angefordert");
    private volatile bool _angefordert;

    // Die Wärmepumpe kennt nur ein Temperaturpaar, normalerweise das des Hauses. Stehen dort für eine Ladung andere Werte,
    // liegen die des Hauses so lange hier und in dieser Datei, damit sie auch nach einem Absturz wiederhergestellt werden.
    private readonly string _grundwerteDatei = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-grundwerte");
    private volatile Ladetemperaturen? _grundwerte;

    // Die Überwachung und das Anheben ändern beide den Stand der laufenden Ladung.
    private readonly Lock _stand = new();

    // Betriebsart der Wärmepumpe (Register 1090): 0 aus, 1 heizen, 2 kühlen, 4 Warmwasser, 8 abtauen.
    public const int BetriebsartHeizen = 1;
    public const int BetriebsartKuehlen = 2;
    public const int BetriebsartWarmwasser = 4;
    public const int BetriebsartAbtauen = 8;

    /// <summary>Die zuletzt über die Seite oder vom Zeitplan gestartete Ladung, auch wenn sie schon fertig ist.</summary>
    public Warmwasserladung? Ladung { get; private set; }

    /// <summary>Wann die letzte Ladung geendet hat, auch wenn sie von Hand beendet wurde.</summary>
    public DateTimeOffset? ZuletztBeendet => _beendet?.Ende;

    private volatile Warmwasserladung? _beendet;

    /// <summary>Die Temperaturen des Hauses, solange an der Wärmepumpe für eine Ladung andere stehen (sonst null).</summary>
    public Ladetemperaturen? Grundwerte => _grundwerte;

    private TimeSpan Hoechstdauer => TimeSpan.FromMinutes(Math.Clamp(_e.WarmwasserMaxMinuten, 1, 240));

    public Task<Geraetestand> WaermepumpeAsync(CancellationToken ct) => LesenAsync(_e.Waermepumpe, ct);

    public Task<Geraetestand> PvAsync(CancellationToken ct) => LesenAsync(_e.Pv, ct);

    public async Task<Warmwasserstand> WarmwasserstandAsync(CancellationToken ct)
    {
        var werte = await WerteAsync(ct, "warmwasser", "ww-ein", "ww-aus", "betriebsart");
        return new(werte["warmwasser"], _grundwerte ?? TemperaturenAus(werte), werte["betriebsart"] == BetriebsartWarmwasser);
    }

    /// <summary>Startet die Ladung. Gibt einen Hinweis zurück, wenn sie nichts bewirken würde und deshalb nicht gestartet wurde.</summary>
    /// <param name="wunsch">Temperaturen nur für diese Ladung, danach gelten wieder die des Hauses (null: gleich die des Hauses).</param>
    public async Task<string?> WarmwasserStartenAsync(CancellationToken ct, Ladetemperaturen? wunsch = null)
    {
        Pruefen(wunsch);
        await _schalten.WaitAsync(ct);
        try
        {
            if (Ladung is { Zustand: Ladezustand.Laeuft })
            {
                return "Die Warmwasserladung läuft bereits.";
            }

            var werte = await WerteAsync(ct, "warmwasser", "ww-ein", "ww-aus");
            if (werte["warmwasser"] is not { } temperatur || TemperaturenAus(werte) is not { } eingestellt)
            {
                return "Die Warmwasser-Temperaturen konnten nicht gelesen werden, deshalb wurde nichts gestartet. Bitte gleich noch einmal versuchen.";
            }

            var haus = _grundwerte ?? eingestellt;
            var ziel = wunsch ?? haus;
            if (WarmwasserRegeln.StartHindernis(temperatur, ziel.Ab) is { } hindernis)
            {
                return hindernis;
            }

            _ueberwachung?.Cancel();
            _ueberwachung = new CancellationTokenSource();
            try
            {
                await TemperaturenAnwendenAsync(ziel, haus, ct);
                await AnfordernAsync(1, ct);
            }
            catch
            {
                // Vielleicht ging nur die Antwort verloren: sicherheitshalber zurücknehmen.
                Ladung = null;
                _ = AufraeumenAsync(_ueberwachung.Token);
                throw;
            }

            var jetzt = DateTimeOffset.UtcNow;
            Ladung = new(Guid.NewGuid(), jetzt, jetzt + Hoechstdauer, temperatur, temperatur, ziel.Bis);
            _ = UeberwachenAsync(_ueberwachung.Token);
            return null;
        }
        finally
        {
            _schalten.Release();
        }
    }

    /// <summary>Lädt bei einer laufenden Ladung gleich bis zu einer höheren Temperatur weiter, die Höchstdauer beginnt dabei neu.</summary>
    public async Task LadungAnhebenAsync(Ladetemperaturen wunsch, CancellationToken ct)
    {
        if (wunsch != _grundwerte)
        {
            Pruefen(wunsch);
        }

        await _schalten.WaitAsync(ct);
        try
        {
            if (Ladung is not { Zustand: Ladezustand.Laeuft } laufend || wunsch.Bis <= laufend.Ziel)
            {
                return;
            }

            var eingestellt = TemperaturenAus(await WerteAsync(ct, "ww-ein", "ww-aus"))
                ?? throw new IOException("Die Warmwasser-Temperaturen konnten nicht gelesen werden.");

            // Die Einschalttemperatur während der Ladung nie senken, sonst könnte die Wärmepumpe die Anforderung fallen lassen.
            var ziel = wunsch with { Ab = Math.Min(Math.Max(wunsch.Ab, eingestellt.Ab), wunsch.Bis - WarmwasserRegeln.Abstand) };
            await TemperaturenAnwendenAsync(ziel, _grundwerte ?? eingestellt, ct);
            lock (_stand)
            {
                if (Ladung is { Zustand: Ladezustand.Laeuft } aktuell)
                {
                    Ladung = aktuell with { Ziel = ziel.Bis, Bis = DateTimeOffset.UtcNow + Hoechstdauer };
                }
            }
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
            lock (_stand)
            {
                if (Ladung is { Zustand: Ladezustand.Laeuft } laufend)
                {
                    _beendet = laufend with { Ende = DateTimeOffset.UtcNow };
                }

                Ladung = null;
            }

            try
            {
                await GrundwerteWiederherstellenAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                // Die Ladung ist beendet, nur die Temperaturen fehlen noch: im Hintergrund weiter versuchen.
                logger.LogError(ex, "Die Warmwasser-Temperaturen des Hauses konnten nicht gleich wiederhergestellt werden.");
                _ueberwachung = new CancellationTokenSource();
                _ = AufraeumenAsync(_ueberwachung.Token);
            }
        }
        finally
        {
            _schalten.Release();
        }
    }

    /// <summary>
    /// Stellt die Temperaturen des Hauses ein und prüft durch Zurücklesen, ob sie übernommen wurden. Stehen an der
    /// Wärmepumpe gerade die Werte eines anderen Zeitplans, gelten die neuen nach dessen Ladung.
    /// </summary>
    public async Task<bool> WarmwasserTemperaturenSetzenAsync(int ein, int aus, CancellationToken ct)
    {
        var neu = new Ladetemperaturen(ein, aus);
        Pruefen(neu);
        await _schalten.WaitAsync(ct);
        try
        {
            if (_grundwerte is not null)
            {
                GrundwerteMerken(neu);
                return true;
            }

            return await TemperaturenSchreibenAsync(neu, ct);
        }
        finally
        {
            _schalten.Release();
        }
    }

    private static void Pruefen(Ladetemperaturen? temperaturen)
    {
        if (temperaturen is not null && WarmwasserRegeln.EingabeFehler(temperaturen.Ab, temperaturen.Bis) is { } fehler)
        {
            throw new ArgumentException(fehler);
        }
    }

    private static Ladetemperaturen? TemperaturenAus(Dictionary<string, double?> werte)
        => werte["ww-ein"] is { } ein && werte["ww-aus"] is { } aus ? new((int)Math.Round(ein), (int)Math.Round(aus)) : null;

    /// <summary>Schreibt die Temperaturen für eine Ladung. Weichen sie von denen des Hauses ab, werden diese vorher gemerkt.</summary>
    private async Task TemperaturenAnwendenAsync(Ladetemperaturen ziel, Ladetemperaturen haus, CancellationToken ct)
    {
        if (ziel == haus && _grundwerte is null)
        {
            return;
        }

        if (ziel != haus)
        {
            GrundwerteMerken(haus);
        }

        if (!await TemperaturenSchreibenAsync(ziel, ct))
        {
            throw new IOException("Die Wärmepumpe hat die Warmwasser-Temperaturen nicht übernommen.");
        }

        if (ziel == haus)
        {
            GrundwerteMerken(null);
        }
    }

    private Task GrundwerteWiederherstellenAsync(CancellationToken ct)
        => _grundwerte is { } haus ? TemperaturenAnwendenAsync(haus, haus, ct) : Task.CompletedTask;

    /// <summary>Schreibt Ein- und Ausschalttemperatur und prüft durch Zurücklesen, ob sie übernommen wurden.</summary>
    private async Task<bool> TemperaturenSchreibenAsync(Ladetemperaturen neu, CancellationToken ct)
    {
        var alt = await WerteAsync(ct, "ww-ein", "ww-aus");

        // Reihenfolge so, dass die Einschalttemperatur nie über der Ausschalttemperatur liegt.
        (string Schluessel, int Wert)[] schritte = alt["ww-aus"] is { } altAus && neu.Ab >= altAus
            ? [("ww-aus", neu.Bis), ("ww-ein", neu.Ab)]
            : [("ww-ein", neu.Ab), ("ww-aus", neu.Bis)];
        var geschrieben = false;
        foreach (var (schluessel, wert) in schritte)
        {
            // Unveränderte Werte nicht schreiben, der Speicher der Regelung verträgt nur begrenzt viele Schreibvorgänge.
            if (alt[schluessel] != wert)
            {
                var register = _e.Waermepumpe.Register.FirstOrDefault(r => r.Schluessel == schluessel)
                    ?? throw new IOException($"Register {schluessel} ist nicht konfiguriert.");
                await SchreibenAsync(register.Adresse, (ushort)wert, ct);
                geschrieben = true;
            }
        }

        return !geschrieben || TemperaturenAus(await WerteAsync(ct, "ww-ein", "ww-aus")) == neu;
    }

    // Steht vom letzten Lauf noch etwas an der Wärmepumpe (Absturz, sie war beim Beenden nicht erreichbar)? Dann aufräumen.
    public Task StartAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_e.Waermepumpe.Host))
        {
            return Task.CompletedTask;
        }

        _angefordert = File.Exists(_merker);
        _grundwerte = GrundwerteLaden();
        if (_angefordert || _grundwerte is not null)
        {
            logger.LogWarning("Eine Warmwasserladung vom letzten Lauf ist noch offen und wird zurückgenommen.");
            _ueberwachung = new CancellationTokenSource();
            _ = AufraeumenAsync(_ueberwachung.Token);
        }

        return Task.CompletedTask;
    }

    // Bei einem Neustart (Deploy) ginge die Überwachung verloren, deshalb die Anforderung vorher zurücknehmen.
    public async Task StopAsync(CancellationToken ct)
    {
        if (!_angefordert && _grundwerte is null)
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
    private async Task UeberwachenAsync(CancellationToken abbruch)
    {
        try
        {
            var pausen = 0;
            while (Ladung is { Zustand: Ladezustand.Laeuft } vorher)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_e.WarmwasserPruefSekunden, 1, 300)), abbruch);
                var werte = await WerteAsync(abbruch, "warmwasser", "ww-aus", "betriebsart");
                lock (_stand)
                {
                    abbruch.ThrowIfCancellationRequested();
                    if (Ladung is not { } ladung)
                    {
                        return;
                    }

                    var jetzt = DateTimeOffset.UtcNow;

                    // Wurde das Ziel seit dem Lesen angehoben, ist der gelesene Wert veraltet.
                    var ziel = ladung.Ziel == vorher.Ziel ? werte["ww-aus"] ?? ladung.Ziel : ladung.Ziel;
                    if (ziel < ladung.Ziel && _grundwerte is not null)
                    {
                        logger.LogWarning("Die Ausschalttemperatur wurde während der Ladung von außen auf {Ziel} °C gesenkt.", ziel);
                    }

                    ladung = ladung with { Temperatur = werte["warmwasser"] ?? ladung.Temperatur, Ziel = ziel };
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

                    if (ladung.Ende is not null)
                    {
                        _beendet = ladung;
                    }

                    Ladung = ladung;
                }
            }

            await AufraeumenAsync(abbruch);
        }
        catch (OperationCanceledException)
        {
            // Neu gestartet oder von Hand gestoppt.
        }
    }

    // Nimmt die Anforderung zurück und stellt die Temperaturen des Hauses wieder her, bis beides geklappt hat.
    private async Task AufraeumenAsync(CancellationToken abbruch)
    {
        while (!abbruch.IsCancellationRequested)
        {
            try
            {
                await _schalten.WaitAsync(abbruch);
                try
                {
                    if (_angefordert)
                    {
                        await AnfordernAsync(0, abbruch);
                    }

                    await GrundwerteWiederherstellenAsync(abbruch);
                    return;
                }
                finally
                {
                    _schalten.Release();
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                if (abbruch.IsCancellationRequested)
                {
                    return;
                }

                logger.LogError(ex, "Die Warmwasserladung konnte nicht zurückgenommen werden, neuer Versuch in 1 Minute.");
                await Task.Delay(TimeSpan.FromMinutes(1), abbruch).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private void GrundwerteMerken(Ladetemperaturen? haus)
    {
        _grundwerte = haus;
        try
        {
            if (haus is null)
            {
                File.Delete(_grundwerteDatei);
                return;
            }

            // Erst daneben schreiben, dann austauschen, damit nach einem Absturz keine halbe Datei gelesen wird.
            Directory.CreateDirectory(Path.GetDirectoryName(_grundwerteDatei)!);
            var neu = _grundwerteDatei + ".neu";
            File.WriteAllText(neu, string.Create(CultureInfo.InvariantCulture, $"{haus.Ab} {haus.Bis}"));
            File.Move(neu, _grundwerteDatei, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ohne die Datei klappt alles außer dem Wiederherstellen nach einem Absturz.
            logger.LogError(ex, "Die Warmwasser-Temperaturen des Hauses konnten nicht gemerkt werden.");
        }
    }

    private Ladetemperaturen? GrundwerteLaden()
    {
        try
        {
            if (File.Exists(_grundwerteDatei))
            {
                var teile = File.ReadAllText(_grundwerteDatei).Split(' ');
                if (teile.Length == 2 && byte.TryParse(teile[0], out var ab) && byte.TryParse(teile[1], out var bis))
                {
                    return new(ab, bis);
                }

                logger.LogError("Die gemerkten Warmwasser-Temperaturen des Hauses sind beschädigt. Bitte an der Wärmepumpe prüfen.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Die gemerkten Warmwasser-Temperaturen des Hauses konnten nicht gelesen werden.");
        }

        return null;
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
        var sperre = geraet == _e.Pv ? _sperrePv : _sperre;
        using var zeit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        zeit.CancelAfter(Zeitlimit);
        try
        {
            await sperre.WaitAsync(zeit.Token);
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
                        werte.Add(new(register.Name, NichtVerfuegbar, null, register));
                    }
                }
            }
            finally
            {
                sperre.Release();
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
        var zahl = Umrechnen(register, roh);
        if (!double.IsFinite(zahl))
        {
            // So meldet die Wärmepumpe einen Fühler, der nicht angeschlossen ist.
            return NichtVerfuegbar;
        }

        var text = zahl.ToString("0.##", CultureInfo.GetCultureInfo("de-DE"));
        return string.IsNullOrEmpty(register.Einheit) ? text : $"{text} {register.Einheit}";
    }
}
