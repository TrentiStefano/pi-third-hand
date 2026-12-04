# Pi Third Hand

Pi Third Hand adds **computer use for Windows** to the Pi coding agent. Pi can launch a desktop app, operate its controls in the background, and verify workflows for a local development build. A colored border shows which window Pi is controlling.

## Install

You need Pi 1.7 or newer, Node.js 22.19 or newer, Windows PowerShell 5.1, and an interactive Windows desktop.

Install from npm when the package is published:

```powershell
pi install npm:pi-third-hand
```

To try a checkout for one Pi session, run this from its root:

```powershell
pi -e .
```

Run `pi` after installing. If Pi is already open, run `/reload` in that session. You can also install from the repository with `pi install git:github.com/TrentiStefano/pi-third-hand` when the package files are available there.

## Use it

Ask Pi to launch an app or run `/windows-attach` to approve one that's already open. Run `/windows-detach` to release control. To test a local build, try this prompt with the path to your own executable:

> Launch `C:\Projects\Example\build\Example.exe`. Open Settings, change the display name to Test, save it, and verify the name after reopening Settings. Include diagnostics if a check fails.

Ask Pi to launch an app by name and describe the task. For example, “Open Character Map and tell me which font is selected.” Pi can look up an installed app, launch it, and take control of its new window without another prompt. The launcher supports packaged Start apps, desktop Start shortcuts with a direct executable and no arguments, and selected Windows utilities. An app may come to the foreground as it opens. The launcher grants control only when it can identify a new process and a single window. When an app reuses an existing process, select its window with `/windows-attach`.

For a development build, give Pi the full local `.exe` path. `launch_exe` asks you to confirm the resolved file, verifies its contents immediately before launch, and only attaches a window from that new executable process. This supports testing an app directly from its build folder.

A turquoise-to-violet border follows the window Pi controls. Clicks go through the border, and other windows can cover it. The border disappears when the run ends, the target closes, or you run `/windows-detach`. Pi leaves the launched app open. Pi's normal abort cancels the helper. An action Windows already received can still finish, so inspect the target before repeating it.

## How it works

The Pi extension calls a bundled Windows PowerShell helper and uses Windows UI Automation to discover controls and invoke their supported patterns. It uses targeted Win32 messages for compatible native controls and captures the approved window as a PNG. Standard controls in WPF and WinForms often expose usable automation patterns. The coverage of Flutter and other custom-drawn interfaces depends on the accessibility information each app exposes.

The tool reads the accessibility tree, captures the approved window as a PNG, and acts on fresh control references. It supports invoke, replace text, select, toggle, expand, collapse, and scroll when the control supports the operation. Text replacement is read back before being reported as verified. Other actions report delivery and require inspection to establish the result. Unexpected foreground changes within the target app revoke approval. Opening an owned modal dialog or returning to its owner can move focus as part of the app’s normal behavior.

### Follow a dialog

Pi follows a visible modal dialog, such as a file picker or confirmation prompt, when Windows identifies it as owned by the approved window and running in the same process. The border moves to the dialog and follows nested dialogs. As each dialog closes, the border returns to the previous dialog or the approved window. If Windows shows several eligible dialogs, Pi follows the foreground one and pauses when it cannot identify a single target.

Ask Pi to inspect the new window after opening or dismissing a dialog. An earlier selector, control reference, or screenshot cannot send input to a different window. Modeless windows, unowned windows, and dialogs hosted in another process require their own `/windows-attach` approval if they can be attached. A foreground gesture still requires local confirmation.

### Verify a workflow

The inspection includes each control’s Windows `AutomationId`, name, role, enabled state, and visibility. Select a control by an exact `automationId`, `name`, or `role`. Combine fields if a selector matches more than one control. Use `act` with a selector or a fresh reference, `wait` for a state that can arrive later, and `assert` for an immediate check. Waits are capped at 10 seconds.

For example, after clicking Save, ask Pi to wait for the control with `AutomationId` `SaveStatus`, then assert that the editor with `AutomationId` `ProjectName` contains the expected value. Checks support presence, absence, visibility, enabled state, and exact values. Failures report what the selector matched so Pi can distinguish a wrong value from a missing control.

Ask Pi to include failure diagnostics, or pass `evidence: true` to `assert` or `wait`. When the check fails, the same tool result includes a PNG of the approved window and an accessibility summary of up to 30 controls. The original failure is preserved if either diagnostic is unavailable. Successful checks skip collection. The screenshot and summary are returned through Pi’s normal tool results and may be retained in session history. The package creates no separate report files. Use `capture` separately when you need coordinates for a foreground gesture.

### Borrow focus for one gesture

Background control remains the default. When an accessibility action is unavailable, Pi can ask you to borrow focus for one click, double-click, right-click, drag, scroll, keyboard chord, or short line of text in the approved window. Try asking Pi to drag an item within the app and confirm the foreground gesture when prompted. Pointer gestures use the latest screenshot, and Pi checks that their points still belong to the approved window. If the last action might already have worked, Pi must inspect or capture the window before another foreground attempt.

Keep the mouse buttons and modifier keys released while Pi carries out the gesture. Pi attempts to restore the previous foreground window and pointer position afterward if you have not intervened. Windows can deny the focus change, in which case you can bring the app forward yourself, or deny delivery to an elevated window. If a gesture is interrupted after Windows accepted some input, inspect the app before trying again. Touch gestures, OCR, and hidden desktops are outside this release.

A minimized window needs manual restoration. Only request screenshots you intend Pi to see. Like other Pi tool results, screenshots and window text may be sent to the configured model and retained in Pi history.

RPC is off by default. A local development client that owns the RPC pipe can set `PI_THIRD_HAND_LOCAL_RPC=1` to exercise the extension. Keep it off in sessions shared with remote clients.

## Verify the package

```powershell
npm test
$env:PI_THIRD_HAND_TEST_WINDOWS = '1'
npm test
Remove-Item Env:PI_THIRD_HAND_TEST_WINDOWS
```

The opt-in tests open two small non-activating Windows forms for background input testing and launch a fresh Character Map window from its executable path to test app identification and the control border. They close the test windows after verification.

For live foreground testing, set `PI_THIRD_HAND_TEST_FOREGROUND=1` before running the same test command. The WPF fixture opens two disposable windows and checks that text and a drag reach its target, focus returns to its other window, and the pointer returns to its original position. If Windows blocks the fixture from taking focus at startup, activate the window whose title ends in `previous` while the test waits.

Set `PI_THIRD_HAND_TEST_RPC_CLI` to the installed Pi JavaScript CLI entry point to also test assertions, failure evidence, and dialog handling through a real Pi RPC session. The test uses an offline model fixture and its own temporary Pi directory. It opens nested confirmation dialogs and a native Windows file picker, and checks that the border follows each transition.

## Package a release

Run `npm test` and the opt-in Windows tests, then run `npm pack --dry-run` to review the payload and `npm pack` to create the release tarball. The `pi-package` keyword makes the published npm package eligible for the [Pi package gallery](https://pi.dev/packages).

Liked this package? Check out my other Pi projects:

- [PiFrame](https://trentistefano.github.io/PiFrame/)
