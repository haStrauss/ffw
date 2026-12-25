using ffw.Services.Haustechnik;

namespace ffw.Tests.Unit;

public class HaustechnikAufzeichnungTests
{
    private static Messwert Wert(string schluessel, double? zahl) => new("", "", zahl, new() { Schluessel = schluessel });

    [Fact]
    public void Werte_werden_ueber_die_Kennung_zugeordnet()
    {
        var messung = HaustechnikAufzeichnung.Messung(DateTimeOffset.UnixEpoch,
            [Wert("betriebsart", 8), Wert("netz", -1200), Wert("batterie-leistung", -800), Wert("zaehler-bezug", 1234.5)]);

        Assert.NotNull(messung);
        Assert.Equal(DateTimeOffset.UnixEpoch, messung.Zeit);
        Assert.Equal(8, messung.Betriebsart);
        Assert.Equal(-1200, messung.NetzLeistung);
        Assert.Equal(-800, messung.BatterieLeistung);
        Assert.Equal(1234.5, messung.ZaehlerBezug);
        Assert.Null(messung.PvLeistung);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(double.NaN)]
    [InlineData((double)int.MaxValue)]
    [InlineData(int.MaxValue * 0.1)]
    public void Fehlende_Werte_bleiben_leer(double? zahl)
    {
        var messung = HaustechnikAufzeichnung.Messung(DateTimeOffset.UnixEpoch, [Wert("netz", zahl), Wert("pv", 0)]);

        Assert.NotNull(messung);
        Assert.Null(messung.NetzLeistung);
        Assert.Equal(0, messung.PvLeistung);
    }

    [Fact]
    public void Ohne_einen_einzigen_Wert_gibt_es_keine_Messung()
        => Assert.Null(HaustechnikAufzeichnung.Messung(DateTimeOffset.UnixEpoch, [Wert("netz", null)]));
}
