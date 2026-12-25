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
