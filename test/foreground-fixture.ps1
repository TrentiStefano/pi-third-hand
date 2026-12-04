$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml, System.Drawing, UIAutomationClient, UIAutomationTypes
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'src'
$references = @(
    [System.Windows.Application].Assembly.Location
    [System.Windows.Input.Keyboard].Assembly.Location
    [System.Windows.Threading.Dispatcher].Assembly.Location
    [System.Xaml.XamlServices].Assembly.Location
    [System.Drawing.Bitmap].Assembly.Location
    [System.Windows.Automation.AutomationElement].Assembly.Location
    [System.Windows.Automation.AutomationPattern].Assembly.Location
)
Add-Type -Path @(
    (Join-Path $source 'WindowsDesktop.cs')
    (Join-Path $source 'ForegroundGesture.cs')
    (Join-Path $PSScriptRoot 'ForegroundFixture.cs')
) -ReferencedAssemblies $references
[BackgroundWindows.ForegroundFixture]::Verify()
