using System.Net;
using ffw.Data;
using ffw.Services.Haustechnik;
using static ffw.Tests.WaermepumpeAttrappe;

namespace ffw.Tests.Integration;

/// <summary>Die Haustechnik-Seite über die echten Formulare, mit der <see cref="WaermepumpeAttrappe"/> als Gegenstelle.</summary>
[Collection(AnwendungCollection.Name)]
public class HaustechnikSeiteTests(AnwendungFixture app)
{
    private const string Seite = "/haustechnik";

    private async Task<HttpClient> ClientAsync()
        => await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(Rollen.Haustechnik));

    [Fact]
    public async Task Messwerte_werden_angezeigt()
    {
        app.Waermepumpe.WarmwasserSetzen(33.5f);
        try
        {
            Assert.Contains("33,5 °C", await AnwendungFixture.SeitentextAsync(await ClientAsync(), Seite));
        }
        finally
        {
            app.Waermepumpe.WarmwasserSetzen(32);
        }
    }

    [Fact]
    public async Task Hinweise_an_den_Symbolen_zeigen_die_Strommengen_von_heute()
    {
        var beginn = Tagesverlauf.Grenzen(DateOnly.FromDateTime(Warmwasserplan.Ortszeit(DateTimeOffset.UtcNow))).Beginn;
        await app.DatenbankAsync(db =>
        {
            db.HaustechnikMessungen.AddRange(
                new HaustechnikMessung { Zeit = beginn, ZaehlerPv = 100, ZaehlerBatterieGeladen = 50 },
                new HaustechnikMessung { Zeit = beginn.AddSeconds(1), ZaehlerPv = 112.3, ZaehlerBatterieGeladen = 54.5 });
            return db.SaveChangesAsync();
        });

        var text = await AnwendungFixture.SeitentextAsync(await ClientAsync(), Seite);

        Assert.Contains("aria-label=\"PV-Anlage\"", text);
        Assert.Contains("<span>Heute erzeugt <b>12,3 kWh</b></span>", text);
        Assert.Contains("<span>Heute geladen <b>4,5 kWh</b></span>", text);
    }

    [Fact]
    public async Task Warmwasser_laesst_sich_starten_und_beenden()
    {
        var client = await ClientAsync();

        var antwort = await AnwendungFixture.FormularAsync(client, Seite, "Start");
        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        Assert.Equal(1, (int)app.Waermepumpe[Anforderung]);
        var text = await AnwendungFixture.SeitentextAsync(client, Seite);
        Assert.Contains("Warmwasserladung wurde angefordert.", text);
        Assert.Contains("Die Anforderung endet spätestens in", text);

        await AnwendungFixture.FormularAsync(client, Seite, "Stopp");
        Assert.Equal(0, (int)app.Waermepumpe[Anforderung]);
        Assert.Contains("Anforderung wurde beendet.", await AnwendungFixture.SeitentextAsync(client, Seite));
    }

    [Fact]
    public async Task Temperaturen_des_Hauses_lassen_sich_zu_Hause_einstellen()
    {
        using var client = app.LokalerClient();
        try
        {
            await AnwendungFixture.FormularAsync(client, Seite, "Temperaturen", ("ein", "38"), ("aus", "44"));

            Assert.Contains("Gespeichert: Warmwasser lädt ab 38 °C und bis 44 °C.", await AnwendungFixture.SeitentextAsync(client, Seite));
            Assert.Equal((38, 44), ((int)app.Waermepumpe[Einschalttemperatur], (int)app.Waermepumpe[Ausschalttemperatur]));
        }
        finally
        {
            app.Waermepumpe[Einschalttemperatur] = 37;
            app.Waermepumpe[Ausschalttemperatur] = 42;
        }
    }

    [Theory]
    [InlineData("37", "70")]
    [InlineData("", "")]
    [InlineData("abc", "42")]
    public async Task Unzulaessige_Temperaturen_aendern_nichts(string ein, string aus)
    {
        using var client = app.LokalerClient();

        await AnwendungFixture.FormularAsync(client, Seite, "Temperaturen", ("ein", ein), ("aus", aus));

        Assert.Contains("Es wurde nichts geändert.", await AnwendungFixture.SeitentextAsync(client, Seite));
        Assert.Equal((37, 42), ((int)app.Waermepumpe[Einschalttemperatur], (int)app.Waermepumpe[Ausschalttemperatur]));
    }

    [Fact]
    public async Task Angemeldet_lassen_sich_die_Temperaturen_des_Hauses_nicht_aendern()
    {
        var client = await ClientAsync();

        await AnwendungFixture.FormularAsync(client, Seite, "Temperaturen", ("ein", "38"), ("aus", "44"));

        Assert.Contains("kann man nur zu Hause", await AnwendungFixture.SeitentextAsync(client, Seite));
        Assert.Equal((37, 42), ((int)app.Waermepumpe[Einschalttemperatur], (int)app.Waermepumpe[Ausschalttemperatur]));
    }

    [Fact]
    public async Task Warmwasser_starten_nimmt_die_eigenen_Temperaturen()
    {
        var client = await ClientAsync();
        await AnwendungFixture.FormularAsync(client, Seite, "Zeitplan",
            ("plan", new string('0', 168)), ("name", "Starter"), ("farbe", "lila"), ("ein", "40"), ("aus", "46"));

        await AnwendungFixture.FormularAsync(client, Seite, "Start");
        Assert.Equal((40, 46), ((int)app.Waermepumpe[Einschalttemperatur], (int)app.Waermepumpe[Ausschalttemperatur]));

        await AnwendungFixture.FormularAsync(client, Seite, "Stopp");
        Assert.Equal((37, 42), ((int)app.Waermepumpe[Einschalttemperatur], (int)app.Waermepumpe[Ausschalttemperatur]));
    }

    [Fact]
    public async Task Lehnt_die_Waermepumpe_ab_erscheint_ein_Hinweis()
    {
        var client = await ClientAsync();
        app.Waermepumpe.LehntSchreibenAb = true;
        try
        {
            await AnwendungFixture.FormularAsync(client, Seite, "Stopp");

            Assert.Contains("Die Wärmepumpe hat den Befehl nicht bestätigt.", await AnwendungFixture.SeitentextAsync(client, Seite));
        }
        finally
        {
            app.Waermepumpe.LehntSchreibenAb = false;
        }
    }

    [Fact]
    public async Task Ohne_Zugriff_laesst_sich_nichts_schalten()
    {
        // Ein Admin der Feuerwehr-Website, aber weder in der Gruppe Haustechnik noch der eingetragene Benutzer.
        var client = await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(Rollen.Admin));
        var token = AnwendungFixture.TokenAus(await client.GetStringAsync("/konto"));

        var antwort = await client.PostAsync(Seite + "?handler=Start",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        Assert.Contains("/kein-zugriff", antwort.Headers.Location!.ToString());
        Assert.Equal(0, (int)app.Waermepumpe[Anforderung]);
    }
}
