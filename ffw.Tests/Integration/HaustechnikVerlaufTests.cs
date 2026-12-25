using ffw.Data;
using ffw.Services.Haustechnik;

namespace ffw.Tests.Integration;

/// <summary>Der Tab "Verlauf" der Haustechnik mit Messungen aus der Datenbank.</summary>
[Collection(AnwendungCollection.Name)]
public class HaustechnikVerlaufTests(AnwendungFixture app)
{
    private const string Seite = "/haustechnik/verlauf";

    [Fact]
    public async Task Zeigt_Summen_und_Zeitverlauf_des_gewaehlten_Tages()
    {
        var beginn = Tagesverlauf.Grenzen(new(2026, 2, 10)).Beginn;
        await app.DatenbankAsync(db =>
        {
            // Die letzte Messung am Tag davor und die erste danach dürfen nicht mitzählen.
            db.HaustechnikMessungen.AddRange(Enumerable.Range(-1, 1442).Select(minute => new HaustechnikMessung
            {
                Zeit = beginn.AddMinutes(minute),
                Betriebsart = minute is < 0 or >= 1440 or (>= 600 and < 695) ? 4 : 0,
                Verbrauch = 500,
                ZaehlerPv = minute < 0 ? 0 : minute >= 1440 ? 9999 : 100 + minute / 1439.0 * 12.3
            }));
            return db.SaveChangesAsync();
        });
        using var client = app.LokalerClient();

        var text = await AnwendungFixture.SeitentextAsync(client, Seite + "?tag=2026-02-10");

        Assert.Contains("Dienstag, 10. Februar 2026", text);
        Assert.Contains("<dt>Warmwasser</dt><dd>1 Std. 35 Min.</dd>", text);
        Assert.Contains("<dt>PV-Erzeugung</dt><dd>12,3 kWh</dd>", text);
        Assert.Contains("<dt>Verbrauch gesamt</dt><dd>12,0 kWh</dd>", text);
        Assert.Contains("[600,695,4]", text);
        Assert.DoesNotContain("Aufzeichnung.", text);
        Assert.DoesNotContain("id=\"ht-stand\"", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?tag=unsinn")]
    [InlineData("?tag=2999-01-01")]
    public async Task Ohne_gueltigen_Tag_gilt_heute(string abfrage)
    {
        using var client = app.LokalerClient();

        var text = await AnwendungFixture.SeitentextAsync(client, Seite + abfrage);

        // Mit diesem Feld aktualisiert sich die Seite, vergangene Tage ändern sich nicht mehr.
        Assert.Contains("(bis jetzt)", text);
        Assert.Contains("id=\"ht-stand\"", text);
    }

    [Fact]
    public async Task Beide_Tabs_verweisen_aufeinander()
    {
        using var client = app.LokalerClient();

        Assert.Contains("href=\"/haustechnik/verlauf\"", await client.GetStringAsync("/haustechnik"));
        Assert.Contains("href=\"/haustechnik\"", await client.GetStringAsync(Seite));
    }
}
