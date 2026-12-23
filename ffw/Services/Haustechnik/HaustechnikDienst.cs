using System.Globalization;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Ein gelesener Wert. Zahl ist null, wenn das Gerät den Wert nicht geliefert hat.</summary>
public sealed record Messwert(string Name, string Wert, double? Zahl, RegisterEinstellung Register);

public sealed record Geraetestand(IReadOnlyList<Messwert> Werte, string? Fehler);

/// <summary>Liest Wärmepumpe und PV-Anlage und fordert die Warmwasserladung an.</summary>
public sealed class HaustechnikDienst(IOptions<HaustechnikEinstellungen> optionen, ILogger<HaustechnikDienst> logger)
    : IHostedService
{
    private static readonly TimeSpan Zeitlimit = TimeSpan.FromSeconds(5);
    private readonly HaustechnikEinstellungen _e = optionen.Value;

    // Die Geräte vertragen nur wenige gleichzeitige Verbindungen.
    private readonly SemaphoreSlim _sperre = new(1, 1);
    private CancellationTokenSource? _ruecknahme;

    /// <summary>Zeitpunkt, zu dem eine laufende Anforderung automatisch zurückgenommen wird.</summary>
    public DateTimeOffset? WarmwasserBis { get; private set; }

    public Task<Geraetestand> WaermepumpeAsync(CancellationToken ct) => LesenAsync(_e.Waermepumpe, ct);

    public Task<Geraetestand> PvAsync(CancellationToken ct) => LesenAsync(_e.Pv, ct);

    public async Task WarmwasserStartenAsync(CancellationToken ct)
    {
        _ruecknahme?.Cancel();
        _ruecknahme = new CancellationTokenSource();
        var dauer = TimeSpan.FromMinutes(Math.Clamp(_e.WarmwasserMaxMinuten, 1, 240));

        // Zuerst die Rücknahme einplanen: Auch wenn beim Schreiben die Antwort verloren geht, wird zurückgesetzt.
        WarmwasserBis = DateTimeOffset.UtcNow + dauer;
        _ = RuecknahmeAsync(dauer, _ruecknahme.Token);

        await SchreibenAsync(1, ct);
    }

    public async Task WarmwasserStoppenAsync(CancellationToken ct)
    {
        await SchreibenAsync(0, ct);
        _ruecknahme?.Cancel();
        WarmwasserBis = null;
    }

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    // Bei einem Neustart (Deploy) ginge der Zeitschalter verloren, deshalb die Anforderung vorher zurücknehmen.
    public async Task StopAsync(CancellationToken ct)
    {
        if (WarmwasserBis is null)
        {
            return;
        }

        try
        {
            await WarmwasserStoppenAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            logger.LogError(ex, "Warmwasser-Anforderung konnte beim Beenden nicht zurückgenommen werden.");
        }
    }

    private async Task RuecknahmeAsync(TimeSpan dauer, CancellationToken abbruch)
    {
        try
        {
            await Task.Delay(dauer, abbruch);
            while (true)
            {
                try
                {
                    await SchreibenAsync(0, abbruch);
                    WarmwasserBis = null;
                    return;
                }
                catch (Exception ex) when (ex is IOException or SocketException || !abbruch.IsCancellationRequested)
                {
                    logger.LogError(ex, "Warmwasser-Anforderung konnte nicht zurückgenommen werden, neuer Versuch in 1 Minute.");
                    await Task.Delay(TimeSpan.FromMinutes(1), abbruch);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Neu gestartet oder von Hand gestoppt.
        }
    }

    private async Task SchreibenAsync(ushort wert, CancellationToken ct)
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
            using var client = await ModbusTcpClient.VerbindenAsync(geraet.Host, geraet.Port, geraet.UnitId, zeit.Token);
            await client.SchreibenAsync(_e.WarmwasserRegister, wert, zeit.Token);
            logger.LogInformation("Warmwasser-Register {Register} auf {Wert} gesetzt.", _e.WarmwasserRegister, wert);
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
