using ffw.Pages;
using ffw.Services.Haustechnik;

namespace ffw.Tests.Unit;

public class HaustechnikTests
{
    [Fact]
    public void Float_mit_niederwertigem_Wort_zuerst()
    {
        var register = new RegisterEinstellung { Typ = "float", Einheit = "°C" };

        // 21,5 = 0x41AC0000
        Assert.Equal("21,5 °C", HaustechnikDienst.Formatieren(register, [0x0000, 0x41AC]));
    }

    [Fact]
    public void Ein_nicht_angeschlossener_Fuehler_ist_nicht_verfuegbar()
    {
        var register = new RegisterEinstellung { Typ = "float", Einheit = "°C" };

        // NaN = 0x7FC00000
        Assert.Equal("nicht verfügbar", HaustechnikDienst.Formatieren(register, [0x0000, 0x7FC0]));
    }

    [Fact]
    public void Leistung_in_kW_wird_in_Watt_umgerechnet()
    {
        var register = new RegisterEinstellung { Typ = "float", Einheit = "W", Faktor = 1000 };

        // 1,5 = 0x3FC00000
        Assert.Equal(1500, HaustechnikDienst.Umrechnen(register, [0x0000, 0x3FC0]));
    }

    [Fact]
    public void Negative_Zahl_mit_Faktor()
    {
        var register = new RegisterEinstellung { Typ = "int16", Faktor = 0.1 };

        Assert.Equal("-1,5", HaustechnikDienst.Formatieren(register, [unchecked((ushort)-15)]));
    }

    [Theory]
    [InlineData(-1850.0, "↑ 1850 W", "lädt")]
    [InlineData(640.0, "↓ 640 W", "entlädt")]
    [InlineData(0.0, "0 W", "")]
    [InlineData(null, "–", "")]
    public void Batteriefluss_zeigt_Richtung_und_Leistung(double? leistung, string text, string richtung)
        => Assert.Equal((text, richtung), HaustechnikModel.Batteriefluss(leistung));

    [Theory]
    [InlineData(32.2, 37, true)]
    [InlineData(37, 37, false)]
    [InlineData(41, 37, false)]
    public void Ladung_startet_nur_unter_der_Einschalttemperatur(double temperatur, double ein, bool startet)
        => Assert.Equal(startet, WarmwasserRegeln.StartHindernis(temperatur, ein) is null);

    [Theory]
    [InlineData(37, 42, true)]
    [InlineData(42, 42, false)]
    [InlineData(41, 42, false)]
    [InlineData(30, 32, true)]
    [InlineData(29, 42, false)]
    [InlineData(46, 48, true)]
    [InlineData(40, 49, false)]
    public void Temperaturen_werden_geprueft(int ein, int aus, bool gueltig)
        => Assert.Equal(gueltig, WarmwasserRegeln.EingabeFehler(ein, aus) is null);

    [Fact]
    public void Restdauer_folgt_aus_dem_bisherigen_Anstieg()
    {
        var start = DateTimeOffset.UnixEpoch;
        var ladung = new Warmwasserladung(Guid.Empty, start, start.AddHours(1), 32, 32, 42);
        Assert.Null(ladung.Restdauer(start.AddMinutes(5)));

        ladung = ladung with { Temperatur = 37 };
        Assert.Equal(0.5, ladung.Anteil);
        Assert.Equal(TimeSpan.FromMinutes(20), ladung.Restdauer(start.AddMinutes(20)));
    }

    [Theory]
    [InlineData("ich@example.org", "Ich@Example.org", true)]
    [InlineData("andere@example.org", "ich@example.org", false)]
    [InlineData("ich@example.org", "", false)]
    [InlineData(null, null, false)]
    public void Zugriff_nur_fuer_die_konfigurierte_Adresse(string? name, string? konfiguriert, bool erwartet)
        => Assert.Equal(erwartet, HaustechnikZugriff.Erlaubt(name, konfiguriert));
}
