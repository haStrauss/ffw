using System.Net.Sockets;
using ffw.Services.Haustechnik;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ffw.Pages;

[Authorize(HaustechnikZugriff.Policy)]
public class HaustechnikModel(HaustechnikDienst dienst) : PageModel
{
    public Geraetestand Waermepumpe { get; private set; } = new([], null);
    public Geraetestand Pv { get; private set; } = new([], null);
    public DateTimeOffset? WarmwasserBis => dienst.WarmwasserBis;

    [TempData]
    public string? Meldung { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Waermepumpe = await dienst.WaermepumpeAsync(ct);
        Pv = await dienst.PvAsync(ct);
    }

    public Task<IActionResult> OnPostStartAsync()
        => SchaltenAsync(dienst.WarmwasserStartenAsync, "Warmwasserladung wurde angefordert.");

    public Task<IActionResult> OnPostStoppAsync()
        => SchaltenAsync(dienst.WarmwasserStoppenAsync, "Anforderung wurde beendet.");

    private async Task<IActionResult> SchaltenAsync(Func<CancellationToken, Task> aktion, string erfolg)
    {
        try
        {
            // Bewusst ohne Abbruch durch den Browser: Ein begonnener Schaltvorgang soll zu Ende laufen.
            await aktion(CancellationToken.None);
            Meldung = erfolg;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            Meldung = "Die Wärmepumpe hat den Befehl nicht bestätigt.";
        }

        return RedirectToPage();
    }
}
