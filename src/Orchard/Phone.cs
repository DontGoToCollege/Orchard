using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Orchard;

/// <summary>
/// Signs the newest iOS.ipa with the owner's Apple ID and installs it on their iPhone, with plumesign from Impactor
/// (github.com/claration/impactor, MIT), which ships inside Orchard.exe. The phone is reached through Apple's Apple Devices app.
/// </summary>
public static class Phone
{
    // Raise with the plumesign version publish.ps1 fetches, so a new one is unpacked beside the old.
    const string Tool = "plumesign-2.7.3.exe";

    // Where plumesign keeps the signed-in Apple ID.
    static readonly string Accounts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PlumeImpactor", "accounts.json");

    public static async Task Install(string dir, Action<string> log, Func<string, bool> ask, Func<string, string> askText)
    {
        var ipa = Path.Combine(dir, Cloud.Id(dir) + "-iOS.ipa");
        if (!File.Exists(ipa)) { log("There's no iPhone app yet. Build on a cloud Mac first."); return; }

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

        var tool = Unpack();
        // The first time, plumesign needs to know the Apple ID; it asks for the password and Apple's code in its own window.
        var login = "";
        if (!File.Exists(Accounts))
        {
            var id = askText("Your Apple ID (email). Its password and Apple's code are asked for in the window that opens next, and only sent to Apple:");
            if (id == "") return;
            if (!Regex.IsMatch(id, @"^[^\s""&|<>^%]+@[^\s""&|<>^%]+$")) { log("That doesn't look like an email address."); return; }
            login = $"\"{tool}\" account login -u \"{id}\" && ";
        }
        var steps = $"{login}\"{tool}\" sign -p \"{ipa}\" --apple-id --register-and-install";
        Process.Start(new ProcessStartInfo("cmd.exe", $"/s /c \"{steps} & echo. & pause\"") { UseShellExecute = true });
        log($"Installing {Path.GetFileName(ipa)} on the iPhone in the window that just opened. " +
            "The first time, on the iPhone: trust yourself under Settings > General > VPN & Device Management, and turn on Settings > Privacy & Security > Developer Mode.");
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
}
