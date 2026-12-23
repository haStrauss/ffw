using ffw.Services.Haustechnik;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ffw.Tests.Unit;

/// <summary>
/// Die Warmwasser-Anforderung (Register 1712) darf nach einem Absturz oder Neustart nicht an der Wärmepumpe hängen bleiben.
/// Statt der echten Wärmepumpe antwortet die <see cref="WaermepumpeAttrappe"/>.
/// </summary>
public sealed class WarmwasserRuecknahmeTests : IDisposable
{
    private readonly TempVerzeichnis _verzeichnis = new();
    private readonly WaermepumpeAttrappe _pumpe = new();

    public void Dispose()
    {
        _pumpe.Dispose();
        _verzeichnis.Dispose();
    }

    private HaustechnikDienst NeuerDienst() => new(
        Options.Create(new HaustechnikEinstellungen
        {
            Speicherpfad = _verzeichnis.Pfad,
            Waermepumpe = new GeraetEinstellungen
            {
                Host = "127.0.0.1",
                Port = _pumpe.Port,
                Register = WaermepumpeAttrappe.Register()
            }
        }),
        new TestUmgebung(),
        NullLogger<HaustechnikDienst>.Instance);

    private async Task<bool> WirdZurueckgenommenAsync()
    {
        for (var i = 0; i < 100 && (_pumpe[WaermepumpeAttrappe.Anforderung] != 0 || _verzeichnis.Dateien().Length > 0); i++)
        {
            await Task.Delay(50);
        }

        return _pumpe[WaermepumpeAttrappe.Anforderung] == 0 && _verzeichnis.Dateien().Length == 0;
    }

    [Fact]
    public async Task Nach_einem_Absturz_nimmt_der_naechste_Start_die_Anforderung_zurueck()
    {
        Assert.Null(await NeuerDienst().WarmwasserStartenAsync(default));
        Assert.Equal(1, (int)_pumpe[WaermepumpeAttrappe.Anforderung]);

        // Kein StopAsync: Die Anwendung ist abgestürzt.
        var danach = NeuerDienst();
        await danach.StartAsync(default);

        Assert.True(await WirdZurueckgenommenAsync());
    }

    [Fact]
    public async Task Gescheiterte_Ruecknahme_beim_Beenden_wird_beim_naechsten_Start_nachgeholt()
    {
        var dienst = NeuerDienst();
        Assert.Null(await dienst.WarmwasserStartenAsync(default));

        _pumpe.LehntSchreibenAb = true;
        await dienst.StopAsync(default);
        Assert.Equal(1, (int)_pumpe[WaermepumpeAttrappe.Anforderung]);

        _pumpe.LehntSchreibenAb = false;
        await NeuerDienst().StartAsync(default);

        Assert.True(await WirdZurueckgenommenAsync());
    }

    [Fact]
    public async Task Ohne_offene_Anforderung_schreibt_der_Start_nichts()
    {
        var dienst = NeuerDienst();
        await dienst.WarmwasserStartenAsync(default);
        await dienst.WarmwasserStoppenAsync(default);

        // Jemand anderes (z. B. am Gerät) fordert Warmwasser an, das geht die Anwendung nichts an.
        _pumpe[WaermepumpeAttrappe.Anforderung] = 1;
        var danach = NeuerDienst();
        await danach.StartAsync(default);
        await Task.Delay(300);
        await danach.StopAsync(default);

        Assert.Equal(1, (int)_pumpe[WaermepumpeAttrappe.Anforderung]);
    }
}
