# Orchard

Make iPhone, iPad and Mac apps on a Windows PC, without owning a Mac.

Apple only lets its apps be built on a Mac. Orchard gets around that by borrowing one: it sends your app to one of GitHub's cloud Macs, which builds it and sends the finished app back. That's free for apps whose code is public on GitHub.

Orchard is three tools in one window:

- **A visual designer.** Drag texts, buttons, pictures, switches, lists and stacks onto a phone-shaped preview and set their colors, sizes and spacing. Every piece also has a box for your own Swift, so the designer never limits what the app can do.
- **A code editor.** Every file of the app opens in a tab, with Swift coloring, line numbers and find (Ctrl+F). The designer writes ordinary SwiftUI code, and you can add files of your own beside it.
- **Build and deliver.** One button saves everything, builds the app on a cloud Mac, and brings back a Mac app, an iPhone and iPad app, and real screenshots of it running on an iPhone and an iPad. If the code has a mistake, the error shows up in plain text and a double-click takes you to the line.

## What you need

- Windows 10 or 11
- A free [GitHub](https://github.com) account
- [Git](https://git-scm.com) and the [GitHub tool](https://cli.github.com) (`gh`), signed in with `gh auth login`. The first build asks GitHub for one more permission (`workflow`, to send the app's build steps): press Enter in the window that opens and approve it in the browser

Orchard tells you in one sentence if any of these is missing.

## Download

Get `Orchard.exe` from the [Releases page](../../releases/latest) and run it. There's nothing to install.

## Using it

1. Press **New app** and give it a name. Orchard makes a folder for it with a first screen.
2. Design the screen: drag pieces from the left onto the preview, click a piece to change its settings on the right.
3. Press **Build on a cloud Mac**. The first build asks before putting the app's code on GitHub as a public page. The apps are ready in about two minutes; the messages at the bottom show what the Mac is doing.
4. The finished files land in the app's `Versions\Archive` folder and on its GitHub Releases page. The screenshots take longer (Apple's simulator is slow to start), so they arrive about eight minutes later and the iPhone one opens by itself. Keep Orchard open until then, and keep working meanwhile.

While a build is on its way, a yellow line above the messages shows a running clock and the latest news from the cloud Macs, so you can always tell it's still going. Sometimes GitHub's Macs are all busy and the build waits in line for a few minutes first; Orchard says so.

Each successful build needs a new version number (the **Version** box moves on by itself), so every build you've ever made is kept exactly as it was.

## Getting the app onto a device

- **Mac:** unzip the `macOS.zip` file. The first time, macOS blocks the app because it has no Apple signature: open System Settings, go to Privacy & Security and click **Open Anyway**.
- **iPhone and iPad:** plug the iPhone in and press **Install on my iPhone**. The installing tool, plumesign from [Impactor](https://github.com/claration/impactor), is built into Orchard.exe: nothing else to install, and nothing lost when Windows is reinstalled. The first time, if Apple's free **Apple Devices** app isn't on the PC, Orchard offers to install it from the Microsoft Store (it carries the iPhone's USB driver, which only Apple may hand out). Plug in the iPhone, unlock it and tap **Trust**.

  Apps are signed one of two ways:

  - **With a free Apple ID** (the default). Orchard asks for the Apple ID and its password in its own boxes (the password shows as dots and goes only to Apple), and for Apple's code if Apple sends one. Later installs don't ask again. Apps stop working after 7 days: press Install again to renew them. Every Windows tool signs free accounts by imitating Xcode, and Apple sometimes locks accounts that sign in that way, so **use a spare Apple ID**, not your main one.
  - **With Apple's paid developer program** ($99 a year). Press **Apple developer account** and give Orchard an App Store Connect API key (a Team key with the Admin role, made under Users and Access > Integrations in App Store Connect). The cloud Mac then signs the app with Apple's own tools, so there's no Apple ID sign-in to lock, and apps last a year. Press Install once with the iPhone plugged in to register it with your account, then build. The key is kept encrypted for your Windows user, and each app's GitHub page gets it as secrets that only its cloud builds can read.

  The first time, on the iPhone: trust yourself under Settings > General > VPN & Device Management (free Apple ID only), and turn on Settings > Privacy & Security > Developer Mode (the phone restarts). Putting an app on the App Store isn't handled yet.

## Good to know

- The designer's preview is a rough picture drawn by Windows. The screenshots from each cloud build show the real thing.
- A screen made in the designer is saved as two files: `Name.screen.json` (the design) and `Name.swift` (the code made from it). Change the design, not that Swift file, because saving the design writes the Swift file again.
- Everything about the app (name, version, which devices, minimum iOS version) is in its `project.yml` file, which you can edit in Orchard.
- The steps the cloud Mac follows are in the app's `.github\workflows\build.yml`. When a newer Orchard has better steps, it replaces that file at the next build. To keep changes of your own, change the file's first line.
- Orchard also works without its window, for scripts: `Orchard.exe new "My App"` and `Orchard.exe build "folder" --publish`.

## Building Orchard itself

You need the .NET 8 SDK and the GitHub tool (`gh`). Run `publish.ps1`; it fetches plumesign from Impactor's release (checked against its known hash), makes `Orchard.exe` and keeps a copy of every version in `Versions\Archive`.

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).

Orchard.exe includes plumesign from [Impactor](https://github.com/claration/impactor), Copyright 2025 Samara M, under the MIT License: see [LICENSE-Impactor.txt](src/Orchard/Tools/LICENSE-Impactor.txt).
