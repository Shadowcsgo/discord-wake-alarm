# Opens the real alarm on Windows, presses its buttons and measures what the sound card plays.
# Very loud on a PC with speakers: it is meant for the GitHub test machine.
param([string]$Shots = "$env:TEMP\shots")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$base = 'http://127.0.0.1:38418'
$script:failures = 0
New-Item -ItemType Directory -Force $Shots | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Threading;
public static class Sound {
  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IEnum { [PreserveSig] int EnumAudioEndpoints(int f, int s, out IntPtr d); [PreserveSig] int GetDefaultAudioEndpoint(int f, int r, out IDev d); }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDev { [PreserveSig] int Activate(ref Guid id, int c, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
  [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IVol { int A(IntPtr p); int B(IntPtr p); int C(out uint n); int D(float f, ref Guid g); [PreserveSig] int Set(float f, ref Guid g); int E(out float f); [PreserveSig] int Get(out float f);
    int F(uint c, float f, ref Guid g); int G(uint c, float f, ref Guid g); int H(uint c, out float f); int I(uint c, out float f);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid g); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m); }
  [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMeter { [PreserveSig] int GetPeakValue(out float f); }
  static object Get(string iid) {
    var e = (IEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
    IDev d; Marshal.ThrowExceptionForHR(e.GetDefaultAudioEndpoint(0, 0, out d));
    Guid g = new Guid(iid); object o; Marshal.ThrowExceptionForHR(d.Activate(ref g, 23, IntPtr.Zero, out o)); return o; }
  static IVol Vol() { return (IVol)Get("5CDF2C82-841E-4546-9722-0CF74078229A"); }
  public static int Level() { float f; Vol().Get(out f); return (int)Math.Round(f * 100); }
  public static bool Muted() { bool m; Vol().GetMute(out m); return m; }
  public static void Set(int percent, bool muted) { Guid g = Guid.Empty; Vol().Set(percent / 100f, ref g); Vol().SetMute(muted, ref g); }
  public static double Peak(int ms) { var m = (IMeter)Get("C02216F6-8C67-4B5B-9D00-D008E73E0064"); float top = 0, f; for (int t = 0; t < ms; t += 20) { m.GetPeakValue(out f); top = Math.Max(top, f); Thread.Sleep(20); } return Math.Round(top, 2); }
}
'@

function Check($name, $ok, $note = '') {
    if (-not $ok) { $script:failures++ }
    Write-Host ("{0} {1} {2}" -f $(if ($ok) { 'ok  ' } else { 'FAIL' }), $name, $note)
}
function Wait-For([scriptblock]$what, $seconds = 15) {
    $end = [DateTime]::UtcNow.AddSeconds($seconds)
    do { $found = & $what; if ($found) { return $found }; Start-Sleep -Milliseconds 100 } while ([DateTime]::UtcNow -lt $end)
}
function Get-Window($name) {
    $byName = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
    foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $byName)) {
        if ($w.Current.ClassName -like 'WindowsForms*' -or $w.Current.ClassName -eq '#32770') { $w }
    }
}
function Get-Texts($window) {
    foreach ($e in $window.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)) { $e.Current.Name }
}
function Get-AlarmText { $w = @(Get-Window 'Discord alarm')[0]; if ($w) { (Get-Texts $w) -join ' | ' } }
function Push-Button($name) {
    $button = Wait-For {
        foreach ($w in Get-Window 'Discord alarm') {
            $byName = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
            $b = $w.FindFirst('Descendants', $byName)
            if ($b) { return $b }
        }
    }
    if (-not $button) { throw "No button called $name. On screen: $(Get-AlarmText)" }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Save-Shot($name) {
    try {
        $area = [Windows.Forms.SystemInformation]::VirtualScreen
        $image = New-Object Drawing.Bitmap $area.Width, $area.Height
        [Drawing.Graphics]::FromImage($image).CopyFromScreen($area.Location, [Drawing.Point]::Empty, $area.Size)
        $image.Save("$Shots\$name.png")
    } catch { Write-Host "     no screenshot: $_" }
}
function Send($path, $body) { (Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$base/$script:topic/$path" -Body ([Text.Encoding]::UTF8.GetBytes($body))).Content }
function Start-Alarm($folder) { Start-Process -FilePath "$folder\START ALARM.bat" -WorkingDirectory $env:TEMP }

try {
    Write-Host "     PowerShell $($PSVersionTable.PSVersion), $((Get-CimInstance Win32_OperatingSystem).Caption)"

    # Empty settings
    $blank = "$env:TEMP\blank alarm"
    Copy-Item $root $blank -Recurse
    Set-Content "$blank\SETTINGS.txt" "server =`r`npeople ="
    Start-Alarm $blank
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*Fill in SETTINGS*') { $t } } 40
    Check 'empty settings are explained' $text $text
    Save-Shot '1-empty-settings'
    Push-Button 'OK'
    Check 'then Notepad opens the file' (Wait-For { Get-Process notepad -ErrorAction SilentlyContinue })
    Get-Process notepad -ErrorAction SilentlyContinue | Stop-Process -Force

    # First start
    [Sound]::Set(20, $true)
    Check 'sound card starts at 20%, muted' ([Sound]::Level() -eq 20 -and [Sound]::Muted())
    Start-Alarm $root
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*Not watching yet*') { $t } } 40
    Check 'START ALARM opens the window' $text $text
    $script:topic = [IO.File]::ReadAllText("$env:LOCALAPPDATA\DiscordAlarm\alert-name.txt")
    Check 'it made a private alert name' ($script:topic -match '^wake(-[a-z2-9]{4}){3}$')
    Check 'first start opens the setup page in Firefox' (Wait-For { Get-Process firefox -ErrorAction SilentlyContinue } 20)
    Start-Sleep 6; Save-Shot '2-first-start'
    Check 'the PC is kept awake' ((powercfg /requests | Out-String) -match '(?s)SYSTEM:.*powershell\.exe.*AWAYMODE')
    Start-Alarm $root
    $text = Wait-For { foreach ($w in Get-Window 'Discord alarm') { $t = (Get-Texts $w) -join ' '; if ($t -like '*already open*') { return $t } } } 40
    Check 'a second start says it is already open' $text
    Push-Button 'OK'

    # A real ring
    Check 'quiet before' ([Sound]::Peak(500) -lt 0.05)
    [void](Send 'ring' 'Zoe joined the call')
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*Zoe joined*STOP*' -or $t -like '*STOP*Zoe joined*') { $t } } 5
    Check 'ring shows who and a STOP button' $text $text
    Check 'no sound warning while it starts' ($text -notlike '*No sound*')
    $early = [Sound]::Peak(400)
    Start-Sleep 5
    $full = [Sound]::Peak(1000)
    Check 'starts softer, then full strength' ($early -lt 0.6 -and $full -gt 0.9) "early $early, then $full"
    Check 'volume is 100% and unmuted' ([Sound]::Level() -eq 100 -and -not [Sound]::Muted())
    Check 'no false sound warning' ((Get-AlarmText) -notlike '*No sound*') (Get-AlarmText)
    Save-Shot '3-ringing'
    [Sound]::Set(5, $true); Start-Sleep -Milliseconds 1600
    Check 'turning it down does not silence it' ([Sound]::Level() -eq 100 -and -not [Sound]::Muted())
    Push-Button 'STOP'; Start-Sleep 1
    Check 'STOP silences it' ([Sound]::Peak(500) -lt 0.05)
    Check 'volume is back to 20%, muted' ([Sound]::Level() -eq 20 -and [Sound]::Muted()) "$([Sound]::Level())% muted=$([Sound]::Muted())"
    [void](Send 'ring' 'Again'); Start-Sleep 5
    Check 'rings again' ([Sound]::Peak(500) -gt 0.9)
    [Windows.Forms.SendKeys]::SendWait(' '); Start-Sleep 1
    Check 'Space stops it too' ([Sound]::Peak(500) -lt 0.05) "(window in front, STOP focused)"
    if ([Sound]::Peak(200) -gt 0.05) { Push-Button 'STOP'; Start-Sleep 1 }

    # Watching, testing, and losing Firefox
    Check 'a report from Firefox is accepted' ((Send 'report' '') -eq 'ok')
    $good = [DateTime]::UtcNow
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*Alarm is on*') { $t } } 5
    Check 'window says the alarm is on' $text
    Save-Shot '4-alarm-on'
    Push-Button 'Test everything'; Start-Sleep 1
    Check 'Test everything reaches Firefox' ((Send 'report' '') -eq 'test')
    $good = [DateTime]::UtcNow
    while (([DateTime]::UtcNow - $good).TotalSeconds -lt 85) { Start-Sleep 1 }
    Check 'silent 85 s after the last report' ([Sound]::Peak(500) -lt 0.05)
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*stopped watching*') { $t } } 10
    Check 'rings after 90 s without Firefox' $text "$([int]([DateTime]::UtcNow - $good).TotalSeconds) s: $text"
    Start-Sleep 5
    Check 'and that is loud too' ([Sound]::Peak(500) -gt 0.9)

    # Windows' sound breaks and comes back while it rings
    Stop-Service Audiosrv -Force
    $text = Wait-For { $t = Get-AlarmText; if ($t -like '*No sound:*') { $t } } 10
    Check 'without sound the window says so' $text $text
    Start-Service Audiosrv
    Check 'when sound comes back it plays again by itself' (Wait-For { try { [Sound]::Peak(300) -gt 0.9 } catch { $false } } 20)
    Check 'and the warning goes away' (Wait-For { (Get-AlarmText) -notlike '*No sound*' } 5)

    # Closing while it rings
    $window = @(Get-Window 'Discord alarm')[0]
    $window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    $question = Wait-For { $found = $null; foreach ($w in Get-Window 'Discord alarm') { if ($w.Current.ClassName -eq '#32770') { $found = $w } else { foreach ($c in $w.FindAll('Children', [Windows.Automation.Condition]::TrueCondition)) { if ($c.Current.ClassName -eq '#32770') { $found = $c } } } }; $found } 10
    Check 'closing asks first' $question
    Save-Shot '5-closing'
    Push-Button 'Yes'
    Check 'the window closes' (Wait-For { -not (Get-Window 'Discord alarm') } 10)
    Start-Sleep 1
    Check 'closing puts the volume back' ([Sound]::Level() -eq 20 -and [Sound]::Muted()) "$([Sound]::Level())% muted=$([Sound]::Muted())"
    Check 'and it is quiet' ([Sound]::Peak(300) -lt 0.05)
} catch {
    $script:failures++
    Write-Host "ERROR $_ $($_.ScriptStackTrace)"
    Save-Shot 'error'
}
Write-Host "failures: $script:failures"
exit [Math]::Min($script:failures, 1)
