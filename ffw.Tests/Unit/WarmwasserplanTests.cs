using ffw.Services.Haustechnik;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static ffw.Tests.WaermepumpeAttrappe;

namespace ffw.Tests.Unit;

/// <summary>Der Wochenplan selbst: welche Stunde geplant ist, in deutscher Ortszeit.</summary>
public class WarmwasserplanTests
{
    /// <summary>Ein Plan, in dem nur diese Stunden (Tag ab Montag = 0, Stunde) geplant sind.</summary>
    internal static Warmwasserplan Plan(params (int Tag, int Stunde)[] stunden)
    {
        var felder = new string('0', Warmwasserplan.Felder).ToCharArray();
        foreach (var (tag, stunde) in stunden)
        {
            felder[tag * Warmwasserplan.Stunden + stunde] = '1';
        }

        return Warmwasserplan.Lesen(new string(felder))!;
    }

    internal static Warmwasserplan Immer { get; } = Warmwasserplan.Lesen(new string('1', Warmwasserplan.Felder))!;

    [Theory]
    [InlineData("2026-12-24T08:59:59Z", false)] // Winterzeit: 9:59 Uhr
    [InlineData("2026-12-24T09:00:00Z", true)]
    [InlineData("2026-12-24T09:59:59Z", true)]
    [InlineData("2026-12-24T10:00:00Z", false)]
    [InlineData("2026-12-25T09:30:00Z", false)] // Freitag
    [InlineData("2026-07-02T08:30:00Z", true)] // Sommerzeit: 10:30 Uhr
    [InlineData("2026-07-02T09:30:00Z", false)]
    public void Geplant_wird_nach_deutscher_Uhrzeit(string zeit, bool geplant)
    {
        var ortszeit = Warmwasserplan.Ortszeit(DateTimeOffset.Parse(zeit, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(geplant, Plan((3, 10)).Geplant(ortszeit));
    }

    [Theory]
    [InlineData(20, 6, 6)] // Sonntag ist der letzte Tag
    [InlineData(21, 0, 0)]
    public void Die_Woche_beginnt_am_Montag(int dezember, int stunde, int tag)
        => Assert.True(Plan((tag, stunde)).Geplant(new DateTime(2026, 12, dezember, stunde, 15, 0)));

    [Fact]
    public void Naechster_Wechsel_ist_Beginn_oder_Ende_des_Zeitfensters()
    {
        var plan = Plan((3, 10), (3, 11), (3, 12));

        Assert.Equal(new DateTime(2026, 12, 24, 13, 0, 0), plan.NaechsterWechsel(new DateTime(2026, 12, 24, 10, 20, 0)));
        Assert.Equal(new DateTime(2026, 12, 31, 10, 0, 0), plan.NaechsterWechsel(new DateTime(2026, 12, 24, 13, 20, 0)));
        Assert.Null(Warmwasserplan.Leer.NaechsterWechsel(new DateTime(2026, 12, 24)));
        Assert.Null(Immer.NaechsterWechsel(new DateTime(2026, 12, 24)));
    }

    [Fact]
    public void Nur_vollstaendige_Plaene_werden_gelesen()
    {
        Assert.Null(Warmwasserplan.Lesen(null));
        Assert.Null(Warmwasserplan.Lesen(new string('1', Warmwasserplan.Felder - 1)));
        Assert.Null(Warmwasserplan.Lesen(new string('2', Warmwasserplan.Felder)));
        Assert.Equal(Immer.ToString(), Warmwasserplan.Lesen(Immer.ToString())!.ToString());
    }

    [Theory]
    [InlineData(36.6, false)]
    [InlineData(36.5, true)]
    [InlineData(30, true)]
    public void Zu_kalt_ist_es_ab_einem_halben_Grad_unter_der_Einschalttemperatur(double temperatur, bool zuKalt)
        => Assert.Equal(zuKalt, WarmwasserRegeln.ZuKalt(temperatur, 37));
}

/// <summary>Wann der Zeitplan eine Ladung startet. Die Uhrzeit geben die Tests vor, statt zehn Minuten zu warten.</summary>
public sealed class WarmwasserplanDienstTests : WarmwasserladungBasis
{
    private const ushort WarmwasserLaden = 4;

    // Donnerstag, 10 Uhr in Deutschland.
    private static readonly DateTimeOffset ZehnUhr = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly SpeicherAttrappe _speicher = new();
    private readonly WarmwasserplanDienst _zeitplan;

    public WarmwasserplanDienstTests()
    {
        _zeitplan = NeuerZeitplan();
        _zeitplan.SpeichernAsync(WarmwasserplanTests.Plan((3, 10), (3, 11)), default).GetAwaiter().GetResult();
    }

    /// <summary>Merkt sich den Plan statt der Datenbank.</summary>
    private sealed class SpeicherAttrappe : IWarmwasserProfilSpeicher
    {
        public bool Kaputt { get; set; }

        private Warmwasserplan Plan { get; set; } = Warmwasserplan.Leer;

        public Task<Warmwasserplan> HausplanLadenAsync(CancellationToken ct) => Task.FromResult(Plan);

        public Task HausplanSpeichernAsync(Warmwasserplan plan, CancellationToken ct)
        {
            if (Kaputt)
            {
                throw new InvalidOperationException("Datenbank nicht erreichbar");
            }

            Plan = plan;
            return Task.CompletedTask;
        }
    }


    private WarmwasserplanDienst NeuerZeitplan() => new(
        Dienst, _speicher, Options.Create(Einstellungen), NullLogger<WarmwasserplanDienst>.Instance);

    /// <summary>Prüft jede Minute, von der ersten bis zur letzten angegebenen Minute nach 10 Uhr.</summary>
    private async Task PruefenAsync(int von, int bis)
    {
        for (var minute = von; minute <= bis; minute++)
        {
            await _zeitplan.PruefenAsync(ZehnUhr.AddMinutes(minute), default);
        }
    }

    [Fact]
    public async Task Nach_zehn_Minuten_zu_kaltem_Wasser_startet_die_Ladung()
    {
        Pumpe.WarmwasserSetzen(36.5f);

        await PruefenAsync(0, 9);
        Assert.Empty(Pumpe.Geschrieben);
        Assert.Equal(ZehnUhr, _zeitplan.Stand(ZehnUhr.AddMinutes(9)).ZuKaltSeit);

        await PruefenAsync(10, 10);
        Assert.Equal(new[] { ((int)Anforderung, 1) }, Pumpe.Geschrieben.ToArray());
        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);
    }

    [Fact]
    public async Task Knapp_unter_der_Einschalttemperatur_startet_nichts()
    {
        Pumpe.WarmwasserSetzen(36.6f);

        await PruefenAsync(0, 60);

        Assert.Empty(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Wird_es_zwischendurch_warm_genug_beginnen_die_zehn_Minuten_von_vorn()
    {
        await PruefenAsync(0, 8);
        Pumpe.WarmwasserSetzen(37);
        await PruefenAsync(9, 9);
        Pumpe.WarmwasserSetzen(36);

        await PruefenAsync(10, 19);
        Assert.Empty(Pumpe.Geschrieben);

        await PruefenAsync(20, 20);
        Assert.Single(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Ausserhalb_der_geplanten_Stunden_startet_nichts_und_zaehlt_nichts()
    {
        await PruefenAsync(-30, -1);
        Assert.Null(_zeitplan.Stand(ZehnUhr).ZuKaltSeit);

        // Erst ab Beginn des Zeitfensters zählen die zehn Minuten.
        await PruefenAsync(0, 9);
        Assert.Empty(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Am_Ende_des_Zeitfensters_wird_nicht_mehr_gestartet()
    {
        // Zwei Stunden am Stück sind geplant, zwischen ihnen zählen die Minuten weiter, danach nicht.
        await PruefenAsync(111, 130);

        Assert.Empty(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Ein_Aussetzer_unterbricht_die_Messung_nicht_eine_lange_Luecke_schon()
    {
        await PruefenAsync(0, 4);
        Pumpe.WarmwasserSetzen(float.NaN);
        await PruefenAsync(5, 5);
        Pumpe.WarmwasserSetzen(32);
        await PruefenAsync(6, 6);
        Assert.Equal(ZehnUhr, _zeitplan.Stand(ZehnUhr.AddMinutes(6)).ZuKaltSeit);

        Pumpe.WarmwasserSetzen(float.NaN);
        await PruefenAsync(7, 10);
        Assert.Empty(Pumpe.Geschrieben);
        Pumpe.WarmwasserSetzen(32);
        await PruefenAsync(11, 11);
        Assert.Empty(Pumpe.Geschrieben);
        Assert.Equal(ZehnUhr.AddMinutes(11), _zeitplan.Stand(ZehnUhr.AddMinutes(11)).ZuKaltSeit);
    }

    [Fact]
    public async Task Laedt_die_Waermepumpe_schon_von_selbst_wird_nichts_angefordert()
    {
        Pumpe[Betriebsart] = WarmwasserLaden;

        await PruefenAsync(0, 30);

        Assert.Empty(Pumpe.Geschrieben);
    }

    [Fact]
    public async Task Nach_einer_von_Hand_beendeten_Ladung_macht_der_Zeitplan_Pause()
    {
        await _zeitplan.SpeichernAsync(WarmwasserplanTests.Immer, default);
        await Dienst.WarmwasserStartenAsync(default);
        await Dienst.WarmwasserStoppenAsync(default);
        var ende = Dienst.ZuletztBeendet!.Value;

        for (var minute = 0; minute < 60; minute++)
        {
            await _zeitplan.PruefenAsync(ende.AddMinutes(minute), default);
        }

        Assert.Equal(2, Pumpe.Geschrieben.Count); // nur Start und Stopp von Hand
        Assert.Equal(ende + WarmwasserRegeln.PlanPause, _zeitplan.Stand(ende).PauseBis);

        for (var minute = 60; minute <= 70; minute++)
        {
            await _zeitplan.PruefenAsync(ende.AddMinutes(minute), default);
        }

        Assert.Equal(3, Pumpe.Geschrieben.Count);
    }

    [Fact]
    public async Task Eine_fertige_Ladung_loest_die_Pause_aus()
    {
        await PruefenAsync(0, 10);
        Assert.Null(Dienst.ZuletztBeendet);

        Pumpe.WarmwasserSetzen(42.1f);

        Assert.True(await WartenAufAsync(() => Dienst.ZuletztBeendet is not null));
    }

    [Fact]
    public async Task Bestaetigt_die_Waermepumpe_nicht_wird_es_zehn_Minuten_spaeter_wieder_versucht()
    {
        Pumpe.LehntSchreibenAb = true;
        await PruefenAsync(0, 10);
        Assert.Null(Dienst.Ladung);

        Pumpe.LehntSchreibenAb = false;
        await PruefenAsync(11, 20);
        Assert.Null(Dienst.Ladung);

        await PruefenAsync(21, 21);
        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);
    }

    [Fact]
    public async Task Der_Plan_uebersteht_einen_Neustart()
    {
        using var danach = NeuerZeitplan();
        await danach.StartAsync(default);

        Assert.Equal(_zeitplan.Stand(ZehnUhr).Plan.ToString(), danach.Stand(ZehnUhr).Plan.ToString());
        await danach.StopAsync(default);
    }

    [Fact]
    public async Task Scheitert_das_Speichern_gilt_der_alte_Plan_weiter()
    {
        var bisher = _zeitplan.Stand(ZehnUhr).Plan;
        _speicher.Kaputt = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _zeitplan.SpeichernAsync(WarmwasserplanTests.Immer, default));

        Assert.Equal(bisher.ToString(), _zeitplan.Stand(ZehnUhr).Plan.ToString());
    }
}
