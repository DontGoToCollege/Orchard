using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

        if (busy) { log("Orchard is still getting ready for the iPhone. Wait for it to finish."); return; }
        busy = true;
        try { if (!await SetUpLinux(log, ask)) return; }
        finally { busy = false; }

        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "orchard-phone")).FullName;
        // Linux can't run a script with Windows line endings.
        File.WriteAllText(Path.Combine(folder, "install.sh"), Script.Replace("\r\n", "\n") + "\n");
        Process.Start(new ProcessStartInfo("wsl.exe", $"-d {Distro} --cd \"{folder}\" -e bash install.sh \"{ipa}\"") { UseShellExecute = true });
        log($"Installing {Path.GetFileName(ipa)} on the iPhone in the window that just opened. The first time, it asks for your Apple ID there.");
    }

    // Orchard keeps its own Linux, apart from any the owner has, so setting it up asks for no user name or password and changes nothing of theirs.
    const string Distro = "Orchard";
    const string Ubuntu = "https://cloud-images.ubuntu.com/wsl/releases/24.04/current/";
    static readonly HttpClient http = new();
    static bool busy;

    static async Task<bool> Wsl(params string[] args)
    {
        try { return (await Cloud.Run(Path.GetTempPath(), "wsl.exe", args)).Code == 0; }
        catch { return false; }
    }

    /// <summary>Sets up WSL, Orchard's own Linux and WSL's mirrored networking, whichever are missing. True when all are ready.</summary>
    static async Task<bool> SetUpLinux(Action<string> log, Func<string, bool> ask)
    {
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
        if (!await Wsl("--status"))
        {
            if (!ask("Installing on an iPhone needs WSL (Linux inside Windows). Orchard sets it all up by itself: " +
                     "Windows asks for permission once, and the PC may need a restart. Go ahead?")) return false;
            log("Setting up WSL (a few minutes)...");
            try
            {
                using var p = Process.Start(new ProcessStartInfo("wsl.exe", "--install --no-distribution") { UseShellExecute = true, Verb = "runas" })!;
                await p.WaitForExitAsync();
            }
            catch (System.ComponentModel.Win32Exception) { log("Windows wasn't given permission, so WSL wasn't set up."); return false; }
            if (!await Wsl("--status")) return Restart(log, ask);
        }

        if (!await Wsl("-d", Distro, "-e", "true"))
        {
            var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
            var name = $"ubuntu-noble-wsl-{arch}-wsl.rootfs.tar.gz";
            var image = Path.Combine(Path.GetTempPath(), name);
            try
            {
                log("Getting Orchard's own Linux (about 350 MB, only the first time)...");
                await Download(Ubuntu + name, image, log);
                string hash;
                await using (var f = File.OpenRead(image)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
                if (!(await http.GetStringAsync(Ubuntu + "SHA256SUMS")).Contains($"{hash}  {name}"))
                {
                    log("The Linux download came out damaged. Press Install again to retry.");
                    return false;
                }
                log("Setting up Orchard's Linux...");
                var home = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orchard", "Linux")).FullName;
                var import = await Cloud.Run(Path.GetTempPath(), "wsl.exe", "--import", Distro, home, image, "--version", "2");
                if (import.Code != 0)
                {
                    // Older wsl.exe writes UTF-16 whatever WSL_UTF8 says.
                    log("Setting up Orchard's Linux didn't work: " + (import.Err != "" ? import.Err : import.Out).Replace("\0", ""));
                    return Restart(log, ask);
                }
            }
            finally { File.Delete(image); }
        }

        if (WithMirrored(File.Exists(config) ? File.ReadAllText(config) : "") is { } changed)
        {
            // A .wslconfig the owner already has is theirs: ask before changing it. Without one, nobody has set WSL up their way yet.
            if (File.Exists(config) && !ask("Orchard's Linux has to share this PC's network to reach the Apple Devices app (WSL's \"mirrored\" networking). " +
                                            "Turn that on in your WSL settings? WSL restarts, which stops anything running in it.")) return false;
            File.WriteAllText(config, changed);
            await Wsl("--shutdown");
        }
        return true;
    }

    /// <summary>WSL that was only just set up works after a restart. Always false: nothing more can happen before it.</summary>
    static bool Restart(Action<string> log, Func<string, bool> ask)
    {
        log("Windows needs a restart to finish setting up WSL. Afterwards, press Install on my iPhone again.");
        if (ask("Restart the PC now? Save your work in other programs first."))
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        return false;
    }

    static async Task Download(string url, string file, Action<string> log)
    {
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        var total = r.Content.Headers.ContentLength ?? 0;
        await using var from = await r.Content.ReadAsStreamAsync();
        await using var to = File.Create(file);
        var buffer = new byte[1 << 16];
        long got = 0;
        var said = 0;
        for (int n; (n = await from.ReadAsync(buffer)) > 0;)
        {
            await to.WriteAsync(buffer.AsMemory(0, n));
            got += n;
            if (total > 0 && got * 10 / total > said) log($"Downloaded {(said = (int)(got * 10 / total)) * 10}%");
        }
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
