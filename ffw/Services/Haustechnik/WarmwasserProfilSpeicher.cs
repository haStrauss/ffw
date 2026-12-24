using ffw.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Dauerhafter Speicher für die Warmwasser-Zeitpläne.</summary>
public interface IWarmwasserProfilSpeicher
{
    /// <summary>Alle Zeitpläne, das Haus zuerst.</summary>
    Task<IReadOnlyList<Zeitplanprofil>> LadenAsync(CancellationToken ct);

    /// <summary>Legt das Profil des Benutzers (oder des Hauses) an oder ändert es.</summary>
    Task SpeichernAsync(Zeitplanprofil profil, CancellationToken ct);
}

/// <summary>Speichert die Zeitpläne in der Datenbank (Tabelle WarmwasserProfile).</summary>
public sealed class WarmwasserProfilSpeicher(
    IServiceScopeFactory scopes, IOptions<HaustechnikEinstellungen> optionen, IHostEnvironment umgebung,
    ILogger<WarmwasserProfilSpeicher> logger)
    : IWarmwasserProfilSpeicher
{
    // Hier lag der Zeitplan, bevor es Profile gab. Die Datei bleibt liegen, damit auch eine ältere Version wieder startet.
    private readonly string _alteDatei = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-zeitplan.txt");

    /// <summary>Lädt alle Zeitpläne. Gibt es noch kein Profil für das Haus, wird der bisherige Zeitplan übernommen.</summary>
    public async Task<IReadOnlyList<Zeitplanprofil>> LadenAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var profile = await db.WarmwasserProfile.AsNoTracking().OrderBy(p => p.Id).ToListAsync(ct);
        var haus = profile.FirstOrDefault(p => p.BenutzerId is null) ?? await HausAnlegenAsync(db, ct);
        var berechtigt = await BerechtigteAsync(db, ct);
        return profile.Where(p => p.BenutzerId is not null).Prepend(haus)
            .Select(p => Umwandeln(p, p.BenutzerId is null || berechtigt.Contains(p.BenutzerId)))
            .ToList();
    }

    // Dieselbe Regel wie HaustechnikZugriff, aber für alle Benutzer auf einmal. Dazu kommen von Hand gesperrte Konten. Die
    // kurze Sperre nach falschen Passwörtern zählt nicht, sonst könnte jeder den Zeitplan eines anderen abschalten.
    private async Task<HashSet<string>> BerechtigteAsync(AppDbContext db, CancellationToken ct)
    {
        var gesperrtAb = DateTimeOffset.UtcNow.AddDays(1);
        var eingetragen = optionen.Value.Benutzer?.Trim().ToUpperInvariant();
        return await db.Users
            .Where(u => u.LockoutEnd == null || u.LockoutEnd < gesperrtAb)
            .Where(u => u.NormalizedUserName == eingetragen
                || db.UserRoles.Any(ur => ur.UserId == u.Id
                    && db.RoleClaims.Any(rc => rc.RoleId == ur.RoleId
                        && rc.ClaimType == Rechte.ClaimTyp && rc.ClaimValue == Rechte.Haustechnik)))
            .Select(u => u.Id)
            .ToHashSetAsync(ct);
    }

    private Zeitplanprofil Umwandeln(WarmwasserProfil p, bool aktiv)
        => new(p.BenutzerId, p.Name, p.Farbe, Lesen(p.Plan),
            p.BenutzerId is not null && p.LaedtAb is { } ab && p.LaedtBis is { } bis && WarmwasserRegeln.EingabeFehler(ab, bis) is null
                ? new(ab, bis)
                : null,
            aktiv);

    private async Task<WarmwasserProfil> HausAnlegenAsync(AppDbContext db, CancellationToken ct)
    {
        string? alterText;
        try
        {
            alterText = File.Exists(_alteDatei) ? string.Concat(await File.ReadAllLinesAsync(_alteDatei, ct)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Noch kein Profil anlegen, dann wird die Übernahme beim nächsten Start wiederholt.
            logger.LogError(ex, "Der bisherige Warmwasser-Zeitplan konnte nicht gelesen werden.");
            return NeuesHaus(Warmwasserplan.Leer);
        }

        var haus = NeuesHaus(alterText is null ? Warmwasserplan.Leer : Lesen(alterText));
        db.WarmwasserProfile.Add(haus);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Profil {Name} für das Warmwasser angelegt, bisheriger Zeitplan: {Uebernommen}.",
            haus.Name, alterText is null ? "keiner" : "übernommen");
        return haus;
    }

    public async Task SpeichernAsync(Zeitplanprofil profil, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ziel = await db.WarmwasserProfile.FirstOrDefaultAsync(p => p.BenutzerId == profil.BenutzerId, ct);
        if (ziel is null)
        {
            ziel = new() { BenutzerId = profil.BenutzerId };
            db.WarmwasserProfile.Add(ziel);
        }

        ziel.Name = profil.Name;
        ziel.Farbe = profil.Farbe;
        ziel.Plan = profil.Plan.ToString();
        ziel.LaedtAb = profil.Temperaturen?.Ab;
        ziel.LaedtBis = profil.Temperaturen?.Bis;
        await db.SaveChangesAsync(ct);
    }

    private static WarmwasserProfil NeuesHaus(Warmwasserplan plan)
        => new() { Name = WarmwasserProfil.HausName, Farbe = WarmwasserProfil.HausFarbe, Plan = plan.ToString() };

    private Warmwasserplan Lesen(string text)
    {
        if (Warmwasserplan.Lesen(text) is { } plan)
        {
            return plan;
        }

        logger.LogError("Der gespeicherte Warmwasser-Zeitplan ist beschädigt und wird nicht verwendet.");
        return Warmwasserplan.Leer;
    }
}
