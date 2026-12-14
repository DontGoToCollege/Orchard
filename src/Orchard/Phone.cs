using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Orchard;

/// <summary>
/// Puts the newest iOS.ipa on the owner's iPhone with plumesign from Impactor (github.com/claration/impactor, MIT), which ships
/// inside Orchard.exe. With a paid Apple developer account (see Apple) the cloud Mac already signed the app, so it's only installed.
/// Without one, plumesign signs it with a free Apple ID through Apple's private sign-in. The phone is reached through Apple Devices.
/// </summary>
public static class Phone
{
    // Raise with the plumesign version publish.ps1 fetches, so a new one is unpacked beside the old.
    const string Tool = "plumesign-2.7.3.exe";

    // Where plumesign keeps the signed-in free Apple ID.
    static readonly string Accounts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PlumeImpactor", "accounts.json");

    /// <param name="askText">A question box; the bool hides what's typed.</param>
    public static async Task Install(string dir, Action<string> log, Func<string, bool> ask, Func<string, bool, string> askText)
    {
        if (!AppleDevicesRunning())
        {
            // Apple's app carries the iPhone's USB driver, which only Apple may hand out, so it can't ship inside Orchard.
            if (!ask("Orchard reaches the iPhone through Apple's free Apple Devices app, which isn't on this PC. " +
                     "Install it from the Microsoft Store now (this accepts the Store's terms for it)?")) return;
            log("Installing Apple Devices from the Microsoft Store...");
            var r = await Cloud.Run(Path.GetTempPath(), "winget", "install", "--id", "9NP83LWLPZ9K", "--source", "msstore",
                "--accept-package-agreements", "--accept-source-agreements", "--silent");
            if (r.Code != 0 && !AppleDevicesRunning())
            {
                log("Apple Devices didn't install: " + (r.Out + "\n" + r.Err).Trim().Split('\n')[^1]);
                return;
            }
            log("Apple Devices is installed. Plug in the iPhone, unlock it and tap Trust if it asks, then press Install on my iPhone again.");
            return;
        }

        var udid = await Task.Run(PluggedIn);
        if (udid == null) { log("No iPhone found. Plug it in with a cable, unlock it, and tap Trust if it asks."); return; }

        var ipa = Path.Combine(dir, Cloud.Id(dir) + "-iOS.ipa");
        if (Apple.Load() is { } paid)
        {
            // Checked before the app exists, so a new iPhone can be registered ahead of the first build.
            if (await paid.Register(AppleUdid(udid), "iPhone " + udid[^4..]))
            {
                log("This iPhone is now registered with your Apple developer account. Build (so the app is signed for it), then Install.");
                return;
            }
            if (!File.Exists(ipa)) { log("There's no iPhone app yet. Build on a cloud Mac first."); return; }
            log($"Installing {Path.GetFileName(ipa)} (signed by the cloud Mac with your developer account)...");
            if (await RunTool($"device -u {udid} -i \"{ipa}\"", log) == 0) log("Installed. Open it on the iPhone.");
            else log("It didn't install. If this build was made before the iPhone was registered, build once more.");
            return;
        }

        if (!File.Exists(ipa)) { log("There's no iPhone app yet. Build on a cloud Mac first."); return; }
        if (!File.Exists(Accounts) || !File.ReadAllText(Accounts).Contains('@'))
        {
            var id = askText("Your Apple ID (email). A spare Apple ID just for signing apps is safest: Apple sometimes locks accounts that sign in this way.", false);
            if (id == "") return;
            if (!Regex.IsMatch(id, @"^[^\s""&|<>^%]+@[^\s""&|<>^%]+$")) { log("That doesn't look like an email address."); return; }
            var password = askText($"Password for {id}. It goes only to Apple.", true);
            if (password == "") return;
            log("Signing in to Apple...");
            // plumesign reads the password first, then Apple's code if Apple asks for one.
            var code = await RunTool($"account login -u \"{id}\"", log, password,
                prompt => askText("Apple sent a code to your devices. Type it here (or type sms to get it by text message):", false));
            if (code != 0) { log("The sign-in didn't work, so nothing was installed."); return; }
        }
        log($"Signing {Path.GetFileName(ipa)} with your Apple ID and installing it...");
        if (await RunTool($"sign -p \"{ipa}\" --apple-id --register-and-install --udid {udid}", log) == 0)
            log("Installed. The first time, on the iPhone: trust yourself under Settings > General > VPN & Device Management, " +
                "and turn on Settings > Privacy & Security > Developer Mode. With a free Apple ID, install again within 7 days to keep it working.");
        else log("It didn't install. The messages above say why.");
    }

    /// <summary>Runs plumesign out of sight, its messages going to Orchard's. Typed answers are fed to it, never shown.</summary>
    static async Task<int> RunTool(string args, Action<string> log, string? first = null, Func<string, string>? answer = null)
    {
        var psi = new ProcessStartInfo(Unpack(), args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // plumesign tells everything, down to each web connection, unless asked not to.
        psi.Environment["RUST_LOG"] = "info";
        using var p = Process.Start(psi)!;
        if (first != null) p.StandardInput.WriteLine(first);
        void Line(string? l)
        {
            if (l == null) return;
            // Each line starts with "[time LEVEL source] ", and the password prompt has no line of its own.
            l = Regex.Replace(l, @"^\[[^\]]*\]\s*", "").Replace("Enter password: ", "").Trim();
            if (l == "") return;
            if (answer != null && l.StartsWith("Enter") && l.Contains("code")) p.StandardInput.WriteLine(answer(l));
            else log(l);
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    /// <summary>plumesign, copied out of Orchard.exe the first time it's needed.</summary>
    static string Unpack()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orchard", Tool);
        using var inside = Assembly.GetExecutingAssembly().GetManifestResourceStream("plumesign.exe")!;
        if (File.Exists(file) && new FileInfo(file).Length == inside.Length) return file;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var to = File.Create(file)) inside.CopyTo(to);
        return file;
    }

    static bool AppleDevicesRunning()
    {
        try
        {
            using var c = new TcpClient();
            return c.ConnectAsync("127.0.0.1", 27015).Wait(1000) && c.Connected;
        }
        catch { return false; }
    }

    /// <summary>The ID of the iPhone plugged in by cable, asked of Apple Devices' device service (usbmuxd). Null when there's none.</summary>
    static string? PluggedIn()
    {
        using var c = new TcpClient("127.0.0.1", 27015);
        using var s = c.GetStream();
        var ask = Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict><key>MessageType</key><string>ListDevices</string><key>ClientVersionString</key><string>Orchard</string><key>ProgName</key><string>Orchard</string></dict></plist>""");
        // A 16-byte header: total length, version 1 (XML), message 8 (plist), tag.
        var head = new[] { 16 + ask.Length, 1, 8, 1 }.SelectMany(BitConverter.GetBytes).ToArray();
        s.Write(head.Concat(ask).ToArray());
        var top = new byte[16];
        s.ReadExactly(top);
        var body = new byte[BitConverter.ToInt32(top, 0) - 16];
        s.ReadExactly(body);
        return Usb(Encoding.UTF8.GetString(body));
    }

    /// <summary>The first cable-connected device's serial number in a usbmuxd device list.</summary>
    public static string? Usb(string plist)
    {
        static string? Get(XElement dict, string key) =>
            dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault()?.Value;
        return XDocument.Parse(plist).Descendants("dict")
            .Where(d => Get(d, "ConnectionType") == "USB")
            .Select(d => Get(d, "SerialNumber")).FirstOrDefault(n => !string.IsNullOrEmpty(n));
    }

    /// <summary>Newer iPhones' IDs come without the dash Apple's website and API use (8 characters, a dash, 16).</summary>
    public static string AppleUdid(string serial) =>
        Regex.IsMatch(serial, "^[0-9A-Fa-f]{24}$") ? serial[..8] + "-" + serial[8..] : serial;
}
