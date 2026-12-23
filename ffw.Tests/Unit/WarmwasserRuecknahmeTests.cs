using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using ffw.Services.Haustechnik;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ffw.Tests.Unit;

/// <summary>
/// Die Warmwasser-Anforderung (Register 1712) darf nach einem Absturz oder Neustart nicht an der Wärmepumpe hängen bleiben.
/// Statt der echten Wärmepumpe antwortet ein kleiner Modbus-Server auf diesem Rechner.
/// </summary>
public sealed class WarmwasserRuecknahmeTests : IDisposable
{
    private const ushort Anforderung = 1712;

    private readonly TempVerzeichnis _verzeichnis = new();
    private readonly Waermepumpe _pumpe = new();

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
                Register =
                [
                    new() { Schluessel = "warmwasser", Adresse = 1030, Typ = "float" },
                    new() { Schluessel = "ww-ein", Adresse = 1033, Typ = "uint8" },
                    new() { Schluessel = "ww-aus", Adresse = 1034, Typ = "uint8" }
                ]
            }
        }),
        new TestUmgebung(),
        NullLogger<HaustechnikDienst>.Instance);

    private async Task<bool> WirdZurueckgenommenAsync()
    {
        for (var i = 0; i < 100 && (_pumpe[Anforderung] != 0 || _verzeichnis.Dateien().Length > 0); i++)
        {
            await Task.Delay(50);
        }

        return _pumpe[Anforderung] == 0 && _verzeichnis.Dateien().Length == 0;
    }

    [Fact]
    public async Task Nach_einem_Absturz_nimmt_der_naechste_Start_die_Anforderung_zurueck()
    {
        Assert.Null(await NeuerDienst().WarmwasserStartenAsync(default));
        Assert.Equal(1, (int)_pumpe[Anforderung]);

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
        Assert.Equal(1, (int)_pumpe[Anforderung]);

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
        _pumpe[Anforderung] = 1;
        var danach = NeuerDienst();
        await danach.StartAsync(default);
        await Task.Delay(300);
        await danach.StopAsync(default);

        Assert.Equal(1, (int)_pumpe[Anforderung]);
    }

    /// <summary>Modbus-TCP-Server mit den nötigen Funktionen: Register lesen (3) und schreiben (6).</summary>
    private sealed class Waermepumpe : IDisposable
    {
        private readonly TcpListener _server = new(IPAddress.Loopback, 0);
        private readonly ushort[] _register = new ushort[2000];

        public Waermepumpe()
        {
            // 32 °C (float, niederwertiges Wort zuerst), lädt ab 37 °C bis 42 °C.
            _register[1031] = 0x4200;
            _register[1033] = 37;
            _register[1034] = 42;
            _server.Start();
            _ = AnnehmenAsync();
        }

        public int Port => ((IPEndPoint)_server.LocalEndpoint).Port;

        public volatile bool LehntSchreibenAb;

        public ushort this[int adresse]
        {
            get => Volatile.Read(ref _register[adresse]);
            set => Volatile.Write(ref _register[adresse], value);
        }

        public void Dispose() => _server.Stop();

        private async Task AnnehmenAsync()
        {
            try
            {
                while (true)
                {
                    _ = BedienenAsync(await _server.AcceptTcpClientAsync());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Test ist zu Ende.
            }
        }

        private async Task BedienenAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var strom = client.GetStream();
                    var anfrage = new byte[12];
                    while (true)
                    {
                        await strom.ReadExactlyAsync(anfrage);
                        var daten = Antwort(anfrage);
                        var antwort = new byte[7 + daten.Length];
                        anfrage.AsSpan(0, 7).CopyTo(antwort);
                        BinaryPrimitives.WriteUInt16BigEndian(antwort.AsSpan(4), (ushort)(daten.Length + 1));
                        daten.CopyTo(antwort, 7);
                        await strom.WriteAsync(antwort);
                    }
                }
                catch (IOException)
                {
                    // Die Anwendung hat die Verbindung geschlossen.
                }
            }
        }

        private byte[] Antwort(byte[] anfrage)
        {
            var adresse = BinaryPrimitives.ReadUInt16BigEndian(anfrage.AsSpan(8));
            var wert = BinaryPrimitives.ReadUInt16BigEndian(anfrage.AsSpan(10));
            if (anfrage[7] == 6)
            {
                if (LehntSchreibenAb)
                {
                    return [0x86, 4];
                }

                this[adresse] = wert;
                return anfrage[7..];
            }

            var daten = new byte[2 + wert * 2];
            daten[0] = anfrage[7];
            daten[1] = (byte)(wert * 2);
            for (var i = 0; i < wert; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(daten.AsSpan(2 + i * 2), this[adresse + i]);
            }

            return daten;
        }
    }
}
