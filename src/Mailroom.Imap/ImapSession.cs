namespace Mailroom.Imap;

public class ImapSession
{
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    public ImapSession(Stream stream)
    {
        _reader = new StreamReader(stream);
        _writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
    }

    public async Task RunAsync()
    {
        await _writer.WriteLineAsync("hello");

        while (true)
        {
            string? line = await _reader.ReadLineAsync();
            // null: the client closed the connection.
            if (line == null)
                return;

            await _writer.WriteLineAsync("you said: " + line);
        }
    }
}
