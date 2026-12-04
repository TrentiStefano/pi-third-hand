$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Get-LaunchableApps {
    $apps = @{}
    if (Get-Command Get-StartApps -ErrorAction SilentlyContinue) {
        foreach ($app in Get-StartApps -ErrorAction SilentlyContinue) {
            if ($app.AppID -match '^[a-zA-Z0-9._-]+![a-zA-Z0-9._-]+$') {
                $apps[$app.Name] = @{ name = $app.Name; target = $app.AppID; packaged = $true }
            }
        }
    }
    foreach ($folder in 'Programs', 'CommonPrograms') {
        $directory = [Environment]::GetFolderPath($folder)
        if (-not $directory) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $directory -Filter '*.lnk' -File -Recurse -ErrorAction SilentlyContinue) {
            if ($apps.ContainsKey($file.BaseName)) { continue }
            $apps[$file.BaseName] = @{ name = $file.BaseName; shortcut = $file.FullName; packaged = $false }
        }
    }
    $systemApps = @{ 'Notepad' = 'notepad.exe'; 'Paint' = 'mspaint.exe'; 'Calculator' = 'calc.exe'; 'Character Map' = 'charmap.exe' }
    foreach ($name in $systemApps.Keys) {
        $target = Join-Path ([Environment]::SystemDirectory) $systemApps[$name]
        if (-not $apps.ContainsKey($name) -and [IO.File]::Exists($target)) {
            $apps[$name] = @{ name = $name; target = $target; packaged = $false }
        }
    }
    return $apps
}

try {
    $request = [Console]::In.ReadToEnd() | ConvertFrom-Json
    if ($request.operation -eq 'list_apps') {
        @{ result = @((Get-LaunchableApps).Keys | Sort-Object) } | ConvertTo-Json -Compress
        return
    }
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing
    $sources = @(Join-Path $PSScriptRoot 'WindowsDesktop.cs')
    $references = @(
        [System.Windows.Automation.AutomationElement].Assembly.Location
        [System.Windows.Automation.AutomationPattern].Assembly.Location
        [System.Windows.Rect].Assembly.Location
        [System.Drawing.Bitmap].Assembly.Location
    )
    if ($request.operation -eq 'border') {
        Add-Type -AssemblyName System.Windows.Forms
        $sources += Join-Path $PSScriptRoot 'WindowBorder.cs'
        $references += [System.Windows.Forms.Form].Assembly.Location
    }
    if ($request.operation -eq 'foreground') {
        $sources += Join-Path $PSScriptRoot 'ForegroundGesture.cs'
    }
    Add-Type -Path $sources -ReferencedAssemblies $references
    if ($request.operation -eq 'list') {
        $result = [BackgroundWindows.Desktop]::List()
    } elseif ($request.operation -eq 'launch_exe') {
        if ($request.path -notmatch '^[a-zA-Z]:[\\/][^:\x00]+\.exe$' -or -not [IO.File]::Exists($request.path)) {
            throw 'The approved executable must be a local .exe file.'
        }
        $result = [BackgroundWindows.Desktop]::LaunchExecutable($request.path, $request.digest)
    } elseif ($request.operation -eq 'launch') {
        $app = (Get-LaunchableApps)[$request.app]
        if (-not $app) { throw 'The requested app is unavailable. Use list_apps to find the exact installed name.' }
        if ($app.shortcut) {
            $shell = New-Object -ComObject WScript.Shell
            $link = $shell.CreateShortcut($app.shortcut)
            if ($link.Arguments -or $link.TargetPath -notmatch '^[a-zA-Z]:\\.*\.exe$' -or -not [IO.File]::Exists($link.TargetPath)) {
                throw 'This Start shortcut needs arguments or does not point to a local application. Open it manually and attach the window.'
            }
            $app.target = $link.TargetPath
        }
        $result = [BackgroundWindows.Desktop]::Launch($app.target, $app.packaged, $false)
    } elseif ($request.operation -eq 'border') {
        $window = $request.window
        [BackgroundWindows.WindowBorder]::Run($window.handle, $window.pid, $window.started, $window.thread, $request.ownerPid)
        return
    } else {
        $window = $request.window
        $active = [BackgroundWindows.Desktop]::Resolve($window.handle, $window.pid, $window.started, $window.thread)
        $expected = $request.expected
        if ($null -eq $active -or ($expected -and ($active.handle -ne $expected.handle -or $active.thread -ne $expected.thread))) {
            @{ result = @{ changed = $true } } | ConvertTo-Json -Compress
            return
        }
        $target = [BackgroundWindows.Desktop]::OpenScoped($window.handle, $window.pid, $window.started, $window.thread, $active)
        $target.VerifyCurrent()
        switch ($request.operation) {
            'inspect' { $result = $target.Inspect(); $target.VerifyCurrent() }
            'check' {
                $selector = $request.selector
                $result = $target.Check($selector.automationId, $selector.name, $selector.role, $request.expect, $request.value, $request.timeoutMs)
            }
            'capture' {
                [BackgroundWindows.Desktop]::UsePhysicalPixels()
                $result = $target.Capture()
                $target.VerifyCurrent()
            }
            'act' {
                if ($request.selector) {
                    $selector = $request.selector
                    $result = $target.ActBySelector($selector.automationId, $selector.name, $selector.role, $request.action, $request.value)
                } else {
                    $result = $target.Act($request.id, $request.action, $request.value)
                }
            }
            'foreground' {
                [BackgroundWindows.Desktop]::UsePhysicalPixels()
                $capture = $request.capture
                $result = [BackgroundWindows.ForegroundGesture]::Run(
                    $active.handle, $request.gesture, $request.value, $request.x, $request.y,
                    $request.toX, $request.toY, $request.amount, $capture.width, $capture.height,
                    $capture.windowWidth, $capture.windowHeight, $request.cancelPath, $target
                )
            }
            default { throw 'Unsupported Windows operation.' }
        }
        $result = @{ target = $active; value = $result }
    }
    @{ result = $result } | ConvertTo-Json -Compress -Depth 8
} catch {
    $failure = $_.Exception.GetBaseException()
    if ($failure.GetType().FullName -eq 'BackgroundWindows.ActiveWindowChangedException') {
        @{ result = @{ changed = $true } } | ConvertTo-Json -Compress
        return
    }
    @{ error = $failure.Message } | ConvertTo-Json -Compress
    exit 1
}
