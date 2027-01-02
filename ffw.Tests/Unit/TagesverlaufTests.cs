using System.Text.Json;
using ffw.Data;
using ffw.Services.Haustechnik;

namespace ffw.Tests.Unit;

public class TagesverlaufTests
{
    private static readonly DateOnly Tag = new(2026, 1, 20);
    private static readonly DateTimeOffset Beginn = Tagesverlauf.Grenzen(Tag).Beginn;
    private static readonly DateTimeOffset Danach = Beginn.AddDays(2);

    /// <summary>Messungen im Takt der Aufzeichnung, von und bis in Stunden ab Mitternacht.</summary>
    private static IEnumerable<HaustechnikMessung> Messungen(double von, double bis, Action<HaustechnikMessung, double> werte)
    {
        var proStunde = TimeSpan.FromHours(1) / HaustechnikAufzeichnung.Abstand;
        return Enumerable.Range((int)Math.Round(von * proStunde), (int)Math.Round((bis - von) * proStunde)).Select(i =>
        {
            var messung = new HaustechnikMessung { Zeit = Beginn + i * HaustechnikAufzeichnung.Abstand };
            werte(messung, i / proStunde);
            return messung;
        });
    }

    private static IEnumerable<HaustechnikMessung> Betrieb(double von, double bis, int art)
        => Messungen(von, bis, (m, _) => m.Betriebsart = art);

    [Fact]
    public void Laufzeiten_werden_je_Betriebsart_summiert()
    {
        var verlauf = new Tagesverlauf(Tag,
            [.. Betrieb(0, 6, 0), .. Betrieb(6, 8, 1), .. Betrieb(8, 8.1, 8), .. Betrieb(8.1, 9, 1), .. Betrieb(9, 15, 0), .. Betrieb(15, 15.5, 4), .. Betrieb(15.5, 24, 0)],
            Danach);

        Assert.Equal(TimeSpan.FromMinutes(174), verlauf.Summen.Waermespeicher);
        Assert.Equal(TimeSpan.FromMinutes(30), verlauf.Summen.Warmwasser);
        Assert.Equal(TimeSpan.FromMinutes(6), verlauf.Summen.Abtauen);
        Assert.Equal(TimeSpan.FromMinutes(210), verlauf.Summen.Laufzeit);
        Assert.Equal(TimeSpan.Zero, verlauf.Summen.WaermepumpeFehlt);
        Assert.Equal((480, 486, 8), verlauf.Abschnitte()[2]);
        Assert.Equal(7, verlauf.Abschnitte().Count);
    }

    [Fact]
    public void Eine_Luecke_zaehlt_nicht_als_Laufzeit()
    {
        var verlauf = new Tagesverlauf(Tag, [.. Betrieb(0, 1, 1), .. Betrieb(5, 6, 1)], Beginn.AddHours(6));

        Assert.Equal(TimeSpan.FromHours(2), verlauf.Summen.Laufzeit);
        Assert.Equal(TimeSpan.FromHours(4), verlauf.Summen.WaermepumpeFehlt);
        Assert.Equal(2, verlauf.Abschnitte().Count);
    }

    [Fact]
    public void Energie_kommt_aus_den_Zaehlern_auch_ueber_eine_Luecke()
    {
        static void Werte(HaustechnikMessung m, double stunde)
        {
            m.PvLeistung = 0;
            m.ZaehlerPv = 1000 + stunde;
        }

        var verlauf = new Tagesverlauf(Tag, [.. Messungen(0, 1, Werte), .. Messungen(20, 21, Werte)], Danach);

        Assert.Equal(21, verlauf.Summen.PvErzeugung!.Value, 1);
    }

    [Fact]
    public void Ein_Aussetzer_des_Zaehlers_verfaelscht_die_Summe_nicht()
    {
        // Der Wechselrichter meldet am Anfang und am Ende des Tages einmal 0.
        var verlauf = new Tagesverlauf(Tag,
            [.. Messungen(0, 24, (m, stunde) => m.ZaehlerPv = m.Zeit == Beginn || stunde > 23.99 ? 0 : 12000 + stunde)], Danach);

        Assert.Equal(24, verlauf.Summen.PvErzeugung!.Value, 0);
    }

    [Fact]
    public void Strom_aus_einer_Luecke_ueber_Mitternacht_verteilt_sich_auf_beide_Tage()
    {
        // Der Zähler läuft gleichmäßig mit 1 kWh pro Stunde, von 21 bis 6 Uhr fehlt die Aufzeichnung.
        static void Werte(HaustechnikMessung m, double stunde) => m.ZaehlerBezug = 2000 + stunde;
        List<HaustechnikMessung> erster = [.. Messungen(0, 21, Werte)], zweiter = [.. Messungen(30, 48, Werte)];

        var vorher = new Tagesverlauf(Tag, erster, Danach, danach: zweiter[0]);
        var nachher = new Tagesverlauf(Tag.AddDays(1), zweiter, Danach, davor: erster[^1]);

        Assert.Equal(24, vorher.Summen.Netzbezug!.Value, 1);
        Assert.Equal(24, nachher.Summen.Netzbezug!.Value, 1);
    }

    [Fact]
    public void Nach_einem_Tausch_des_Zaehlers_zaehlt_nur_der_neue()
    {
        // Getauscht wurde in der Nacht, der neue Zähler beginnt um 6 Uhr bei 1 kWh.
        var verlauf = new Tagesverlauf(Tag, [.. Messungen(6, 24, (m, stunde) => m.ZaehlerPv = stunde - 5)], Danach,
            davor: new() { Zeit = Beginn.AddHours(-6), ZaehlerPv = 9000 });

        Assert.Equal(18, verlauf.Summen.PvErzeugung!.Value, 1);
    }

    [Fact]
    public void Ohne_Zaehler_wird_die_Leistung_nach_Richtung_summiert()
    {
        var verlauf = new Tagesverlauf(Tag,
            [.. Messungen(0, 12, (m, _) => (m.NetzLeistung, m.BatterieLeistung) = (500, 200)),
             .. Messungen(12, 24, (m, _) => (m.NetzLeistung, m.BatterieLeistung) = (-1000, -300))],
            Danach);

        Assert.Equal(6, verlauf.Summen.Netzbezug!.Value, 3);
        Assert.Equal(12, verlauf.Summen.Einspeisung!.Value, 3);
        Assert.Equal(2.4, verlauf.Summen.BatterieEntladen!.Value, 3);
        Assert.Equal(3.6, verlauf.Summen.BatterieGeladen!.Value, 3);
        Assert.Null(verlauf.Summen.PvErzeugung);
    }

    [Fact]
    public void Verbrauch_des_Hauses_ist_ohne_Waermepumpe()
    {
        var verlauf = new Tagesverlauf(Tag, [.. Messungen(0, 24, (m, _) => (m.Verbrauch, m.WaermepumpeLeistung) = (1500, 1000))], Danach);

        Assert.Equal(12, verlauf.Summen.VerbrauchHaus!.Value, 3);
        Assert.Null(new Tagessummen { Verbrauch = 5 }.VerbrauchHaus);
    }

    [Theory]
    [InlineData("2026-01-20", 24)]
    [InlineData("2026-03-29", 23)]
    [InlineData("2026-10-25", 25)]
    public void Der_Tag_geht_auch_bei_der_Zeitumstellung_von_Mitternacht_bis_Mitternacht(string tag, int stunden)
    {
        var datum = DateOnly.ParseExact(tag, "yyyy-MM-dd");
        var (beginn, ende) = Tagesverlauf.Grenzen(datum);
        using var daten = JsonDocument.Parse(new Tagesverlauf(datum, [new() { Zeit = beginn, PvLeistung = 1500 }], ende).DiagrammJson);

        Assert.Equal(TimeSpan.FromHours(stunden), ende - beginn);
        Assert.Equal(stunden * 60, daten.RootElement.GetProperty("laenge").GetInt32());
        Assert.Equal(stunden * 12, daten.RootElement.GetProperty("pv").GetArrayLength());
        Assert.Equal(1.5, daten.RootElement.GetProperty("pv")[0].GetDouble());
        Assert.Equal(JsonValueKind.Null, daten.RootElement.GetProperty("pv")[1].ValueKind);
    }
}
