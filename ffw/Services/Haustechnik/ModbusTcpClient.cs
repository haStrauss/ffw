using System.Buffers.Binary;
using System.Net.Sockets;

namespace ffw.Services.Haustechnik;

/// <summary>Kleiner Modbus-TCP-Client: Register lesen (Funktion 3 und 4) und ein einzelnes Register schreiben (Funktion 6).</summary>
public sealed class ModbusTcpClient : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly byte _unitId;
    private NetworkStream _strom = null!;
    private ushort _transaktion;

    private ModbusTcpClient(byte unitId) => _unitId = unitId;

    public static async Task<ModbusTcpClient> VerbindenAsync(string host, int port, byte unitId, CancellationToken ct)
    {
        var client = new ModbusTcpClient(unitId);
        try
        {
            await client._tcp.ConnectAsync(host, port, ct);
            client._strom = client._tcp.GetStream();
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<ushort[]> LesenAsync(ushort adresse, ushort anzahl, bool eingangsregister, CancellationToken ct)
    {
        var antwort = await SendenAsync(eingangsregister ? (byte)4 : (byte)3, adresse, anzahl, ct);
        if (antwort.Length != 2 + anzahl * 2 || antwort[1] != anzahl * 2)
        {
            throw new IOException("Unerwartete Länge der Modbus-Antwort.");
        }

        var werte = new ushort[anzahl];
        for (var i = 0; i < anzahl; i++)
        {
            werte[i] = BinaryPrimitives.ReadUInt16BigEndian(antwort.AsSpan(2 + i * 2));
        }

        return werte;
    }

    public async Task SchreibenAsync(ushort adresse, ushort wert, CancellationToken ct)
        => await SendenAsync(6, adresse, wert, ct);

    // Anfrage und Antwort: MBAP-Kopf (Transaktion, Protokoll 0, Länge, Unit-ID), dann Funktionscode und Daten.
    private async Task<byte[]> SendenAsync(byte funktion, ushort adresse, ushort wert, CancellationToken ct)
    {
        var anfrage = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(anfrage, ++_transaktion);
        BinaryPrimitives.WriteUInt16BigEndian(anfrage.AsSpan(4), 6);
        anfrage[6] = _unitId;
        anfrage[7] = funktion;
        BinaryPrimitives.WriteUInt16BigEndian(anfrage.AsSpan(8), adresse);
        BinaryPrimitives.WriteUInt16BigEndian(anfrage.AsSpan(10), wert);
        await _strom.WriteAsync(anfrage, ct);

        var kopf = new byte[7];
        await _strom.ReadExactlyAsync(kopf, ct);
        var laenge = BinaryPrimitives.ReadUInt16BigEndian(kopf.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16BigEndian(kopf) != _transaktion || laenge is < 3 or > 254)
        {
            throw new IOException("Ungültige Modbus-Antwort.");
        }

        var daten = new byte[laenge - 1];
        await _strom.ReadExactlyAsync(daten, ct);
        if (daten[0] != funktion)
        {
            throw new ModbusFehler($"Gerät lehnt Register {adresse} ab (Fehlercode {daten[1]}).");
        }

        return daten;
    }

    public void Dispose() => _tcp.Dispose();
}

/// <summary>Das Gerät hat geantwortet, die Anfrage aber abgelehnt. Die Verbindung ist weiter nutzbar.</summary>
public sealed class ModbusFehler(string meldung) : IOException(meldung);
