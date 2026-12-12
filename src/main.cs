using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KiBridge;

public sealed record Config
{
    public required string Port { get; init; }
    public int BaudRate { get; init; } = 9600;
    public int DataBits { get; init; } = 8;
    public Parity Parity { get; init; } = Parity.None;
    public StopBits StopBits { get; init; } = StopBits.One;
    public Handshake Handshake { get; init; } = Handshake.None;
    public bool DtrEnable { get; init; }
    public bool RtsEnable { get; init; }
    public string ScanEnd { get; init; } = "\r\n";
    public string Mode { get; init; } = "keyboard";
    public string After { get; init; } = "none";
    public int MaxScanLength { get; init; } = 4096;

    public static Config Parse(string json)
    {
        var options = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        var c = JsonSerializer.Deserialize<Config>(json, options)
            ?? throw new ArgumentException("Конфиг не может быть null.");
        if (c.Port is null || !Regex.IsMatch(c.Port, @"\ACOM[1-9][0-9]{0,4}\z") ||
            c.BaudRate is < 1 or > 4000000 || c.DataBits is < 5 or > 8 ||
            !Enum.IsDefined(c.Parity) || !Enum.IsDefined(c.StopBits) || c.StopBits == StopBits.None ||
            !Enum.IsDefined(c.Handshake) || c.ScanEnd is not ("\r" or "\n" or "\r\n") ||
            c.Mode is not ("keyboard" or "ctrl-v" or "shift-insert") ||
            c.After is not ("none" or "enter" or "tab") || c.MaxScanLength is < 1 or > 16384)
            throw new ArgumentException("Неверные настройки: проверьте Port, параметры COM, ScanEnd, Mode, After и MaxScanLength.");
        return c;
    }
}

// Exact delimiter; no trimming, deduplication or interpretation of KI contents.
public sealed class Framer(string end, int limit, Action<string> emit)
{
    private readonly StringBuilder buffer = new();
    public void Feed(ReadOnlySpan<char> chunk)
    {
        foreach (char ch in chunk)
        {
            buffer.Append(ch);
            if (buffer.Length >= end.Length &&
                buffer.ToString(buffer.Length - end.Length, end.Length) == end)
            {
                int length = buffer.Length - end.Length;
                if (length > limit) throw new InvalidDataException("Скан превышает MaxScanLength.");
                string scan = buffer.ToString(0, length);
                buffer.Clear();
                if (scan.Length != 0) emit(scan);
            }
            else
            {
                // Only a delimiter prefix may extend beyond the payload limit.
                int prefix = end.Length == 2 && ch == end[0] ? 1 : 0;
                if (buffer.Length - prefix > limit)
                    throw new InvalidDataException("Скан превышает MaxScanLength.");
            }
        }
    }
    public void Finish()
    {
        if (buffer.Length != 0) throw new InvalidDataException("Незавершённый скан: отсутствует ScanEnd.");
    }
}

public static class NativeOutput
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Keyboard { public ushort Vk, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Mouse { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct Union
    {
        [FieldOffset(0)] public Keyboard Key;
        [FieldOffset(0)] public Mouse Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Input { public uint Type; public Union Data; }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    private static Input Key(ushort vk, ushort scan, uint flags) =>
        new() { Type = 1, Data = new Union { Key = new Keyboard { Vk = vk, Scan = scan, Flags = flags } } };

    public static Input[] Build(string text, string mode, string after)
    {
        var events = new List<Input>();
        void Pair(ushort vk, uint flags = 0)
        {
            events.Add(Key(vk, 0, flags)); events.Add(Key(vk, 0, flags | 2));
        }
        if (mode == "keyboard")
            foreach (char ch in text)
            {
                events.Add(Key(0, ch, 4)); events.Add(Key(0, ch, 6));
            }
        else
        {
            ushort modifier = mode == "ctrl-v" ? (ushort)0x11 : (ushort)0x10;
            events.Add(Key(modifier, 0, 0));
            Pair(mode == "ctrl-v" ? (ushort)0x56 : (ushort)0x2D, mode == "ctrl-v" ? 0u : 1u);
            events.Add(Key(modifier, 0, 2));
        }
        if (after != "none") Pair(after == "enter" ? (ushort)13 : (ushort)9);
        return events.ToArray();
    }

    public static void Send(string text, Config config)
    {
        if (config.Mode != "keyboard") Clipboard.SetText(text);
        Input[] events = Build(text, config.Mode, config.After);
        uint sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (sent == events.Length) return;
        int error = Marshal.GetLastWin32Error();
        // Best effort key-up after partial insertion; never retry the scan itself.
        var releases = events.Where(e => (e.Data.Key.Flags & 2) != 0).ToArray();
        uint released = SendInput((uint)releases.Length, releases, Marshal.SizeOf<Input>());
        throw new IOException($"SendInput: отправлено {sent}/{events.Length}, Win32={error}; отпускание {released}/{releases.Length}. Ввод мог быть частичным.");
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!(args.Length == 1 || args.Length == 3 && args[1] == "--replay"))
        {
            Console.Error.WriteLine("Использование: KiBridge config.jsonc [--replay input.txt] (replay всегда dry-run)");
            return 2;
        }
        Config config;
        try { config = Config.Parse(File.ReadAllText(args[0])); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Конфиг: {ex.Message}"); return 2;
        }
        try
        {
            bool replay = args.Length == 3;
            var framer = new Framer(config.ScanEnd, config.MaxScanLength, text =>
            {
                if (replay) Console.WriteLine(JsonSerializer.Serialize(new { mode = config.Mode, after = config.After, text }));
                else NativeOutput.Send(text, config);
            });
            if (replay)
            {
                using var reader = new StreamReader(args[2], new UTF8Encoding(false, true), false);
                char[] chunk = new char[256];
                int read;
                while ((read = reader.Read(chunk, 0, chunk.Length)) != 0) framer.Feed(chunk.AsSpan(0, read));
                framer.Finish();
                return 0;
            }
            using var port = new SerialPort(config.Port, config.BaudRate, config.Parity, config.DataBits, config.StopBits)
            {
                Encoding = new UTF8Encoding(false, true),
                Handshake = config.Handshake,
                DtrEnable = config.DtrEnable,
                RtsEnable = config.RtsEnable,
                ReadTimeout = 250
            };
            int stopping = 0;
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; Interlocked.Exchange(ref stopping, 1); };
            Console.CancelKeyPress += cancel;
            try
            {
                port.Open();
                Console.Error.WriteLine($"Открыт {config.Port}; Ctrl+C — выход. Ввод направляется в активное окно.");
                while (Volatile.Read(ref stopping) == 0)
                {
                    int value;
                    try { value = port.ReadChar(); } catch (TimeoutException) { continue; }
                    if (value < 0) break;
                    framer.Feed(new[] { (char)value });
                }
                framer.Finish();
            }
            finally { Console.CancelKeyPress -= cancel; }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Выполнение: {ex.Message}"); return 3;
        }
    }
}
