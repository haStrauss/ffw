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
    [InlineData("ich@example.org", "Ich@Example.org", true)]
    [InlineData("andere@example.org", "ich@example.org", false)]
    [InlineData("ich@example.org", "", false)]
    [InlineData(null, null, false)]
    public void Zugriff_nur_fuer_die_konfigurierte_Adresse(string? name, string? konfiguriert, bool erwartet)
        => Assert.Equal(erwartet, HaustechnikZugriff.Erlaubt(name, konfiguriert));
}
