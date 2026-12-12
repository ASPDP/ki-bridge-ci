using KiBridge;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class Tests
{
    private static int count;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        count++;
    }
    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidDataException)
        {
            count++; return;
        }
        throw new Exception("Expected rejection: " + name);
    }
    public static int Main()
    {
        try
        {
            Check(Config.Parse("{/*comment*/\"Port\":\"COM17\",}").Port == "COM17", "JSONC");
            foreach (string json in new[] { "null", "{}", "{", "{\"Port\":null}",
                "{\"Port\":\"COM0\"}", "{\"Port\":\"COM1\",\"mode\":\"keyboard\"}" })
                Reject(() => Config.Parse(json), json);
            foreach (string port in new[] { "COM1\n", "COM1\r", "COM1\r\n", "\nCOM1",
                " COM1", "COM1 ", "COM01", "com1", "COM100000", "COM１" })
            {
                string json = JsonSerializer.Serialize(new { Port = port });
                Reject(() => Config.Parse(json), "exact COM name: " + json);
            }
            Check(Config.Parse("{\"Port\":\"COM99999\"}").Port == "COM99999", "COM upper boundary");
            foreach (var pair in new (string Key, object? Value)[] {
                ("BaudRate", 0), ("BaudRate", 4000001), ("DataBits", 9),
                ("Parity", "wrong"), ("Parity", 0), ("StopBits", "None"),
                ("Handshake", "bad"), ("ScanEnd", ""), ("ScanEnd", null),
                ("ScanEnd", "END"), ("Mode", "hid"), ("After", "escape"),
                ("MaxScanLength", 0), ("MaxScanLength", 16385) })
            {
                string json = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["Port"] = "COM1",
                    [pair.Key] = pair.Value
                });
                Reject(() => Config.Parse(json), pair.Key);
            }
            foreach (string end in new[] { "\r", "\n", "\r\n" })
            {
                var scans = new List<string>();
                var f = new Framer(end, 20, scans.Add);
                string input = end + " A\u001DB " + end + " A\u001DB " + end + end;
                foreach (char ch in input) f.Feed(new[] { ch });
                f.Finish();
                Check(scans.SequenceEqual(new[] { " A\u001DB ", " A\u001DB " }), "chunks, GS, spaces, duplicates, empty: " + end);
            }
            foreach (string end in new[] { "\r", "\n", "\r\n" })
            {
                var scans = new List<string>();
                var boundary = new Framer(end, 3, scans.Add);
                boundary.Feed("abc" + end);
                boundary.Finish();
                Check(scans.SequenceEqual(new[] { "abc" }), "exact length: " + end);
                Reject(() => new Framer(end, 3, _ => { }).Feed("abcd" + end), "length exceeded: " + end);
            }
            var output = new List<string>();
            var batch = new Framer("\r\n", 3, output.Add);
            batch.Feed("abc\r"); batch.Feed("\nx\r\n"); batch.Finish();
            Check(output.SequenceEqual(new[] { "abc", "x" }), "split CRLF and multiple scans");
            var empty = new Framer("\n", 3, _ => throw new Exception("empty emitted"));
            empty.Feed(""); empty.Finish(); count++;
            Reject(() => { var f = new Framer("\r\n", 3, _ => { }); f.Feed("abcd"); }, "over limit");
            Reject(() => { var f = new Framer("\r\n", 3, _ => { }); f.Feed("abc\rX"); }, "false prefix");
            Reject(() => { var f = new Framer("\r\n", 3, _ => { }); f.Feed("x\r"); f.Finish(); }, "unfinished");
            Check(Marshal.SizeOf<NativeOutput.Input>() == (IntPtr.Size == 8 ? 40 : 28), "native INPUT size");
            Check(Marshal.OffsetOf<NativeOutput.Input>("Data").ToInt32() == (IntPtr.Size == 8 ? 8 : 4), "union alignment");
            var keys = NativeOutput.Build("A\u001D😀", "keyboard", "tab");
            Check(keys.Length == 10, "UTF16 events and Tab");
            for (int i = 0; i < 8; i += 2)
            {
                Check(keys[i].Data.Key.Flags == 4 && keys[i + 1].Data.Key.Flags == 6 &&
                    keys[i].Data.Key.Scan == "A\u001D😀"[i / 2], "unicode key up/down");
            }
            var insert = NativeOutput.Build("x", "shift-insert", "enter");
            Check(insert[1].Data.Key.Vk == 0x2D && insert[1].Data.Key.Flags == 1 &&
                insert[2].Data.Key.Flags == 3 && insert[3].Data.Key.Flags == 2, "extended Insert and modifier up");
            var paste = NativeOutput.Build("x", "ctrl-v", "none");
            Check(paste.Length == 4 && paste[0].Data.Key.Vk == 0x11 && paste[1].Data.Key.Vk == 0x56 &&
                paste[2].Data.Key.Flags == 2 && paste[3].Data.Key.Flags == 2, "Ctrl V up/down");
            Console.WriteLine($"PASS: {count} checks; no COM, Clipboard or SendInput calls.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
