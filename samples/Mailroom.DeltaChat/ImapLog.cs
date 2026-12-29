using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Mailroom.DeltaChat;

/// <summary>
/// Stands between the client and Mailroom: takes off the encryption, prints both sides of the conversation
/// and passes the bytes on unchanged. Passwords are printed too, so use it only for experiments.
/// </summary>
public class ImapLog(IPEndPoint listenOn, IPEndPoint server, X509Certificate2 certificate)
{
    private int _connections;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var listener = new TcpListener(listenOn);
        listener.Start();
        try
        {
            while (true)
                _ = HandleAsync(await listener.AcceptTcpClientAsync(cancellationToken), Interlocked.Increment(ref _connections));
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C.
        }
    }

    private async Task HandleAsync(TcpClient client, int number)
    {
        using var toServer = new TcpClient();
        using (client)
        {
            try
            {
                client.NoDelay = toServer.NoDelay = true;
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(certificate);
                await toServer.ConnectAsync(server);

                // When either side hangs up, the other connection is closed too.
                await Task.WhenAny(
                    CopyAsync(tls, toServer.GetStream(), $"IMAP#{number} C:"),
                    CopyAsync(toServer.GetStream(), tls, $"IMAP#{number} S:"));
                Console.WriteLine($"IMAP#{number} closed");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"IMAP#{number} failed: {ex.Message}");
            }
        }
    }

    private static async Task CopyAsync(Stream from, Stream to, string prefix)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            int count;
            while ((count = await from.ReadAsync(buffer)) > 0)
            {
                Print(prefix, Encoding.Latin1.GetString(buffer, 0, count));
                await to.WriteAsync(buffer.AsMemory(0, count));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The connection broke; the caller closes both.
        }
    }

    private static void Print(string prefix, string text)
    {
        string[] lines = text.TrimEnd('\r', '\n').Split("\r\n");
        // Message bodies are long and encrypted: the beginning is enough.
        foreach (string line in lines.Take(12))
            Console.WriteLine($"{prefix} {(line.Length > 200 ? line[..200] + "..." : line)}");
        if (lines.Length > 12)
            Console.WriteLine($"{prefix} ... {lines.Length - 12} more lines");
    }
}
