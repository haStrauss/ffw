using System.Globalization;
using ffw.Data;
using ffw.Services.Haustechnik;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ffw.Pages;

/// <summary>Der Tab "Verlauf" der Haustechnik: Summen und Zeitverlauf eines Tages aus den aufgezeichneten Messwerten.</summary>
[Authorize(HaustechnikZugriff.Policy)]
public class HaustechnikVerlaufModel(AppDbContext db, SignInManager<IdentityUser> signInManager) : PageModel
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public bool Lokal => LokalerZugang.IstLokal(HttpContext);

    public DateOnly Heute { get; private set; }
    public DateOnly Tag { get; private set; }

    /// <summary>Der erste Tag mit Aufzeichnung.</summary>
    public DateOnly Erster { get; private set; }

    public Tagesverlauf Verlauf { get; private set; } = null!;

    public async Task OnGetAsync(string? tag, CancellationToken ct)
    {
        var jetzt = DateTimeOffset.UtcNow;
        Heute = DateOnly.FromDateTime(Warmwasserplan.Ortszeit(jetzt));
        var beginn = await db.HaustechnikMessungen.MinAsync(m => (DateTimeOffset?)m.Zeit, ct);
        Erster = beginn is { } zeit ? DateOnly.FromDateTime(Warmwasserplan.Ortszeit(zeit)) : Heute;

        // Ohne oder mit unsinnigem Datum gilt heute. Außerhalb der Aufzeichnung gibt es nichts zu sehen.
        Tag = DateOnly.TryParseExact(tag, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var gewaehlt) ? gewaehlt : Heute;
        Tag = Tag > Heute ? Heute : Tag < Erster ? Erster : Tag;

        var (von, bis) = Tagesverlauf.Grenzen(Tag);
        var messungen = await db.HaustechnikMessungen.AsNoTracking()
            .Where(m => m.Zeit >= von && m.Zeit < bis)
            .OrderBy(m => m.Zeit)
            .ToListAsync(ct);
        Verlauf = new(Tag, messungen, jetzt);
    }

    public async Task<IActionResult> OnPostLogoutAsync()
    {
        await signInManager.SignOutAsync();
        return RedirectToPage("Anmelden");
    }

    public static string Adresse(DateOnly tag) => tag.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Kilowattstunden(double? wert) => wert is { } zahl ? $"{zahl.ToString("0.0", De)} kWh" : "–";

    public static string Dauer(TimeSpan dauer)
    {
        var minuten = (int)Math.Round(dauer.TotalMinutes);
        return minuten < 60 ? $"{minuten} Min." : $"{minuten / 60} Std. {minuten % 60:00} Min.";
    }
}
