using ffw.Services.Haustechnik;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static ffw.Tests.WaermepumpeAttrappe;

namespace ffw.Tests.Unit;

/// <summary>Gemeinsames für die Tests der Warmwasserladung gegen die <see cref="WaermepumpeAttrappe"/>.</summary>
public abstract class WarmwasserladungBasis : IDisposable
{
    private readonly TempVerzeichnis _verzeichnis = new();

    protected WaermepumpeAttrappe Pumpe { get; } = new();

    protected HaustechnikEinstellungen Einstellungen { get; }

    protected HaustechnikDienst Dienst { get; }

    protected WarmwasserladungBasis()
    {
        Einstellungen = new HaustechnikEinstellungen
        {
            Speicherpfad = _verzeichnis.Pfad,
            WarmwasserPruefSekunden = 1,
            WarmwasserMaxMinuten = 1,
            Waermepumpe = new GeraetEinstellungen { Host = "127.0.0.1", Port = Pumpe.Port, Register = Register() }
        };
        Dienst = new HaustechnikDienst(Options.Create(Einstellungen), new TestUmgebung(), NullLogger<HaustechnikDienst>.Instance);
    }

    public void Dispose()
    {
        // Beendet auch die Überwachung im Hintergrund.
        Pumpe.LehntSchreibenAb = false;
        Dienst.StopAsync(default).GetAwaiter().GetResult();
        Pumpe.Dispose();
        _verzeichnis.Dispose();
    }

    protected static async Task<bool> WartenAufAsync(Func<bool> bedingung, int sekunden = 15)
    {
        var ende = DateTime.UtcNow.AddSeconds(sekunden);
        while (!bedingung() && DateTime.UtcNow < ende)
        {
            await Task.Delay(50);
        }

        return bedingung();
    }
}

/// <summary>Starten, Überwachen und Beenden der Warmwasserladung, und das Setzen der Temperaturen.</summary>
public sealed class WarmwasserladungTests : WarmwasserladungBasis
{
    private const ushort Heizen = 1, WarmwasserLaden = 4, Abtauen = 8;

    // --- Starten ---

    [Fact]
    public async Task Start_fordert_die_Ladung_genau_einmal_an()
    {
        Assert.Null(await Dienst.WarmwasserStartenAsync(default));
        var hinweis = await Dienst.WarmwasserStartenAsync(default);

        Assert.Contains("läuft bereits", hinweis);
        Assert.Equal(new[] { ((int)Anforderung, 1) }, Pumpe.Geschrieben.ToArray());
        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);
        Assert.Equal(42.0, Dienst.Ladung.Ziel);
    }

    [Fact]
    public async Task Ist_das_Warmwasser_warm_genug_wird_nichts_angefordert()
    {
        Pumpe.WarmwasserSetzen(38);

        var hinweis = await Dienst.WarmwasserStartenAsync(default);

        Assert.Contains("38,0 °C", hinweis);
        Assert.Empty(Pumpe.Geschrieben);
        Assert.Null(Dienst.Ladung);
    }

    [Fact]
    public async Task Ohne_lesbare_Temperatur_wird_nichts_angefordert()
    {
        // So meldet die Wärmepumpe einen Fühler, der nicht angeschlossen ist.
        Pumpe.WarmwasserSetzen(float.NaN);

        var hinweis = await Dienst.WarmwasserStartenAsync(default);

        Assert.Contains("konnten nicht gelesen werden", hinweis);
        Assert.Empty(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Geht_beim_Start_die_Antwort_verloren_wird_die_Anforderung_zurueckgenommen()
    {
        Pumpe.VerliertNaechsteAntwort = true;

        await Assert.ThrowsAnyAsync<IOException>(() => Dienst.WarmwasserStartenAsync(default));

        Assert.Null(Dienst.Ladung);
        Assert.True(await WartenAufAsync(() => Pumpe.Geschrieben.Count == 2));
        Assert.Equal(0, (int)Pumpe[Anforderung]);
    }

    // --- Überwachen ---

    [Fact]
    public async Task Ist_das_Ziel_erreicht_wird_die_Anforderung_zurueckgenommen()
    {
        await Dienst.WarmwasserStartenAsync(default);

        Pumpe.WarmwasserSetzen(42.1f);

        Assert.True(await WartenAufAsync(() => Pumpe[Anforderung] == 0));
        Assert.Equal(Ladezustand.Fertig, Dienst.Ladung!.Zustand);
        Assert.NotNull(Dienst.Ladung.Ende);
    }

    [Fact]
    public async Task Hoert_die_Waermepumpe_von_selbst_auf_ist_die_Ladung_fertig()
    {
        await Dienst.WarmwasserStartenAsync(default);
        Pumpe[Betriebsart] = WarmwasserLaden;
        Assert.True(await WartenAufAsync(() => Dienst.Ladung!.LaedtSeit is not null));

        // Etwas vor dem Ziel wechselt sie zurück zum Heizen, weil ihr eigener Fühler die Zieltemperatur schon misst.
        Pumpe.WarmwasserSetzen(41.5f);
        Pumpe[Betriebsart] = Heizen;

        Assert.True(await WartenAufAsync(() => Pumpe[Anforderung] == 0));
        Assert.Equal(Ladezustand.Fertig, Dienst.Ladung!.Zustand);
    }

    [Fact]
    public async Task Abtauen_unterbricht_die_Ladung_nicht()
    {
        await Dienst.WarmwasserStartenAsync(default);
        Pumpe[Betriebsart] = WarmwasserLaden;
        Assert.True(await WartenAufAsync(() => Dienst.Ladung!.LaedtSeit is not null));

        Pumpe[Betriebsart] = Abtauen;
        await Task.Delay(3500);

        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);
        Assert.Equal(1, (int)Pumpe[Anforderung]);
    }

    // --- Beenden ---

    [Fact]
    public async Task Stopp_nimmt_die_Anforderung_zurueck()
    {
        await Dienst.WarmwasserStartenAsync(default);

        await Dienst.WarmwasserStoppenAsync(default);

        Assert.Equal(0, (int)Pumpe[Anforderung]);
        Assert.Null(Dienst.Ladung);
    }

    [Fact]
    public async Task Scheitert_der_Stopp_laeuft_die_Ueberwachung_weiter()
    {
        await Dienst.WarmwasserStartenAsync(default);
        Pumpe.LehntSchreibenAb = true;

        await Assert.ThrowsAnyAsync<IOException>(() => Dienst.WarmwasserStoppenAsync(default));
        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);

        Pumpe.LehntSchreibenAb = false;
        Pumpe.WarmwasserSetzen(42.1f);
        Assert.True(await WartenAufAsync(() => Pumpe[Anforderung] == 0));
    }

    // --- Temperaturen ---

    [Theory]
    [InlineData(38, 44, Einschalttemperatur, Ausschalttemperatur)]
    [InlineData(44, 47, Ausschalttemperatur, Einschalttemperatur)] // sonst läge die Einschalt- kurz über der Ausschalttemperatur
    public async Task Temperaturen_werden_in_sicherer_Reihenfolge_geschrieben(int ein, int aus, int zuerst, int danach)
    {
        Assert.True(await Dienst.WarmwasserTemperaturenSetzenAsync(ein, aus, default));

        Assert.Equal(new[] { zuerst, danach }, Pumpe.Geschrieben.Select(g => g.Adresse).ToArray());
        Assert.Equal((ein, aus), ((int)Pumpe[Einschalttemperatur], (int)Pumpe[Ausschalttemperatur]));
    }

    [Fact]
    public async Task Unveraenderte_Temperaturen_werden_nicht_geschrieben()
    {
        Assert.True(await Dienst.WarmwasserTemperaturenSetzenAsync(37, 44, default));

        Assert.Equal(new[] { ((int)Ausschalttemperatur, 44) }, Pumpe.Geschrieben.ToArray());
    }

    [Fact]
    public async Task Nicht_uebernommene_Temperaturen_werden_gemeldet()
    {
        Pumpe.IgnoriertSchreiben = true;

        Assert.False(await Dienst.WarmwasserTemperaturenSetzenAsync(38, 44, default));
    }

    [Fact]
    public async Task Unzulaessige_Temperaturen_werden_nie_geschrieben()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => Dienst.WarmwasserTemperaturenSetzenAsync(37, WarmwasserRegeln.AusMax + 1, default));

        Assert.Empty(Pumpe.Geschrieben);
    }

    // --- Lesen ---

    [Fact]
    public async Task Ein_unbekanntes_Register_verhindert_die_anderen_Werte_nicht()
    {
        Pumpe.UnbekannteAdresse = Einschalttemperatur;

        var stand = await Dienst.WaermepumpeAsync(default);

        Assert.Null(stand.Fehler);
        Assert.Equal(new[] { "32 °C", "nicht verfügbar", "42 °C", "0" }, stand.Werte.Select(w => w.Wert).ToArray());
    }

    [Fact]
    public async Task Ein_nicht_erreichbares_Geraet_wird_gemeldet()
    {
        Pumpe.NichtErreichbar = true;

        Assert.Equal("Gerät nicht erreichbar.", (await Dienst.WaermepumpeAsync(default)).Fehler);
    }

    [Fact]
    public async Task Ein_nicht_eingerichtetes_Geraet_wird_gemeldet()
        => Assert.Contains("Noch nicht eingerichtet", (await Dienst.PvAsync(default)).Fehler);
}

/// <summary>
/// Die wichtigste Absicherung: Nach der Höchstdauer endet die Anforderung immer. Kürzer als eine Minute lässt sie sich nicht
/// einstellen, deshalb dauert dieser Test so lange. Als eigene Klasse läuft er neben den anderen her.
/// </summary>
public sealed class WarmwasserHoechstdauerTests : WarmwasserladungBasis
{
    [Fact]
    public async Task Nach_der_Hoechstdauer_wird_die_Anforderung_zurueckgenommen()
    {
        await Dienst.WarmwasserStartenAsync(default);

        Assert.True(await WartenAufAsync(() => Pumpe[Anforderung] == 0, sekunden: 80));
        Assert.Equal(Ladezustand.Zeitlimit, Dienst.Ladung!.Zustand);
        Assert.True(Dienst.Ladung.Ende >= Dienst.Ladung.Bis);
    }
}
