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

    // --- Temperaturen eines anderen Zeitplans ---

    private static readonly Ladetemperaturen Anna = new(40, 46);

    private (int, int) Eingestellt => (_pumpe[WaermepumpeAttrappe.Einschalttemperatur], _pumpe[WaermepumpeAttrappe.Ausschalttemperatur]);

    [Fact]
    public async Task Nach_einem_Absturz_bekommt_das_Haus_seine_Temperaturen_zurueck()
    {
        Assert.Null(await NeuerDienst().WarmwasserStartenAsync(default, Anna));
        Assert.Equal((40, 46), Eingestellt);

        await NeuerDienst().StartAsync(default);

        Assert.True(await WirdZurueckgenommenAsync());
        Assert.Equal((37, 42), Eingestellt);
    }

    [Fact]
    public async Task Beenden_stellt_die_Temperaturen_des_Hauses_wieder_her()
    {
        var dienst = NeuerDienst();
        await dienst.WarmwasserStartenAsync(default, Anna);

        await dienst.StopAsync(default);

        Assert.Equal((37, 42), Eingestellt);
        Assert.Empty(_verzeichnis.Dateien());
    }

    [Fact]
    public async Task Neue_Temperaturen_fuer_das_Haus_gelten_erst_nach_der_Ladung_eines_anderen()
    {
        var dienst = NeuerDienst();
        await dienst.WarmwasserStartenAsync(default, Anna);

        Assert.True(await dienst.WarmwasserTemperaturenSetzenAsync(38, 44, default));
        Assert.Equal((40, 46), Eingestellt);

        await dienst.WarmwasserStoppenAsync(default);
        Assert.Equal((38, 44), Eingestellt);
    }

    [Fact]
    public async Task Uebernimmt_die_Waermepumpe_die_Temperaturen_nicht_wird_nichts_angefordert()
    {
        _pumpe.IgnoriertSchreiben = true;

        await Assert.ThrowsAnyAsync<IOException>(() => NeuerDienst().WarmwasserStartenAsync(default, Anna));

        Assert.DoesNotContain(_pumpe.Geschrieben, g => g.Adresse == WaermepumpeAttrappe.Anforderung);
        Assert.True(await WirdZurueckgenommenAsync());
        Assert.Equal((37, 42), Eingestellt);
    }

    [Fact]
    public async Task Unzulaessige_Temperaturen_werden_auch_fuer_eine_Ladung_nie_geschrieben()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => NeuerDienst().WarmwasserStartenAsync(default, new(40, 60)));

        Assert.Empty(_pumpe.Geschrieben);
    }
}
