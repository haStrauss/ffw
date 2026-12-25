using System.Net;

namespace ffw.Tests.Integration;

/// <summary>Der Knopf „Abmelden“ gehört immer der Seite, auf der er steht. Fehlt dort der Handler, passiert beim Klick nichts.</summary>
[Collection(AnwendungCollection.Name)]
public class AbmeldenTests(AnwendungFixture app)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/fotos")]
    [InlineData("/dokumente")]
    [InlineData("/benutzer")]
    [InlineData("/konto")]
    [InlineData("/haustechnik")]
    [InlineData("/haustechnik/verlauf")]
    public async Task Abmelden_funktioniert_auf_jeder_Seite(string pfad)
    {
        var client = await app.AngemeldeterClientAsync(AnwendungFixture.AdminEmail);
        var seite = await client.GetAsync(pfad);
        Assert.Equal(HttpStatusCode.OK, seite.StatusCode);
        var token = AnwendungFixture.TokenAus(await seite.Content.ReadAsStringAsync());

        var antwort = await client.PostAsync(pfad + "?handler=Logout",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/konto")).StatusCode);
    }
}
