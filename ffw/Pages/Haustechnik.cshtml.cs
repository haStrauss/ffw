using System.Data.Common;
using System.Globalization;
using System.Net.Sockets;
using ffw.Services.Haustechnik;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ffw.Pages;

[Authorize(HaustechnikZugriff.Policy)]
public class HaustechnikModel(
    HaustechnikDienst dienst, WarmwasserplanDienst zeitplan, SignInManager<IdentityUser> signInManager,
    ILogger<HaustechnikModel> logger) : PageModel
{
    public Geraetestand Waermepumpe { get; private set; } = new([], null);
    public Geraetestand Pv { get; private set; } = new([], null);

    /// <summary>Aufruf ohne Anmeldung aus dem Heimnetz: ohne Konto und ohne Links zu den anderen Seiten. Nur hier lässt sich der Zeitplan des Hauses ändern.</summary>
    public bool Lokal => LokalerZugang.IstLokal(HttpContext);

    /// <summary>Laufende oder in den letzten zwei Stunden beendete Ladung.</summary>
    public Warmwasserladung? Ladung
        => dienst.Ladung is { } l && (l.Ende is null || l.Ende > DateTimeOffset.UtcNow.AddHours(-2)) ? l : null;

    public Planstand Zeitplan => zeitplan.Stand(DateTimeOffset.UtcNow);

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

    public string Grad(string schluessel) => Text(Zahl(schluessel), "0", "°C");

    public string Prozent(string schluessel) => Text(Zahl(schluessel), "0", "%");

    private static string Text(double? wert, string format, string einheit)
        => wert is { } zahl ? $"{zahl.ToString(format, CultureInfo.GetCultureInfo("de-DE"))} {einheit}" : "–";

    public async Task OnGetAsync(CancellationToken ct)
    {
        Waermepumpe = await dienst.WaermepumpeAsync(ct);
        Pv = await dienst.PvAsync(ct);
    }

    public Task<IActionResult> OnPostStartAsync()
        => SchaltenAsync(async ct =>
        {
            Hinweis = await dienst.WarmwasserStartenAsync(ct);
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
            if (WarmwasserRegeln.EingabeFehler(ein, aus) is { } fehler)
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

    public async Task<IActionResult> OnPostZeitplanAsync(string? plan)
    {
        if (!Lokal)
        {
            Hinweis = "Den Zeitplan des Hauses kann man nur zu Hause über den Zugang ohne Anmeldung ändern. Es wurde nichts geändert.";
            return RedirectToPage();
        }

        if (Warmwasserplan.Lesen(plan) is not { } neu)
        {
            Hinweis = "Der Zeitplan war unvollständig. Es wurde nichts geändert.";
            return RedirectToPage();
        }

        try
        {
            await zeitplan.SpeichernAsync(neu, CancellationToken.None);
            Meldung = neu.IstLeer ? "Der Zeitplan ist jetzt leer und damit ausgeschaltet." : "Der Zeitplan wurde gespeichert.";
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
