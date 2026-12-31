# People.App.Tests

Tests of the app project itself (`People`): view models that use WinUI, theme resources, and bubbles drawn with `RenderTargetBitmap` in this app's own window. `People.Core.Tests` can't run these, because WinUI objects need a WinUI app and its UI thread.

**Status, 31 Dec 2026: in `People.slnx` in `people11-e2`; built and run, 18 of 18 pass.** The tester said yes to it on 31 Dec: "Make one for People.App.Tests too." It isn't deployed with People: `Deploy Solution` deploys only People. The solution builds it in Debug only, so a Release Rebuild and Deploy takes no longer than before.

## What it is

It has the shape of Visual Studio's "Unit Test App (WinUI in Desktop)" ([Microsoft Learn: Test apps built with the Windows App SDK and WinUI 3](https://learn.microsoft.com/windows/apps/winui/winui3/testing/)):

- MSTest starts this packaged WinUI app.
- `UnitTestApp` opens one window.
- Tests marked `[UITestMethod]` run on that window's UI thread.

Packages and resources:

- It uses only packages the solution already has, in the same versions: MSTest 4.0.2, Microsoft.TestPlatform.TestHost 18.0.1, Windows App SDK 2.5.4-experimental and SDK BuildTools 10.0.28000.2705. All of them are in the local NuGet cache, so nothing is downloaded.
- It is its own package, with a made-up identity, and never part of People's package.
- It links People's `Resources.resw`, so `AppStrings` finds the same words.
- It links `People.Core.Tests`' `FakeEngine`, so both test projects use the same made-up chats.

## To build and run it

1. It is in `People.slnx`, with the same x64, x86 and ARM64 platform lines as `People` (done 31 Dec).
2. Build it on x64: `dotnet build People\People.App.Tests\People.App.Tests.csproj -c Debug -p:Platform=x64`.
3. Run it from Test Explorer, or from a terminal as Test Explorer does: `vstest.console.exe` (in Visual Studio's `Common7\IDE\Extensions\TestPlatform`) with `People\People.App.Tests\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\People.App.Tests.build.appxrecipe /Platform:x64`. It registers the test app's own package and starts it; it needs Developer Mode, which People's own deploy already uses. `dotnet test` doesn't work: it loads the tests without the packaged app, and every WinUI type fails (`REGDB_E_CLASSNOTREG`).

What the first build needed (31 Dec):

- `UnitTestApp.xaml` as the `ApplicationDefinition`: the WinUI SDK takes only `App.xaml` by default.
- Self-contained, as People: as a package it found no shared x64 .NET runtime, and Windows asked to install one.
- No SDK start-up code of its own (`WindowsAppSdkAutoInitialize` false): People.dll brings it, and two copies started DeploymentManager twice.
- The namespace `People.AppTests`: `People.App.Tests` made a namespace `People.App` that hid People's `App` class.
- Pictures read at the screen's scale: at 125 % a 40 epx square is 50 pixels.

## What it covers

These are the "no test" rows of `docs/whatsapp-docs/04-context/confirmed-behaviour.md` that need WinUI:

- `MessageFileStateTests`:
  - the user's own file that never reached the server never shows Download;
  - one cancelled while its copies are made keeps its file and Try again;
  - someone else's file that isn't here shows Download (d14 test, `UX-CHAT-118`);
  - the user's own video says "Preparing…", then "Preparing… 37%", under its ring, then how much went (`UX-CHAT-32`, e2).
- `VideoRulesTests`: which videos go as they are, and which get copies (`UX-CHAT-130`).
- `BubbleThemeTests` (`UX-COLOR-11`):
  - in a contrast theme, both bubbles have a 1 epx line;
  - in Light and Dark, a bubble is drawn with no line, read with `RenderTargetBitmap`.

The tests can't switch to a contrast theme: that is a Windows setting, and tests don't change it. Switching between the four contrast themes stays in the manual steps.

Next: the send panel's size line and its HD switch, and the chat list's mute bell and its "Muted until …" name. Made-up values only (Ana Silva, Ben, 491111@s.whatsapp.net, made-up.*).
