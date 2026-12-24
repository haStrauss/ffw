using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Stand des Zeitplans für die Anzeige.</summary>
/// <param name="ZuKaltSeit">Seit wann das Warmwasser im laufenden Zeitfenster zu kalt ist (null: ist es nicht).</param>
/// <param name="PauseBis">Bis dahin startet der Zeitplan nach der letzten Ladung keine neue (null: keine Pause).</param>
public sealed record Planstand(Warmwasserplan Plan, DateTimeOffset? ZuKaltSeit, DateTimeOffset? PauseBis);

/// <summary>
/// Hält das Warmwasser in den geplanten Stunden warm: Liegt es dort lange genug unter der Einschalttemperatur, startet eine
/// Ladung. Außerhalb der geplanten Stunden fragt der Dienst die Wärmepumpe nicht ab. Eine begonnene Ladung überwacht der
/// <see cref="HaustechnikDienst"/>, sie läuft auch über das Ende des Zeitfensters hinaus fertig.
/// </summary>
public sealed class WarmwasserplanDienst(
    HaustechnikDienst haustechnik, IOptions<HaustechnikEinstellungen> optionen, IHostEnvironment umgebung,
    ILogger<WarmwasserplanDienst> logger)
    : BackgroundService
{
    // Fehlen so lange Messwerte, ist nicht mehr belegt, dass das Wasser durchgehend zu kalt war.
    private static readonly TimeSpan MaxLuecke = TimeSpan.FromMinutes(3);

    private sealed record Messreihe(DateTimeOffset Beginn, DateTimeOffset Letzte);

    private readonly string _datei = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-zeitplan.txt");
    private readonly Lock _schreiben = new();
    private volatile Warmwasserplan _plan = Warmwasserplan.Leer;
    private volatile Messreihe? _zuKalt;

    public Planstand Stand(DateTimeOffset jetzt)
        => new(_plan, _zuKalt?.Beginn, PauseBis is { } bis && bis > jetzt ? bis : null);

    private DateTimeOffset? PauseBis => haustechnik.ZuletztBeendet + WarmwasserRegeln.PlanPause;

    /// <summary>Speichert den Plan dauerhaft. Erst wenn das geklappt hat, gilt er.</summary>
    public void Speichern(Warmwasserplan plan)
    {
        lock (_schreiben)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_datei)!);

            // Erst daneben schreiben, dann austauschen: So bleibt bei einem Absturz der alte Plan ganz.
            var neu = _datei + ".neu";
            File.WriteAllLines(neu, plan.ToString().Chunk(Warmwasserplan.Stunden).Select(tag => new string(tag)));
            File.Move(neu, _datei, overwrite: true);
            _plan = plan;
        }

        logger.LogInformation("Neuer Warmwasser-Zeitplan gespeichert.");
    }

    public override Task StartAsync(CancellationToken ct)
    {
        Laden();
        return base.StartAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var takt = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(optionen.Value.WarmwasserPruefSekunden, 1, 60)));
        while (await takt.WaitForNextTickAsync(ct))
        {
            try
            {
                await PruefenAsync(DateTimeOffset.UtcNow, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Ein unerwarteter Fehler darf weder den Zeitplan noch die ganze Website beenden.
                logger.LogError(ex, "Der Warmwasser-Zeitplan konnte nicht geprüft werden.");
            }
        }
    }

    /// <summary>Eine Prüfung des Zeitplans. Startet die Ladung, wenn es so weit ist.</summary>
    public async Task PruefenAsync(DateTimeOffset jetzt, CancellationToken ct)
    {
        if (!_plan.Geplant(Warmwasserplan.Ortszeit(jetzt))
            || haustechnik.Ladung is { Zustand: Ladezustand.Laeuft }
            || PauseBis > jetzt)
        {
            _zuKalt = null;
            return;
        }

        var stand = await haustechnik.WarmwasserstandAsync(ct);
        if (stand.Temperatur is not { } temperatur || stand.Einschalttemperatur is not { } ein)
        {
            // Ein einzelner Aussetzer beginnt die Messung nicht von vorn, eine längere Lücke schon (siehe unten).
            return;
        }

        if (!WarmwasserRegeln.ZuKalt(temperatur, ein) || stand.Laedt)
        {
            _zuKalt = null;
            return;
        }

        var reihe = _zuKalt is { } bisher && jetzt - bisher.Letzte <= MaxLuecke
            ? bisher with { Letzte = jetzt }
            : new Messreihe(jetzt, jetzt);
        _zuKalt = reihe;
        if (jetzt - reihe.Beginn < WarmwasserRegeln.PlanDauer)
        {
            return;
        }

        try
        {
            if (await haustechnik.WarmwasserStartenAsync(ct) is { } hindernis)
            {
                logger.LogWarning("Der Zeitplan konnte das Warmwasser nicht starten: {Hindernis}", hindernis);
                return;
            }

            logger.LogInformation("Der Zeitplan hat das Warmwasser bei {Temperatur} °C gestartet.", temperatur);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Die Wärmepumpe hat den Start durch den Zeitplan nicht bestätigt, neuer Versuch in {Minuten} Minuten.",
                WarmwasserRegeln.PlanDauer.TotalMinutes);
        }

        _zuKalt = null;
    }

    private void Laden()
    {
        try
        {
            if (!File.Exists(_datei))
            {
                return;
            }

            if (Warmwasserplan.Lesen(string.Concat(File.ReadAllLines(_datei))) is { } plan)
            {
                _plan = plan;
            }
            else
            {
                logger.LogError("Der gespeicherte Warmwasser-Zeitplan ist beschädigt und wird nicht verwendet.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Der Warmwasser-Zeitplan konnte nicht gelesen werden.");
        }
    }
}
