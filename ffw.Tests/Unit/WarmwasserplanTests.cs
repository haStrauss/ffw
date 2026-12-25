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
    public void Vereinigt_enthaelt_alle_Stunden()
        => Assert.Equal(Plan((0, 5), (3, 10), (6, 23)).ToString(), Warmwasserplan.Vereinigt([Plan((0, 5), (3, 10)), Plan((3, 10), (6, 23))]).ToString());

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

        public volatile bool LadenKaputt;

        /// <summary>Zeitpläne anderer Benutzer.</summary>
        public List<Zeitplanprofil> Andere { get; } = [];

        private Warmwasserplan Plan { get; set; } = Warmwasserplan.Leer;

        public Task<IReadOnlyList<Zeitplanprofil>> LadenAsync(CancellationToken ct)
            => LadenKaputt
                ? throw new InvalidOperationException("Datenbank nicht erreichbar")
                : Task.FromResult<IReadOnlyList<Zeitplanprofil>>([Zeitplanprofil.Haus(Plan), .. Andere]);

        public Task SpeichernAsync(Zeitplanprofil profil, CancellationToken ct)
        {
            if (Kaputt)
            {
                throw new InvalidOperationException("Datenbank nicht erreichbar");
            }

            if (profil.BenutzerId is null)
            {
                Plan = profil.Plan;
            }
            else
            {
                Andere.RemoveAll(p => p.BenutzerId == profil.BenutzerId);
                Andere.Add(profil);
            }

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
    public async Task Im_Betrieb_wird_regelmaessig_geprueft_auch_wenn_die_Datenbank_ausfaellt()
    {
        await _zeitplan.SpeichernAsync(Warmwasserplan.Lesen(new string('1', Warmwasserplan.Felder))!, default);
        bool ZuKalt() => _zeitplan.Stand(DateTimeOffset.UtcNow).ZuKaltSeit is not null;

        await _zeitplan.StartAsync(default);
        try
        {
            Assert.True(await WartenAufAsync(ZuKalt));

            _speicher.LadenKaputt = true;
            Pumpe.WarmwasserSetzen(45);
            Assert.True(await WartenAufAsync(() => !ZuKalt()));

            // Danach werden auch Änderungen an den Zeitplänen wieder übernommen.
            _speicher.LadenKaputt = false;
            await _speicher.SpeichernAsync(new("anna", "Anna", "blau", Warmwasserplan.Leer, new(38, 44)), default);
            Assert.True(await WartenAufAsync(() => _zeitplan.Profil("anna") is not null));
        }
        finally
        {
            await _zeitplan.StopAsync(default);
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

        Assert.Equal(_zeitplan.Profil(null)!.Plan.ToString(), danach.Profil(null)!.Plan.ToString());
        await danach.StopAsync(default);
    }

    [Fact]
    public async Task Scheitert_das_Speichern_gilt_der_alte_Plan_weiter()
    {
        var bisher = _zeitplan.Profil(null)!.Plan;
        _speicher.Kaputt = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _zeitplan.SpeichernAsync(WarmwasserplanTests.Immer, default));

        Assert.Equal(bisher.ToString(), _zeitplan.Profil(null)!.Plan.ToString());
    }

    // --- Mehrere Zeitpläne ---

    private async Task LadenAsync(params Zeitplanprofil[] andere)
    {
        _speicher.Andere.AddRange(andere);
        await _zeitplan.LadenAsync(default);
    }

    private static Zeitplanprofil Profil(string name, int ab, int bis, params int[] stunden)
        => new(name, name, name, WarmwasserplanTests.Plan(stunden.Select(s => (3, s)).ToArray()), new(ab, bis));

    [Fact]
    public async Task Allein_gelten_die_Temperaturen_des_Benutzers_danach_wieder_die_des_Hauses()
    {
        await LadenAsync(Profil("Anna", 40, 46, 14));
        Pumpe.WarmwasserSetzen(39); // für das Haus warm genug, für Anna nicht

        await PruefenAsync(0, 119);
        Assert.Empty(Pumpe.Geschrieben);

        await PruefenAsync(240, 250);
        Assert.Equal(new[] { ((int)Einschalttemperatur, 40), (Ausschalttemperatur, 46), (Anforderung, 1) }, Pumpe.Geschrieben.ToArray());
        Assert.Equal(46.0, Dienst.Ladung!.Ziel);

        Pumpe.WarmwasserSetzen(46.1f);
        Assert.True(await WartenAufAsync(() => Dienst.Grundwerte is null));
        Assert.Equal((37, 42, 0), ((int)Pumpe[Einschalttemperatur], (int)Pumpe[Ausschalttemperatur], (int)Pumpe[Anforderung]));
    }

    [Fact]
    public async Task Bei_Ueberschneidung_gelten_die_hoechsten_Temperaturen()
    {
        await LadenAsync(Profil("Anna", 35, 46, 10), Profil("Bernd", 40, 44, 10));
        Pumpe.WarmwasserSetzen(39);

        await PruefenAsync(0, 10);

        Assert.Equal((40, 46), ((int)Pumpe[Einschalttemperatur], (int)Pumpe[Ausschalttemperatur]));
        Assert.Equal(46.0, Dienst.Ladung!.Ziel);
    }

    [Fact]
    public async Task Ein_Benutzer_mit_niedrigeren_Temperaturen_aendert_fuer_das_Haus_nichts()
    {
        await LadenAsync(Profil("Anna", 32, 36, 10));

        await PruefenAsync(0, 10);

        Assert.Equal(new[] { ((int)Anforderung, 1) }, Pumpe.Geschrieben.ToArray());
        Assert.Equal(42.0, Dienst.Ladung!.Ziel);
    }

    [Fact]
    public async Task Beginnt_waehrend_der_Ladung_ein_hoeherer_Zeitplan_laedt_sie_weiter()
    {
        await LadenAsync(Profil("Anna", 40, 46, 11));
        await PruefenAsync(45, 59);
        Assert.Equal(42.0, Dienst.Ladung!.Ziel);
        var id = Dienst.Ladung.Id;

        Pumpe.WarmwasserSetzen(41);
        await PruefenAsync(60, 65);

        Assert.Equal((id, 46.0), (Dienst.Ladung.Id, Dienst.Ladung.Ziel));
        Assert.Equal(46, (int)Pumpe[Ausschalttemperatur]);
        Assert.Single(Pumpe.Geschrieben, g => g.Adresse == Anforderung);

        // 42 °C reichen jetzt nicht mehr.
        Pumpe.WarmwasserSetzen(43);
        Assert.True(await WartenAufAsync(() => Dienst.Ladung!.Temperatur == 43));
        Assert.Equal(Ladezustand.Laeuft, Dienst.Ladung!.Zustand);

        Pumpe.WarmwasserSetzen(46);
        Assert.True(await WartenAufAsync(() => Dienst.Grundwerte is null));
        Assert.Equal((37, 42), ((int)Pumpe[Einschalttemperatur], (int)Pumpe[Ausschalttemperatur]));
    }

    [Fact]
    public async Task Gescheitertes_Anheben_wird_nicht_staendig_wiederholt()
    {
        await LadenAsync(Profil("Anna", 40, 46, 11));
        await PruefenAsync(45, 59);
        Pumpe.IgnoriertSchreiben = true;

        await PruefenAsync(60, 70);

        Assert.Equal(3, Pumpe.Geschrieben.Count); // Start und ein Versuch mit zwei Temperaturen
        Pumpe.IgnoriertSchreiben = false;
    }

    [Theory]
    [InlineData(37, 42, 40, 46, 40, 46)]
    [InlineData(41, 45, 35, 48, 41, 48)]
    [InlineData(37, 42, 32, 36, 37, 42)]
    [InlineData(20, 60, 40, 46, 40, 48)] // am Gerät für das Haus eingestellt, gemischt gelten unsere Grenzen
    [InlineData(45, 60, 50, 60, 46, 48)]
    public void Es_gilt_jeweils_der_hoechste_Wert(int hausAb, int hausBis, int ab, int bis, int erwartetAb, int erwartetBis)
        => Assert.Equal(new Ladetemperaturen(erwartetAb, erwartetBis), Zeitplanprofil.Hoechste(
            [Zeitplanprofil.Haus(Warmwasserplan.Leer), Profil("Anna", ab, bis)], new(hausAb, hausBis)));

    [Fact]
    public void Ohne_Zeitplan_gibt_es_kein_Ziel() => Assert.Null(Zeitplanprofil.Hoechste([], new(37, 42)));

    [Fact]
    public async Task Wer_keinen_Zugriff_mehr_hat_startet_nichts_und_wird_nicht_angezeigt()
    {
        await LadenAsync(Profil("Anna", 40, 46, 14) with { Aktiv = false });

        await PruefenAsync(240, 260);

        Assert.Empty(Pumpe.Geschrieben);
        Assert.Equal("Haus", Assert.Single(_zeitplan.Stand(ZehnUhr).Profile).Name);

        // Die Farbe bleibt trotzdem vergeben, der Zugriff kann ja wiederkommen.
        Assert.Contains("Anna", _zeitplan.VergebeneFarben("Bernd"));
    }

    // --- Angaben eines Benutzers ---

    private static readonly Zeitplanprofil Clara = new("c", "Clara", "blau", WarmwasserplanTests.Plan((3, 10)), new(40, 46));

    [Fact]
    public async Task Ein_gespeichertes_Profil_gilt_sofort_und_laesst_sich_aendern()
    {
        Assert.Null(await _zeitplan.SpeichernAsync(Clara, default));
        Assert.Null(await _zeitplan.SpeichernAsync(Clara with { Name = "Clara S.", Farbe = "rot" }, default));

        Assert.Equal(new[] { "Haus", "Clara S." }, _zeitplan.Stand(ZehnUhr).Profile.Select(p => p.Name).ToArray());
        await PruefenAsync(0, 10);
        Assert.Equal(46.0, Dienst.Ladung!.Ziel);
    }

    [Theory]
    [InlineData("", "rot", 40, 46, "Der Name muss")]
    [InlineData("Ein viel zu langer Name für diese Seite", "rot", 40, 46, "Der Name muss")]
    [InlineData("haus", "rot", 40, 46, "gibt es schon")]
    [InlineData("CLARA", "rot", 40, 46, "gibt es schon")]
    [InlineData("Dora", "blau", 40, 46, "schon jemand anderes")]
    [InlineData("Dora", "gruen", 40, 46, "Bitte eine Farbe")]
    [InlineData("Dora", "", 40, 46, "Bitte eine Farbe")]
    [InlineData("Dora", "rot", 40, 49, "Ausschalttemperatur")]
    [InlineData("Dora", "rot", 45, 46, "mindestens 2 °C")]
    public async Task Unpassende_Angaben_werden_abgelehnt(string name, string farbe, int ab, int bis, string meldung)
    {
        await _zeitplan.SpeichernAsync(Clara, default);

        var fehler = await _zeitplan.SpeichernAsync(new Zeitplanprofil("d", name, farbe, Warmwasserplan.Leer, new(ab, bis)), default);

        Assert.Contains(meldung, fehler);
        Assert.Null(_zeitplan.Profil("d"));
    }

    [Fact]
    public void Farben_sind_eindeutig_und_Gruen_bleibt_dem_Haus()
    {
        var alle = Planfarbe.Waehlbar.Append(Planfarbe.Haus).ToList();

        Assert.Equal(alle.Count, alle.Select(f => f.Kennung).Distinct().Count());
        Assert.Equal(alle.Count, alle.Select(f => f.Hex).Distinct().Count());
        Assert.Equal("#6b9a2f", Planfarbe.HexVon("gruen"));
    }
}
