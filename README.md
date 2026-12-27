# People App

![Screenshot](docs/screenshots/people_light_acrylic.png)
![Screenshot](docs/screenshots/people_dark_acrylic.png)

A modern, unified messaging application built for Windows 11. It brings together conversations from various platforms into a single, cohesive, and beautiful native experience. Built using WinUI 3, Windows App SDK, C#, and .NET 10, the application leverages the Fluent Design System to provide fluid animations, dynamic theming, and responsive layouts.

**People is an unofficial client.** It is not made by, endorsed by or connected with WhatsApp or Meta. It joins your WhatsApp account as a linked device, as WhatsApp's own desktop apps do. WhatsApp may restrict accounts that use unofficial clients, so use it at your own risk.

## Features

* Unified Messaging: Aggregate messages from multiple platforms into one central hub.
* Native Windows 11 Experience: Implements Fluent Design principles including Mica backdrops, rounded corners, and native typography.
* Responsive Master-Detail Layout: Seamlessly adapts to wide desktop monitors and narrow window sizes with dynamic navigation and page transitions.
* Accessibility First: Full support for keyboard navigation, screen readers via UI Automation, and high contrast themes.
* Quick Reply Flyout: Access your recent conversations quickly from the system tray without opening the full application window.
* Customizable Appearance: Choose between Light, Dark, or System themes, and configure transparency effects.

## Roadmap

* Version 1.0 (Current): WhatsApp integration, core UI framework, system tray integration, and settings management.
* Version 2.0: SMS integration via Android Companion, Telegram and Signal support, and global keyboard shortcuts.
* Future Versions: Support for Discord and Matrix protocols.

## Requirements

These are the versions the build was tested with on 27 December 2026.

| What | Version or part |
|---|---|
| Windows | Windows 11, x64. Arm64 and x86 builds don't include the WhatsApp bridge. |
| Visual Studio | Visual Studio 2026 (Community 18.13), with two workloads: **WinUI application development** and **Desktop development with C++**. The C++ workload brings the MSVC x64 build tools and the Windows 11 SDK (10.0.26100) that the bridge needs. |
| .NET SDK | The one Visual Studio 2026 installs (tested: 11.0.101). The projects target .NET 10. |
| Rust | [rustup](https://rustup.rs) with its default Windows host, `x86_64-pc-windows-msvc`. The first build installs Rust 1.99.1 itself, as `rust-toolchain.toml` asks. |
| Git | Any recent version. |
| Developer Mode | On, so that Visual Studio can install the app it builds: in Windows Settings, search for "Developer Mode". |

## Get the code

The app and its WhatsApp bridge are two repositories. Clone them side by side into one folder, with exactly these folder names, because the app's build looks for the bridge in `..\native`:

```powershell
mkdir People-src
cd People-src
git clone https://github.com/ashishkupadhyay/People11.git People
git clone https://github.com/ashishkupadhyay/whatsapp-bridge-for-people.git native
```

You get this layout:

```
People-src\
  People\   this repository: the app (People.slnx)
  native\   the bridge: whatsapp-bridge\ (Rust) and whatsapp-rust-local\ (the WhatsApp library it uses)
```

## Build and run

1. Open `People\People.slnx` in Visual Studio.
2. Pick **Release** (or Debug) and **x64** in the toolbar. **People** is the startup project.
3. Build the solution (Ctrl+Shift+B). The first build also builds the bridge, `whatsapp_bridge.dll`, with `native\whatsapp-bridge\build_rust.bat`: Cargo downloads its crates and compiles them, which took 15 to 19 minutes on the test PC, and the app took 2 minutes more. Later builds rebuild the bridge only when its Rust files changed.
4. Start People with F5, or Ctrl+F5 without the debugger. Visual Studio installs the app and opens it.

To build the bridge by hand instead, run `native\whatsapp-bridge\build_rust.bat` in a terminal, then build the app. To build the app without touching the bridge, add `-p:BuildWhatsAppBridge=false` to an MSBuild command line.

## First start

People shows a QR code. On your phone, open WhatsApp, go to **Settings**, then **Linked devices**, then **Link a device**, and scan the code. Your chats then come from your phone.

## If the build fails

| Message | What to do |
|---|---|
| `PEOPLE004`: the WhatsApp bridge isn't here | The bridge repository is missing, or isn't in a folder named `native` next to `People`. Clone it as shown in [Get the code](#get-the-code). |
| `PEOPLE005`: whatsapp_bridge.dll didn't build | Run `native\whatsapp-bridge\build_rust.bat` in a terminal to see the real error. `'cargo' is not recognized`: install rustup, then restart Visual Studio. `vcvars64.bat not found`: add the **Desktop development with C++** workload in the Visual Studio Installer. |
| `MSB3030`: could not copy `whatsapp_bridge.dll` | An older checkout, whose build doesn't build the bridge itself. Run `native\whatsapp-bridge\build_rust.bat`, then build again. |
| Visual Studio says Developer Mode is needed | Turn on Developer Mode (see [Requirements](#requirements)), then press F5 again. |
| People says "This build of People doesn't fit its engine" | The app and the bridge come from different versions. Pull both repositories, then build again. |