using System.Net;
using static ffw.Tests.WaermepumpeAttrappe;

namespace ffw.Tests.Integration;

/// <summary>Die Haustechnik ohne Anmeldung gibt es nur über den lokalen Port, und dort gibt es sonst nichts.</summary>
[Collection(AnwendungCollection.Name)]
public class LokalerZugangTests(AnwendungFixture app)
{
    private const int LokalerPort = 8090;

    private Task<HttpContext> AnfrageAsync(string pfad, int port, string host = "192.168.178.20:8090", string methode = "GET")
        => app.Anwendung.Server.SendAsync(context =>
        {
            context.Request.Method = methode;
            context.Request.Path = pfad;
            context.Request.Host = new HostString(host);
            context.Connection.LocalPort = port;
        });

    [Fact]
    public async Task Lokal_oeffnet_sich_die_Haustechnik_ohne_Anmeldung_und_ohne_Temperaturen_Formular()
    {
        var antwort = await AnfrageAsync("/haustechnik", LokalerPort);

        Assert.Equal(200, antwort.Response.StatusCode);
        var html = await new StreamReader(antwort.Response.Body).ReadToEndAsync();
        Assert.Contains("handler=Start", html);
        Assert.DoesNotContain("handler=Temperaturen", html);
    }

    [Fact]
    public async Task Startadresse_leitet_zur_Haustechnik()
    {
        var antwort = await AnfrageAsync("/", LokalerPort);

        Assert.Equal(302, antwort.Response.StatusCode);
        Assert.Equal("/haustechnik", antwort.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("/anmelden")]
    [InlineData("/fotos")]
    [InlineData("/dokumente")]
    [InlineData("/benutzer")]
    [InlineData("/konto")]
    [InlineData("/haustechnik/../benutzer")]
    public async Task Andere_Seiten_gibt_es_lokal_nicht(string pfad)
        => Assert.Equal(404, (await AnfrageAsync(pfad, LokalerPort)).Response.StatusCode);

    [Fact]
    public async Task Fremder_Name_fuer_den_Server_wird_abgelehnt()
        => Assert.Equal(404, (await AnfrageAsync("/haustechnik", LokalerPort, "boese.example:8090")).Response.StatusCode);

    [Fact]
    public async Task Ueber_den_normalen_Port_bleibt_die_Anmeldung_Pflicht()
    {
        // Auch wenn die Anfrage vorgibt, an die lokale Adresse zu gehen.
        var antwort = await AnfrageAsync("/haustechnik", 8080);

        Assert.Equal(302, antwort.Response.StatusCode);
        Assert.Contains("/anmelden", antwort.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task Schalten_ohne_Token_wird_abgelehnt()
    {
        var antwort = await AnfrageAsync("/haustechnik", LokalerPort, methode: "POST");

        Assert.Equal(400, antwort.Response.StatusCode);
        Assert.Equal(0, (int)app.Waermepumpe[Anforderung]);
    }
}
