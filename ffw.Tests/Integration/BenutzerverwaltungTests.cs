using System.Net;
using ffw.Data;

namespace ffw.Tests.Integration;

/// <summary>Die Benutzerverwaltung über die echten Formulare: anlegen, Gruppe ändern, sperren, Passwort setzen, löschen.</summary>
[Collection(AnwendungCollection.Name)]
public class BenutzerverwaltungTests(AnwendungFixture app)
{
    private const string Seite = "/benutzer";
    private const string NeuesPasswort = "Neues-Passwort-67890";

    private Task<HttpClient> AdminAsync() => app.AngemeldeterClientAsync(AnwendungFixture.AdminEmail);

    private Task<string> IdAsync(string email) => app.BenutzerAsync(async b => (await b.FindByEmailAsync(email))!.Id);

    private Task<bool> GibtEsAsync(string email) => app.BenutzerAsync(async b => await b.FindByEmailAsync(email) is not null);

    private Task<string> GruppenAsync(string email)
        => app.BenutzerAsync(async b => string.Join(",", await b.GetRolesAsync((await b.FindByEmailAsync(email))!)));

    private Task<string?> StempelAsync(string email)
        => app.BenutzerAsync(async b => (await b.FindByEmailAsync(email))!.SecurityStamp);

    /// <summary>Führt die Aktion aus und gibt den Text der Seite danach zurück (mit Erfolgs- oder Fehlermeldung).</summary>
    private static async Task<string> AktionAsync(HttpClient client, string handler, params (string, string)[] felder)
    {
        Assert.Equal(HttpStatusCode.Redirect, (await AnwendungFixture.FormularAsync(client, Seite, handler, felder)).StatusCode);
        return await AnwendungFixture.SeitentextAsync(client, Seite);
    }

    private async Task<bool> KannSichAnmeldenAsync(string email, string passwort)
        => (await app.AnmeldenAsync(app.NeuerClient(), email, passwort)).StatusCode == HttpStatusCode.Redirect;

    // --- Anlegen ---

    [Fact]
    public async Task Angelegter_Benutzer_kann_sich_anmelden_und_gehoert_zur_Gruppe()
    {
        var email = $"neu-{Guid.NewGuid():N}@ffw-test.example";

        var text = await AktionAsync(await AdminAsync(), "Anlegen",
            ("email", $" {email} "), ("passwort", AnwendungFixture.Passwort), ("gruppe", Rollen.Redakteur));

        Assert.Contains($"Benutzer {email} wurde angelegt.", text);
        Assert.Equal(Rollen.Redakteur, await GruppenAsync(email));
        Assert.True(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
    }

    [Theory]
    [InlineData("keine-adresse", AnwendungFixture.Passwort, Rollen.Mitglied, "Bitte eine gültige E-Mail-Adresse eingeben.")]
    [InlineData("abgelehnt@ffw-test.example", "", Rollen.Mitglied, "Bitte ein Startpasswort eingeben.")]
    [InlineData("abgelehnt@ffw-test.example", "kurz", Rollen.Mitglied, "Das Passwort muss mindestens 10 Zeichen lang sein.")]
    [InlineData("abgelehnt@ffw-test.example", AnwendungFixture.Passwort, "Chef", "Bitte eine Gruppe auswählen.")]
    public async Task Falsche_Eingaben_legen_niemanden_an(string email, string passwort, string gruppe, string meldung)
    {
        var text = await AktionAsync(await AdminAsync(), "Anlegen", ("email", email), ("passwort", passwort), ("gruppe", gruppe));

        Assert.Contains(meldung, text);
        // Die E-Mail bleibt im Formular stehen, das Passwort nicht.
        Assert.Contains($"value=\"{email}\"", text);
        Assert.DoesNotContain(AnwendungFixture.Passwort, text);
        Assert.False(await GibtEsAsync(email));
    }

    [Fact]
    public async Task Dieselbe_Adresse_gibt_es_nur_einmal()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);

        var text = await AktionAsync(await AdminAsync(), "Anlegen",
            ("email", email.ToUpperInvariant()), ("passwort", AnwendungFixture.Passwort), ("gruppe", Rollen.Admin));

        Assert.Contains("Diese E-Mail-Adresse ist bereits vergeben.", text);
        Assert.Equal(Rollen.Mitglied, await GruppenAsync(email));
    }

    // --- Gruppe ---

    [Fact]
    public async Task Gruppenwechsel_ersetzt_die_alte_Gruppe_und_beendet_die_Anmeldung()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Redakteur);
        var stempel = await StempelAsync(email);

        var text = await AktionAsync(await AdminAsync(), "Gruppe", ("id", await IdAsync(email)), ("gruppe", Rollen.Mitglied));

        Assert.Contains($"{email} gehört jetzt zur Gruppe Mitglied.", text);
        Assert.Equal(Rollen.Mitglied, await GruppenAsync(email));
        // Ein neuer Stempel macht das alte Login-Cookie bei der nächsten Prüfung ungültig.
        Assert.NotEqual(stempel, await StempelAsync(email));
    }

    [Theory]
    [InlineData(Rollen.Mitglied, "gehört bereits zur Gruppe Mitglied.")]
    [InlineData("Chef", "Bitte eine Gruppe auswählen.")]
    public async Task Gleiche_oder_unbekannte_Gruppe_aendert_nichts(string gruppe, string meldung)
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);

        var text = await AktionAsync(await AdminAsync(), "Gruppe", ("id", await IdAsync(email)), ("gruppe", gruppe));

        Assert.Contains(meldung, text);
        Assert.Equal(Rollen.Mitglied, await GruppenAsync(email));
    }

    // --- Sperren ---

    [Fact]
    public async Task Gesperrter_Benutzer_kann_sich_erst_nach_dem_Entsperren_wieder_anmelden()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);
        var id = await IdAsync(email);
        var stempel = await StempelAsync(email);
        var admin = await AdminAsync();

        Assert.Contains($"{email} wurde gesperrt.", await AktionAsync(admin, "Sperren", ("id", id), ("sperren", "true")));
        Assert.False(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
        Assert.NotEqual(stempel, await StempelAsync(email));

        Assert.Contains($"{email} wurde entsperrt.", await AktionAsync(admin, "Sperren", ("id", id), ("sperren", "false")));
        Assert.True(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
    }

    // --- Passwort und Zwei-Faktor ---

    [Fact]
    public async Task Gesetztes_Passwort_ersetzt_das_alte()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);

        var text = await AktionAsync(await AdminAsync(), "Passwort", ("id", await IdAsync(email)), ("neuesPasswort", NeuesPasswort));

        Assert.Contains($"Das Passwort von {email} wurde gesetzt.", text);
        Assert.False(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
        Assert.True(await KannSichAnmeldenAsync(email, NeuesPasswort));
    }

    [Theory]
    [InlineData("", "Bitte ein neues Passwort eingeben.")]
    [InlineData("kurz", "Das Passwort muss mindestens 10 Zeichen lang sein.")]
    public async Task Ungueltiges_Passwort_aendert_nichts(string passwort, string meldung)
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);

        var text = await AktionAsync(await AdminAsync(), "Passwort", ("id", await IdAsync(email)), ("neuesPasswort", passwort));

        Assert.Contains(meldung, text);
        Assert.True(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
    }

    [Fact]
    public async Task Zwei_Faktor_Anmeldung_laesst_sich_zuruecksetzen()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);
        await app.BenutzerAsync(async b => await b.SetTwoFactorEnabledAsync((await b.FindByEmailAsync(email))!, true));
        var admin = await AdminAsync();
        Assert.Contains("2FA zurücksetzen", await AnwendungFixture.SeitentextAsync(admin, Seite));

        await AktionAsync(admin, "ZweiFaktor", ("id", await IdAsync(email)));

        Assert.False(await app.BenutzerAsync(async b => await b.GetTwoFactorEnabledAsync((await b.FindByEmailAsync(email))!)));
    }

    // --- Löschen ---

    [Fact]
    public async Task Geloeschter_Benutzer_ist_weg()
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Mitglied);
        var id = await IdAsync(email);
        var admin = await AdminAsync();

        Assert.Contains($"Benutzer {email} wurde gelöscht.", await AktionAsync(admin, "Loeschen", ("id", id)));
        Assert.False(await GibtEsAsync(email));
        Assert.Contains("Der Benutzer wurde nicht gefunden.", await AktionAsync(admin, "Loeschen", ("id", id)));
    }

    // --- Schutz vor dem Aussperren ---

    [Theory]
    [InlineData("Loeschen")]
    [InlineData("Sperren")]
    [InlineData("Gruppe")]
    [InlineData("Passwort")]
    [InlineData("ZweiFaktor")]
    public async Task Das_eigene_Konto_ist_geschuetzt(string handler)
    {
        var email = await app.BenutzerAnlegenAsync(Rollen.Admin);

        var text = await AktionAsync(await app.AngemeldeterClientAsync(email), handler,
            ("id", await IdAsync(email)), ("sperren", "true"), ("gruppe", Rollen.Mitglied), ("neuesPasswort", NeuesPasswort));

        Assert.Contains("Das eigene Konto kann hier nicht geändert werden.", text);
        Assert.Equal(Rollen.Admin, await GruppenAsync(email));
        Assert.True(await KannSichAnmeldenAsync(email, AnwendungFixture.Passwort));
    }

    [Theory]
    [InlineData("Loeschen", "gelöscht")]
    [InlineData("Sperren", "gesperrt")]
    [InlineData("Gruppe", "herabgestuft")]
    public async Task Der_letzte_aktive_Admin_ist_geschuetzt(string handler, string wort)
    {
        // Ein zweiter Admin meldet sich an und verliert danach seine Rechte. Bis zur nächsten Prüfung (nach spätestens
        // einer Minute) gilt sein altes Login-Cookie noch, er darf den letzten Admin damit aber nicht aussperren.
        var client = await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(Rollen.Admin));
        await AndereAdminsSperrenAsync();

        var text = await AktionAsync(client, handler,
            ("id", await IdAsync(AnwendungFixture.AdminEmail)), ("sperren", "true"), ("gruppe", Rollen.Mitglied));

        Assert.Contains($"Der letzte aktive Admin kann nicht {wort} werden.", text);
        Assert.Equal(Rollen.Admin, await GruppenAsync(AnwendungFixture.AdminEmail));
        Assert.True(await KannSichAnmeldenAsync(AnwendungFixture.AdminEmail, AnwendungFixture.Passwort));
    }

    /// <summary>Andere Tests legen eigene Admins an. Danach ist nur noch der Admin aus den Einstellungen aktiv.</summary>
    private Task<bool> AndereAdminsSperrenAsync() => app.BenutzerAsync(async b =>
    {
        foreach (var admin in await b.GetUsersInRoleAsync(Rollen.Admin))
        {
            if (admin.Email != AnwendungFixture.AdminEmail)
            {
                await b.SetLockoutEndDateAsync(admin, DateTimeOffset.UtcNow.AddYears(100));
            }
        }

        return true;
    });

    [Fact]
    public async Task Ohne_das_Recht_laesst_sich_niemand_anlegen()
    {
        var client = await app.AngemeldeterClientAsync(await app.BenutzerAnlegenAsync(Rollen.Redakteur));
        var email = $"heimlich-{Guid.NewGuid():N}@ffw-test.example";

        var antwort = await client.PostAsync(Seite + "?handler=Anlegen", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AnwendungFixture.TokenAus(await client.GetStringAsync("/konto")),
            ["email"] = email,
            ["passwort"] = AnwendungFixture.Passwort,
            ["gruppe"] = Rollen.Admin,
        }));

        Assert.Contains("/kein-zugriff", antwort.Headers.Location!.ToString());
        Assert.False(await GibtEsAsync(email));
    }
}
