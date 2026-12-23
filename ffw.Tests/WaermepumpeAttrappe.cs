using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ffw.Services.Haustechnik;

namespace ffw.Tests;

/// <summary>
/// Ein kleiner Modbus-TCP-Server auf diesem Rechner, der statt der echten Wärmepumpe antwortet: Register lesen (3 und 4) und
/// schreiben (6). Anfangs hat das Warmwasser 32 °C, geladen wird ab 37 °C bis 42 °C.
/// </summary>
public sealed class WaermepumpeAttrappe : IDisposable
{
    public const ushort Warmwasser = 1030;
    public const ushort Einschalttemperatur = 1033;
    public const ushort Ausschalttemperatur = 1034;
    public const ushort Betriebsart = 1090;
    public const ushort Anforderung = 1712;

    private readonly TcpListener _server = new(IPAddress.Loopback, 0);
    private readonly ushort[] _register = new ushort[ushort.MaxValue + 2];

    public WaermepumpeAttrappe()
    {
        WarmwasserSetzen(32);
        this[Einschalttemperatur] = 37;
        this[Ausschalttemperatur] = 42;
        _server.Start();
        _ = AnnehmenAsync();
    }

    public int Port => ((IPEndPoint)_server.LocalEndpoint).Port;

    /// <summary>Alle ausgeführten Schreibzugriffe in ihrer Reihenfolge.</summary>
    public ConcurrentQueue<(int Adresse, int Wert)> Geschrieben { get; } = new();

    public volatile bool LehntSchreibenAb;

    /// <summary>Bestätigt Schreibzugriffe, übernimmt den Wert aber nicht.</summary>
    public volatile bool IgnoriertSchreiben;

    /// <summary>Führt den nächsten Schreibzugriff aus, trennt aber die Verbindung, statt zu antworten.</summary>
    public volatile bool VerliertNaechsteAntwort;

    public volatile bool NichtErreichbar;

    /// <summary>Diese Adresse kennt das Gerät nicht.</summary>
    public volatile int UnbekannteAdresse = -1;

    /// <summary>Die Register, die die Steuerung der Warmwasserladung braucht, wie in appsettings.json.</summary>
    public static List<RegisterEinstellung> Register() =>
    [
        new() { Name = "Warmwasser", Schluessel = "warmwasser", Adresse = Warmwasser, Typ = "float", Einheit = "°C" },
        new() { Name = "Einschalttemperatur", Schluessel = "ww-ein", Adresse = Einschalttemperatur, Typ = "uint8", Einheit = "°C" },
        new() { Name = "Ausschalttemperatur", Schluessel = "ww-aus", Adresse = Ausschalttemperatur, Typ = "uint8", Einheit = "°C" },
        new() { Name = "Betriebsart", Schluessel = "betriebsart", Adresse = Betriebsart, Typ = "uint8" }
    ];

    public ushort this[int adresse]
    {
        get => Volatile.Read(ref _register[adresse]);
        set => Volatile.Write(ref _register[adresse], value);
    }

    /// <summary>Kommazahl in zwei Registern, niederwertiges Wort zuerst (so liefert sie die IDM).</summary>
    public void WarmwasserSetzen(float temperatur)
    {
        var bits = BitConverter.SingleToUInt32Bits(temperatur);
        this[Warmwasser] = (ushort)bits;
        this[Warmwasser + 1] = (ushort)(bits >> 16);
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
                while (!NichtErreichbar)
                {
                    await strom.ReadExactlyAsync(anfrage);
                    if (Antwort(anfrage) is not { } daten)
                    {
                        return;
                    }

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

    private byte[]? Antwort(byte[] anfrage)
    {
        var funktion = anfrage[7];
        var adresse = BinaryPrimitives.ReadUInt16BigEndian(anfrage.AsSpan(8));
        var wert = BinaryPrimitives.ReadUInt16BigEndian(anfrage.AsSpan(10));
        if (adresse == UnbekannteAdresse || (funktion == 6 && LehntSchreibenAb))
        {
            return [(byte)(funktion | 0x80), 2];
        }

        if (funktion == 6)
        {
            if (!IgnoriertSchreiben)
            {
                this[adresse] = wert;
            }

            Geschrieben.Enqueue((adresse, wert));
            if (VerliertNaechsteAntwort)
            {
                VerliertNaechsteAntwort = false;
                return null;
            }

            return anfrage[7..];
        }

        var daten = new byte[2 + wert * 2];
        daten[0] = funktion;
        daten[1] = (byte)(wert * 2);
        for (var i = 0; i < wert; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(daten.AsSpan(2 + i * 2), this[adresse + i]);
        }

        return daten;
    }
}
