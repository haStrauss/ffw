using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Stand der Zeitpläne für die Anzeige.</summary>
/// <param name="Profile">Alle geltenden Zeitpläne, das Haus zuerst.</param>
/// <param name="ZuKaltSeit">Seit wann das Warmwasser im laufenden Zeitfenster zu kalt ist (null: ist es nicht).</param>
/// <param name="PauseBis">Bis dahin startet der Zeitplan nach der letzten Ladung keine neue (null: keine Pause).</param>
public sealed record Planstand(IReadOnlyList<Zeitplanprofil> Profile, DateTimeOffset? ZuKaltSeit, DateTimeOffset? PauseBis);

/// <summary>
/// Hält das Warmwasser in den geplanten Stunden warm: Liegt es dort lange genug unter der Einschalttemperatur, startet eine
/// Ladung. Überschneiden sich Zeitpläne, gelten die höchsten Temperaturen. Außerhalb der geplanten Stunden fragt der Dienst
/// die Wärmepumpe nicht ab. Eine begonnene Ladung überwacht der <see cref="HaustechnikDienst"/>, sie läuft auch über das
/// Ende des Zeitfensters hinaus fertig.
/// </summary>
public sealed class WarmwasserplanDienst(
    HaustechnikDienst haustechnik, IWarmwasserProfilSpeicher speicher, IOptions<HaustechnikEinstellungen> optionen,
    ILogger<WarmwasserplanDienst> logger)
    : BackgroundService
{
    // Fehlen so lange Messwerte, ist nicht mehr belegt, dass das Wasser durchgehend zu kalt war.
    private static readonly TimeSpan MaxLuecke = TimeSpan.FromMinutes(3);

    private sealed record Messreihe(DateTimeOffset Beginn, DateTimeOffset Letzte);

    private readonly SemaphoreSlim _schreiben = new(1, 1);
    private volatile IReadOnlyList<Zeitplanprofil> _profile = [Zeitplanprofil.Haus(Warmwasserplan.Leer)];
    private volatile Messreihe? _zuKalt;

    // Pro Ladung und Ziel nur ein Versuch, damit nicht bei jeder Prüfung wieder geschrieben wird, wenn es nicht klappt.
    private (Guid Ladung, int Bis) _angehoben;

    public Planstand Stand(DateTimeOffset jetzt)
        => new(_profile.Where(p => p.Aktiv).ToList(), _zuKalt?.Beginn, PauseBis is { } bis && bis > jetzt ? bis : null);

    private DateTimeOffset? PauseBis => haustechnik.ZuletztBeendet + WarmwasserRegeln.PlanPause;

    /// <summary>Das Profil des Benutzers (null: des Hauses), oder null, wenn er noch keins hat.</summary>
    public Zeitplanprofil? Profil(string? benutzerId) => _profile.FirstOrDefault(p => p.BenutzerId == benutzerId);

    /// <summary>Farben, die der Benutzer nicht nehmen kann, weil sie schon jemand anderes hat.</summary>
    public IReadOnlySet<string> VergebeneFarben(string? benutzerId)
        => _profile.Where(p => p.BenutzerId != benutzerId).Select(p => p.Farbe).ToHashSet();

    /// <summary>Speichert den Zeitplan des Hauses.</summary>
    public Task SpeichernAsync(Warmwasserplan plan, CancellationToken ct) => SpeichernAsync(Zeitplanprofil.Haus(plan), ct);

    /// <summary>
    /// Speichert ein Profil dauerhaft, erst wenn das geklappt hat, gilt es. Gibt zurück, was an den Angaben nicht passt, oder null.
    /// </summary>
    public async Task<string?> SpeichernAsync(Zeitplanprofil profil, CancellationToken ct)
    {
        await _schreiben.WaitAsync(ct);
        try
        {
            var andere = _profile.Where(p => p.BenutzerId != profil.BenutzerId).ToList();
            if (profil.BenutzerId is not null && profil.Fehler(andere) is { } fehler)
            {
                return fehler;
            }

            await speicher.SpeichernAsync(profil, ct);
            _profile = profil.BenutzerId is null ? [profil, .. andere] : [.. andere, profil];
        }
        finally
        {
            _schreiben.Release();
        }

        logger.LogInformation("Warmwasser-Zeitplan von {Name} gespeichert.", profil.Name);
        return null;
    }

    /// <summary>Lädt die Zeitpläne neu. So wirken gelöschte oder gesperrte Benutzer und geänderte Gruppen ohne Neustart.</summary>
    public async Task LadenAsync(CancellationToken ct)
    {
        await _schreiben.WaitAsync(ct);
        try
        {
            _profile = await speicher.LadenAsync(ct);
        }
        finally
        {
            _schreiben.Release();
        }
    }

    public override async Task StartAsync(CancellationToken ct)
    {
        await LadenAsync(ct);
        await base.StartAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var takt = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(optionen.Value.WarmwasserPruefSekunden, 1, 60)));
        while (await takt.WaitForNextTickAsync(ct))
        {
            try
            {
                await LadenAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Die Warmwasser-Zeitpläne konnten nicht geladen werden, es gelten weiter die bisherigen.");
            }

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
        var ortszeit = Warmwasserplan.Ortszeit(jetzt);
        var aktive = _profile.Where(p => p.Aktiv && p.Plan.Geplant(ortszeit)).ToList();
        var laufend = haustechnik.Ladung is { Zustand: Ladezustand.Laeuft } l ? l : null;
        if (aktive.Count == 0 || laufend is not null || PauseBis > jetzt)
        {
            _zuKalt = null;
        }

        if (aktive.Count == 0 || (laufend is null && PauseBis > jetzt))
        {
            return;
        }

        var stand = await haustechnik.WarmwasserstandAsync(ct);
        if (stand.Temperatur is not { } temperatur || stand.Haus is not { } haus
            || Zeitplanprofil.Hoechste(aktive, haus) is not { } ziel)
        {
            // Ein einzelner Aussetzer beginnt die Messung nicht von vorn, eine längere Lücke schon (siehe unten).
            return;
        }

        if (laufend is not null)
        {
            await AnhebenAsync(laufend, ziel, ct);
            return;
        }

        if (!WarmwasserRegeln.ZuKalt(temperatur, ziel.Ab) || stand.Laedt)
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
            // Reicht die Einstellung des Hauses, bleibt sie, wie sie ist (auch außerhalb der Grenzen für Zeitpläne).
            if (await haustechnik.WarmwasserStartenAsync(ct, ziel == haus ? null : ziel) is { } hindernis)
            {
                logger.LogWarning("Der Zeitplan konnte das Warmwasser nicht starten: {Hindernis}", hindernis);
                return;
            }

            logger.LogInformation("Der Zeitplan hat das Warmwasser bei {Temperatur} °C gestartet, Ziel {Ziel} °C.", temperatur, ziel.Bis);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Die Wärmepumpe hat den Start durch den Zeitplan nicht bestätigt, neuer Versuch in {Minuten} Minuten.",
                WarmwasserRegeln.PlanDauer.TotalMinutes);
        }

        _zuKalt = null;
    }

    // Beginnt während einer Ladung ein Zeitplan mit höherer Temperatur, lädt sie gleich bis dorthin. Das spart einen Start.
    private async Task AnhebenAsync(Warmwasserladung laufend, Ladetemperaturen ziel, CancellationToken ct)
    {
        if (ziel.Bis <= laufend.Ziel || _angehoben == (laufend.Id, ziel.Bis))
        {
            return;
        }

        _angehoben = (laufend.Id, ziel.Bis);
        try
        {
            await haustechnik.LadungAnhebenAsync(ziel, ct);
            logger.LogInformation("Der Zeitplan hat das Ziel der laufenden Ladung auf {Ziel} °C angehoben.", ziel.Bis);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Das Ziel der laufenden Ladung konnte nicht auf {Ziel} °C angehoben werden.", ziel.Bis);
        }
    }
}
