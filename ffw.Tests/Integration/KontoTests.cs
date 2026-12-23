using System.Net;
using ffw.Data;

namespace ffw.Tests.Integration;

/// <summary>Das eigene Passwort ändern.</summary>
[Collection(AnwendungCollection.Name)]
public class KontoTests(AnwendungFixture app)
{
    private const string Neu = "Neues-Passwort-67890";

    private static Task<HttpResponseMessage> AendernAsync(HttpClient client, string aktuell, string neu, string wiederholung)
        => AnwendungFixture.FormularAsync(client, "/konto", "Passwort",
            ("Input.AktuellesPasswort", aktuell), ("Input.NeuesPasswort", neu), ("Input.Wiederholung", wiederholung));

    [Fact]
    public async Task Nach_der_Aenderung_gilt_nur_noch_das_neue_Passwort()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);
        var client = await app.AngemeldeterClientAsync(email);

        var antwort = await AendernAsync(client, AnwendungFixture.Passwort, Neu, Neu);

        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        // Dieses Gerät bleibt angemeldet.
        Assert.Contains("Das Passwort wurde geändert.", await AnwendungFixture.SeitentextAsync(client, "/konto"));
        Assert.Equal(HttpStatusCode.OK, (await app.AnmeldenAsync(app.NeuerClient(), email, AnwendungFixture.Passwort)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await app.AnmeldenAsync(app.NeuerClient(), email, Neu)).StatusCode);
    }

    [Theory]
    [InlineData("Falsches-Passwort-1", Neu, Neu, "Das aktuelle Passwort ist falsch.")]
    [InlineData(AnwendungFixture.Passwort, Neu, "Tippfehler", "Die beiden neuen Passwörter stimmen nicht überein.")]
    [InlineData(AnwendungFixture.Passwort, "kurz", "kurz", "Das Passwort muss mindestens 10 Zeichen lang sein.")]
    [InlineData("", "", "", "Bitte das aktuelle Passwort eingeben.")]
    public async Task Bei_falschen_Eingaben_bleibt_das_alte_Passwort(string aktuell, string neu, string wiederholung, string meldung)
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);

        var antwort = await AendernAsync(await app.AngemeldeterClientAsync(email), aktuell, neu, wiederholung);

        Assert.Equal(HttpStatusCode.OK, antwort.StatusCode);
        Assert.Contains(meldung, WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.Redirect, (await app.AnmeldenAsync(app.NeuerClient(), email, AnwendungFixture.Passwort)).StatusCode);
    }

    [Fact]
    public async Task Ein_geloeschter_Benutzer_wird_abgemeldet()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);
        var client = await app.AngemeldeterClientAsync(email);
        await app.BenutzerAsync(async b => await b.DeleteAsync((await b.FindByEmailAsync(email))!));

        // Das Login-Cookie gilt noch bis zur nächsten Prüfung, die Seite merkt es trotzdem sofort.
        var antwort = await client.GetAsync("/konto");

        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/anmelden")).StatusCode);
    }
}
