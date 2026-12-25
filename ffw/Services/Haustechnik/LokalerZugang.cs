using System.Net;

namespace ffw.Services.Haustechnik;

/// <summary>
/// Zugang zur Haustechnik ohne Anmeldung, zum Beispiel per QR-Code zu Hause. Er läuft über einen eigenen Port, den es nur
/// im Heimnetz gibt. Entscheidend ist der Port, an dem die Verbindung wirklich ankommt. Absenderadresse und Kopfzeilen der
/// Anfrage spielen keine Rolle, denn die könnte ein Angreifer fälschen.
/// </summary>
public static class LokalerZugang
{
    private static readonly object Merkmal = new();

    private static readonly PathString Seite = "/haustechnik";
    private static readonly PathString Verlauf = "/haustechnik/verlauf";
    private static readonly PathString[] Dateien = ["/css", "/js", "/lib", "/favicon.ico"];

    public static bool IstLokal(HttpContext context) => context.Items.ContainsKey(Merkmal);

    public static void UseLokalerZugang(this WebApplication app, int? port)
    {
        if (port is null)
        {
            return;
        }

        app.Use(async (context, weiter) =>
        {
            if (context.Connection.LocalPort != port)
            {
                await weiter(context);
                return;
            }

            var pfad = context.Request.Path;

            // Nur Aufrufe über eine IP-Adresse: Sonst könnte eine fremde Website ihren eigenen Namen auf den Server zeigen
            // lassen und die Seite über den Browser eines Geräts im Heimnetz bedienen (DNS-Rebinding).
            if (!IPAddress.TryParse(context.Request.Host.Host, out _))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
            else if (pfad == "/" || !pfad.HasValue)
            {
                context.Response.Redirect(Seite);
            }
            else if (pfad.Equals(Seite, StringComparison.OrdinalIgnoreCase)
                     || pfad.Equals(Verlauf, StringComparison.OrdinalIgnoreCase)
                     || Dateien.Any(d => pfad.StartsWithSegments(d))
                     || (pfad.Value!.StartsWith("/ffw.", StringComparison.Ordinal) && pfad.Value.EndsWith(".css", StringComparison.Ordinal)))
            {
                context.Items[Merkmal] = true;
                await weiter(context);
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        });
    }
}
