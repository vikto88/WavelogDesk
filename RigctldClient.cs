using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace WavelogDesk;

public record RigState(double Hz, string Mode);

/// <summary>Минимальный клиент Hamlib rigctld (TCP, команды "f" и "m").</summary>
public class RigctldClient : IDisposable
{
    TcpClient? _c;
    StreamReader? _r;
    StreamWriter? _w;

    public async Task<RigState?> PollAsync(string host, int port)
    {
        try
        {
            if (_c == null || !_c.Connected)
            {
                Close();
                _c = new TcpClient();
                using var cc = new CancellationTokenSource(2000);
                await _c.ConnectAsync(host, port, cc.Token);
                var ns = _c.GetStream();
                _r = new StreamReader(ns, Encoding.ASCII);
                _w = new StreamWriter(ns, Encoding.ASCII) { AutoFlush = true, NewLine = "\n" };
            }

            using var cts = new CancellationTokenSource(2000);

            await _w!.WriteLineAsync("f");
            var f = await _r!.ReadLineAsync(cts.Token);
            await _w.WriteLineAsync("m");
            var m = await _r.ReadLineAsync(cts.Token);
            if (f == null || m == null) { Close(); return null; }
            if (f.StartsWith("RPRT") || m.StartsWith("RPRT")) return null;
            await _r.ReadLineAsync(cts.Token); // вторая строка ответа "m" — полоса пропускания

            if (!double.TryParse(f.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var hz)) return null;
            return new RigState(hz, m.Trim());
        }
        catch
        {
            Close();
            return null;
        }
    }

    void Close()
    {
        try { _c?.Close(); } catch { }
        _c = null; _r = null; _w = null;
    }

    public void Dispose() => Close();
}
