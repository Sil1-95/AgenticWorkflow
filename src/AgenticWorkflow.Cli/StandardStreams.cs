using System.Text;

namespace AgenticWorkflow.Cli;

/// <summary>
/// The program's standard streams as text: the one place bytes and characters meet. Whatever is piped or redirected is UTF-8 without a byte order mark, whatever
/// code page the machine or the console uses, because other programs read it (<c>--json</c>, <c>aw ctl</c> and so the cockpit, a file) and send it
/// (<c>aw ctl send</c>). A Windows console a person is at is written and read as Unicode. No code page is ever changed.
/// </summary>
internal sealed record StandardStreams(TextWriter Out, TextWriter Error, TextReader Input)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static StandardStreams Open()
    {
        // Before any of the console's own readers and writers is asked for: changing an encoding replaces them.
        if (OperatingSystem.IsWindows())
            UseUnicodeConsole();

        return new StandardStreams(
            Console.IsOutputRedirected ? Utf8Writer(Console.OpenStandardOutput()) : Console.Out,
            Console.IsErrorRedirected ? Utf8Writer(Console.OpenStandardError()) : Console.Error,
            Console.IsInputRedirected ? Utf8Reader(Console.OpenStandardInput()) : Console.In);
    }

    /// <summary>What a redirected output is written with. Each write reaches the stream at once, and writes of several threads never interleave.</summary>
    public static TextWriter Utf8Writer(Stream stream) => TextWriter.Synchronized(new StreamWriter(stream, Utf8) { AutoFlush = true });

    /// <summary>What a redirected input is read with; a byte order mark a sender added is not part of the text.</summary>
    public static TextReader Utf8Reader(Stream stream) => new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);

    /// <summary>
    /// Has .NET use the console's wide-character functions, which carry any character. Choosing UTF-16 is what selects them, and unlike every other choice it
    /// leaves the console's code page as it was. A redirected stream is never affected: it is opened separately, as UTF-8.
    /// </summary>
    private static void UseUnicodeConsole()
    {
        try
        {
            if (!Console.IsOutputRedirected || !Console.IsErrorRedirected)
                Console.OutputEncoding = Encoding.Unicode;

            if (!Console.IsInputRedirected)
                Console.InputEncoding = Encoding.Unicode;
        }
        catch (Exception e) when (e is IOException or System.Security.SecurityException)
        {
            // a console that cannot be switched keeps its code page; redirected streams are UTF-8 regardless
        }
    }
}
