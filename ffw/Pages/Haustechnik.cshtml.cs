using System.Data.Common;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using ffw.Data;
using ffw.Services.Haustechnik;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ffw.Pages;

[Authorize(HaustechnikZugriff.Policy)]
public class HaustechnikModel(
    HaustechnikDienst dienst, WarmwasserplanDienst zeitplan, AppDbContext db, SignInManager<IdentityUser> signInManager,
    ILogger<HaustechnikModel> logger) : PageModel
{
    public Geraetestand Waermepumpe { get; private set; } = new([], null);
    public Geraetestand Pv { get; private set; } = new([], null);

    /// <summary>Strommengen von heute für die Hinweise an den Symbolen, dieselben wie im Verlauf. Ohne Datenbank leer.</summary>
    public Tagessummen Heute { get; private set; } = new();

    /// <summary>
    /// Aufruf ohne Anmeldung aus dem Heimnetz: ohne Konto und ohne Links zu den anderen Seiten. Nur hier lassen sich
    /// Zeitplan und Temperaturen des Hauses ändern.
    /// </summary>
    public bool Lokal => LokalerZugang.IstLokal(HttpContext);

    /// <summary>Laufende oder in den letzten zwei Stunden beendete Ladung.</summary>
    public Warmwasserladung? Ladung
        => dienst.Ladung is { } l && (l.Ende is null || l.Ende > DateTimeOffset.UtcNow.AddHours(-2)) ? l : null;

    public Planstand Zeitplan => zeitplan.Stand(DateTimeOffset.UtcNow);

    /// <summary>Wem der Zeitplan gehört, den man auf dieser Seite ändern kann. Null zu Hause ohne Anmeldung, das ist das Haus.</summary>
    private string? BenutzerId => Lokal ? null
        : signInManager.UserManager.GetUserId(User) ?? throw new InvalidOperationException("Der Benutzer hat keine Kennung.");

    /// <summary>Der eigene Zeitplan. Wer noch keinen hat, beginnt mit einem leeren und den Temperaturen des Hauses.</summary>
    public Zeitplanprofil Eigenes => zeitplan.Profil(BenutzerId) ?? new(BenutzerId, "",
        Planfarbe.Waehlbar.FirstOrDefault(f => !VergebeneFarben.Contains(f.Kennung))?.Kennung ?? "", Warmwasserplan.Leer, Vorschlag);

    public IReadOnlySet<string> VergebeneFarben => zeitplan.VergebeneFarben(BenutzerId);

    private Ladetemperaturen Vorschlag
        => Haustemperaturen is ({ } ab, { } bis) && WarmwasserRegeln.EingabeFehler((int)ab, (int)bis) is null ? new((int)ab, (int)bis) : new(37, 42);

    /// <summary>Zeitpläne für das Rad: der eigene zuerst, dann alle anderen, in denen etwas geplant ist.</summary>
    public string ZeitplaeneJson
    {
        get
        {
            var eigenes = Eigenes;
            return JsonSerializer.Serialize(Zeitplan.Profile
                .Where(p => p.BenutzerId != eigenes.BenutzerId && !p.Plan.IstLeer)
                .Prepend(eigenes)
                .Select(p => new
                {
                    name = p.Name,
                    farbe = Planfarbe.HexVon(p.Farbe),
                    plan = p.Plan.ToString(),
                    ab = p.Temperaturen?.Ab ?? Haustemperaturen.Ab,
                    bis = p.Temperaturen?.Bis ?? Haustemperaturen.Bis
                }));
        }
    }

    /// <summary>
    /// Temperaturen des Hauses für das Popup. Während der Ladung für einen anderen Zeitplan zeigt die Kachel dessen Werte.
    /// </summary>
    public (double? Ab, double? Bis) Haustemperaturen
        => dienst.Grundwerte is { } haus ? (haus.Ab, haus.Bis) : (Zahl("ww-ein"), Zahl("ww-aus"));

    [TempData]
    public string? Meldung { get; set; }

    /// <summary>Hinweis, der als Popup erscheint.</summary>
    [TempData]
    public string? Hinweis { get; set; }

    /// <summary>Zahl zu einer Kennung aus der Konfiguration, null wenn sie fehlt oder ungültig ist (z. B. Fühler nicht angeschlossen).</summary>
    public double? Zahl(string schluessel)
        => Waermepumpe.Werte.Concat(Pv.Werte).FirstOrDefault(w => w.Register.Schluessel == schluessel)?.Zahl is { } zahl
           && double.IsFinite(zahl) ? zahl : null;

    public string Temperatur(string schluessel) => Text(Zahl(schluessel), "0.0", "°C");

    /// <summary>
    /// Verbrauch des Hauses ohne Wärmepumpe. Der Wechselrichter misst beides zusammen. Da die Geräte nacheinander
    /// abgefragt werden, kann die Differenz kurz negativ werden, dann gilt 0.
    /// </summary>
    public double? Hausverbrauch
        => Zahl("verbrauch") is { } gesamt && Zahl("wp-leistung") is { } waermepumpe ? Math.Max(0, gesamt - waermepumpe) : null;

    /// <summary>Die Wärmepumpe heizt gerade und lädt damit den Wärmespeicher.</summary>
    public bool WaermespeicherLaedt => Zahl("betriebsart") == HaustechnikDienst.BetriebsartHeizen;

    public bool WarmwasserLaedt => Zahl("betriebsart") == HaustechnikDienst.BetriebsartWarmwasser;

    public string Kilowatt(string schluessel) => Text(Zahl(schluessel), "0.0", "kW");

    public string Watt(double? wert) => Text(wert, "0", "W");

    /// <summary>
    /// Beschriftung der Leitung zwischen Batterie und Haus. Positive Leistung heißt Entladen, negative Laden, der Pfeil zeigt
    /// in der Grafik von der Batterie weg (↓) oder zu ihr hin (↑). Die Richtung ist leer, wenn gerade nichts fließt.
    /// </summary>
    public static (string Text, string Richtung) Batteriefluss(double? leistung) => leistung switch
    {
        < 0 => ("↑ " + Text(-leistung, "0", "W"), "lädt"),
        > 0 => ("↓ " + Text(leistung, "0", "W"), "entlädt"),
        _ => (Text(leistung, "0", "W"), "")
    };

    public string Grad(string schluessel) => Text(Zahl(schluessel), "0", "°C");

    public string Prozent(string schluessel) => Text(Zahl(schluessel), "0", "%");

    private static string Text(double? wert, string format, string einheit)
        => wert is { } zahl ? $"{zahl.ToString(format, CultureInfo.GetCultureInfo("de-DE"))} {einheit}" : "–";

    public async Task OnGetAsync(CancellationToken ct)
    {
        Waermepumpe = await dienst.WaermepumpeAsync(ct);
        Pv = await dienst.PvAsync(ct);
        try
        {
            var jetzt = DateTimeOffset.UtcNow;
            Heute = (await Tagesverlauf.LadenAsync(db, DateOnly.FromDateTime(Warmwasserplan.Ortszeit(jetzt)), jetzt, ct)).Summen;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // Die aktuellen Werte und die Steuerung kommen ohne Datenbank aus.
            logger.LogError(ex, "Die Strommengen von heute konnten nicht geladen werden.");
        }
    }

    public Task<IActionResult> OnPostStartAsync()
        => SchaltenAsync(async ct =>
        {
            // Wer eigene Temperaturen hat, lädt mit diesen, sonst gelten die des Hauses.
            Hinweis = await dienst.WarmwasserStartenAsync(ct, zeitplan.Profil(BenutzerId)?.Temperaturen);
            Meldung = Hinweis is null ? "Warmwasserladung wurde angefordert." : null;
        });

    public Task<IActionResult> OnPostStoppAsync()
        => SchaltenAsync(async ct =>
        {
            await dienst.WarmwasserStoppenAsync(ct);
            Meldung = "Anforderung wurde beendet.";
        });

    public Task<IActionResult> OnPostTemperaturenAsync(int ein, int aus)
        => SchaltenAsync(async ct =>
        {
            if (!Lokal)
            {
                Hinweis = "Die Temperaturen des Hauses kann man nur zu Hause über den Zugang ohne Anmeldung ändern. Es wurde nichts geändert.";
            }
            else if (WarmwasserRegeln.EingabeFehler(ein, aus) is { } fehler)
            {
                Hinweis = fehler + " Es wurde nichts geändert.";
            }
            else if (await dienst.WarmwasserTemperaturenSetzenAsync(ein, aus, ct))
            {
                Meldung = $"Gespeichert: Warmwasser lädt ab {ein} °C und bis {aus} °C{(dienst.Grundwerte is null ? "" : ", sobald die laufende Ladung fertig ist")}.";
            }
            else
            {
                Hinweis = "Die Wärmepumpe hat die Temperaturen nicht wie gewünscht übernommen. Bitte die angezeigten Werte prüfen.";
            }
        });

    /// <summary>
    /// Speichert den eigenen Zeitplan. Zu Hause ohne Anmeldung ist das der des Hauses, dessen Name und Farbe feststehen und
    /// dessen Temperaturen an der Wärmepumpe selbst eingestellt sind (siehe <see cref="OnPostTemperaturenAsync"/>).
    /// </summary>
    public async Task<IActionResult> OnPostZeitplanAsync(string? plan, string? name, string? farbe, int ein, int aus)
    {
        if (Warmwasserplan.Lesen(plan) is not { } neu)
        {
            Hinweis = "Der Zeitplan war unvollständig. Es wurde nichts geändert.";
            return RedirectToPage();
        }

        var profil = Lokal ? Zeitplanprofil.Haus(neu) : new(BenutzerId, name?.Trim() ?? "", farbe ?? "", neu, new(ein, aus));
        try
        {
            if (await zeitplan.SpeichernAsync(profil, CancellationToken.None) is { } fehler)
            {
                Hinweis = fehler + " Es wurde nichts geändert.";
            }
            else
            {
                Meldung = neu.IstLeer ? "Gespeichert. Der Zeitplan ist leer und startet deshalb nichts." : "Der Zeitplan wurde gespeichert.";
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException or InvalidOperationException)
        {
            logger.LogError(ex, "Der Warmwasser-Zeitplan konnte nicht gespeichert werden.");
            Hinweis = "Der Zeitplan konnte nicht gespeichert werden, es gilt weiter der bisherige.";
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await signInManager.SignOutAsync();
        return RedirectToPage("Anmelden");
    }

    private async Task<IActionResult> SchaltenAsync(Func<CancellationToken, Task> aktion)
    {
        try
        {
            // Bewusst ohne Abbruch durch den Browser: Ein begonnener Schaltvorgang soll zu Ende laufen.
            await aktion(CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Hinweis = "Die Wärmepumpe hat den Befehl nicht bestätigt.";
        }

        return RedirectToPage();
    }
}
