using ffw.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ffw.Services.Haustechnik;

/// <summary>Dauerhafter Speicher für die Warmwasser-Zeitpläne.</summary>
public interface IWarmwasserProfilSpeicher
{
    Task<Warmwasserplan> HausplanLadenAsync(CancellationToken ct);

    Task HausplanSpeichernAsync(Warmwasserplan plan, CancellationToken ct);
}

/// <summary>Speichert die Zeitpläne in der Datenbank (Tabelle WarmwasserProfile).</summary>
public sealed class WarmwasserProfilSpeicher(
    IServiceScopeFactory scopes, IOptions<HaustechnikEinstellungen> optionen, IHostEnvironment umgebung,
    ILogger<WarmwasserProfilSpeicher> logger)
    : IWarmwasserProfilSpeicher
{
    // Hier lag der Zeitplan, bevor es Profile gab. Die Datei bleibt liegen, damit auch eine ältere Version wieder startet.
    private readonly string _alteDatei = Path.Combine(optionen.Value.Verzeichnis(umgebung), "warmwasser-zeitplan.txt");

    /// <summary>Lädt den Plan des Hauses. Gibt es noch kein Profil dafür, wird der bisherige Zeitplan übernommen.</summary>
    public async Task<Warmwasserplan> HausplanLadenAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.WarmwasserProfile.AsNoTracking().FirstOrDefaultAsync(p => p.BenutzerId == null, ct) is { } haus)
        {
            return Lesen(haus.Plan);
        }

        string? alterText;
        try
        {
            alterText = File.Exists(_alteDatei) ? string.Concat(await File.ReadAllLinesAsync(_alteDatei, ct)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Noch kein Profil anlegen, dann wird die Übernahme beim nächsten Start wiederholt.
            logger.LogError(ex, "Der bisherige Warmwasser-Zeitplan konnte nicht gelesen werden.");
            return Warmwasserplan.Leer;
        }

        var plan = alterText is null ? Warmwasserplan.Leer : Lesen(alterText);
        db.WarmwasserProfile.Add(NeuesHaus(plan));
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Profil {Name} für das Warmwasser angelegt, bisheriger Zeitplan: {Uebernommen}.",
            WarmwasserProfil.HausName, plan.IstLeer ? "keiner" : "übernommen");
        return plan;
    }

    public async Task HausplanSpeichernAsync(Warmwasserplan plan, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.WarmwasserProfile.FirstOrDefaultAsync(p => p.BenutzerId == null, ct) is { } haus)
        {
            haus.Plan = plan.ToString();
        }
        else
        {
            db.WarmwasserProfile.Add(NeuesHaus(plan));
        }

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
