using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Orchard;

/// <summary>
/// Signs the newest iOS.ipa with the owner's Apple ID and installs it on their iPhone, using xtool (github.com/xtool-org/xtool)
/// inside WSL. The phone is reached through the Apple Devices app on Windows, so no USB passthrough is needed.
/// </summary>
public static class Phone
{
    // Run in a window the owner can see, because xtool asks questions there: the Apple ID sign-in, and which device if there are several.
    const string Script = """
        #!/bin/bash
        # Orchard: gets xtool once, signs in once, then signs and installs the app on the iPhone.
        export APPIMAGE_EXTRACT_AND_RUN=1 PATH="$HOME/.local/bin:$PATH"
        finish() { echo; read -rp "Press Enter to close this window." _; exit "$1"; }
        ipa="$(wslpath -a "$1")"
        if ! command -v xtool >/dev/null; then
          echo "Getting xtool (only the first time)..."
          mkdir -p ~/.local/bin && curl -fL --progress-bar "https://github.com/xtool-org/xtool/releases/latest/download/xtool-$(uname -m).AppImage" -o ~/.local/bin/xtool.part \
            && chmod +x ~/.local/bin/xtool.part && mv ~/.local/bin/xtool.part ~/.local/bin/xtool || finish 1
        fi
        if ! xtool auth status | grep -q "Logged in"; then
          echo "Sign in to Apple (only the first time). Choose 1 (Password) unless you pay for Apple's developer program."
          xtool auth login || finish 1
        fi
        # The Apple Devices app on Windows listens on port 27015; WSL reaches it on 127.0.0.1 in mirrored networking.
        for host in 127.0.0.1 $(ip route list default 2>/dev/null | awk '{print $3}'); do
          if timeout 2 bash -c "</dev/tcp/$host/27015" 2>/dev/null; then export USBMUXD_SOCKET_ADDRESS="$host:27015"; break; fi
        done
        if [ -z "$USBMUXD_SOCKET_ADDRESS" ]; then
          echo "Can't reach the Apple Devices app on Windows from WSL. Restart the PC and try again."
          finish 1
        fi
        echo "Plug in the iPhone and unlock it. Installing $(basename "$ipa")..."
        xtool install "$ipa"
        code=$?
        [ $code -eq 0 ] && echo "Done. The first time, on the iPhone: trust yourself under Settings > General > VPN & Device Management, and turn on Settings > Privacy & Security > Developer Mode."
        finish $code
        """;

    public static async Task Install(string dir, Action<string> log, Func<string, bool> ask)
    {
        var ipa = Path.Combine(dir, Cloud.Id(dir) + "-iOS.ipa");
        if (!File.Exists(ipa)) { log("There's no iPhone app yet. Build on a cloud Mac first."); return; }

        if (!AppleDevicesRunning())
        {
            log("Orchard talks to the iPhone through Apple's free Apple Devices app. Install it from the Microsoft Store, open it once, plug in the iPhone and tap Trust on it. Then press Install again.");
            if (ask("Open the Microsoft Store at Apple Devices now?"))
                Process.Start(new ProcessStartInfo("ms-windows-store://search/?query=Apple%20Devices") { UseShellExecute = true });
            return;
        }

        var ready = false;
        try { ready = (await Cloud.Run(Path.GetTempPath(), "wsl.exe", "-e", "true")).Code == 0; } catch { }
        if (!ready)
        {
            log("Installing on an iPhone needs WSL (Linux inside Windows), which isn't set up yet.");
            if (ask("Set up WSL now? Windows asks for permission, it takes a few minutes, and then the PC needs a restart. " +
                    "When Ubuntu first opens, it asks you to make a user name and password for it."))
                Process.Start(new ProcessStartInfo("wsl.exe", "--install") { UseShellExecute = true });
            return;
        }

        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
        if (WithMirrored(File.Exists(config) ? File.ReadAllText(config) : "") is { } changed)
        {
            if (!ask("WSL has to share this PC's network so it can reach the Apple Devices app (WSL's \"mirrored\" networking). " +
                     "Turn that on? WSL restarts, which stops anything running in it.")) return;
            File.WriteAllText(config, changed);
            await Cloud.Run(Path.GetTempPath(), "wsl.exe", "--shutdown");
            log("WSL now shares this PC's network.");
        }

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "orchard-phone")).FullName;
        // Linux can't run a script with Windows line endings.
        File.WriteAllText(Path.Combine(folder, "install.sh"), Script.Replace("\r\n", "\n") + "\n");
        Process.Start(new ProcessStartInfo("wsl.exe", $"--cd \"{folder}\" -e bash install.sh \"{ipa}\"") { UseShellExecute = true });
        log($"Installing {Path.GetFileName(ipa)} on the iPhone in the window that just opened. The first time, it asks for your Apple ID there.");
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

    /// <summary>The .wslconfig text with mirrored networking turned on, or null when it already is.</summary>
    public static string? WithMirrored(string text)
    {
        if (Regex.IsMatch(text, @"(?im)^[ \t]*networkingMode[ \t]*=[ \t]*mirrored[ \t]*\r?$")) return null;
        var setting = new Regex(@"(?im)^([ \t]*networkingMode[ \t]*=)[^\r\n]*");
        if (setting.IsMatch(text)) return setting.Replace(text, "${1}mirrored", 1);
        var section = new Regex(@"(?im)^[ \t]*\[wsl2\][ \t]*");
        if (section.IsMatch(text)) return section.Replace(text, "$0\nnetworkingMode=mirrored", 1);
        return (text.Trim() == "" ? "" : text.TrimEnd() + "\n\n") + "[wsl2]\nnetworkingMode=mirrored\n";
    }
}
