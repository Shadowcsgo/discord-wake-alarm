# The alarm's window. The work happens in alarm.cs; this shows its state and has the buttons.
$ErrorActionPreference = 'Stop'
$port = 38418
$setup = "http://127.0.0.1:$port/"

if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    Write-Host ''
    Write-Host ' Windows is blocking this alarm (Smart App Control or a work/school policy).'
    Write-Host ' The PC siren cannot run here. Send a photo of this to whoever gave you the alarm.'
    Write-Host ''
    exit 1
}

function Open-Page($url) {
    try { Start-Process -FilePath 'firefox' -ArgumentList $url } catch { Start-Process $url }
}

try {
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    Add-Type -TypeDefinition ([IO.File]::ReadAllText("$PSScriptRoot\alarm.cs"))

    # This PC's private alert name. It is made once and kept, so the phone stays subscribed.
    $home_ = Join-Path $env:LOCALAPPDATA 'DiscordAlarm'
    $file = Join-Path $home_ 'alert-name.txt'
    $first = -not (Test-Path $file)
    if ($first) {
        New-Item -ItemType Directory -Force $home_ | Out-Null
        [IO.File]::WriteAllText($file, [DiscordAlarm.Alarm]::NewTopic())
    }
    $topic = [IO.File]::ReadAllText($file).Trim()

    $alarm = New-Object DiscordAlarm.Alarm $PSScriptRoot, $topic, $port
    if ($alarm.SettingsProblem) {
        $settings = Join-Path (Split-Path $PSScriptRoot) 'SETTINGS.txt'
        $message = "Fill in SETTINGS.txt first. $($alarm.SettingsProblem) It opens now. Save it, then open START ALARM again."
        [void][Windows.Forms.MessageBox]::Show($message, 'Discord alarm')
        Start-Process notepad.exe -ArgumentList "`"$settings`""
        if ($first) { Remove-Item $file } # the next start is still the first one
        exit 0
    }
    if (-not $alarm.Start()) {
        [void][Windows.Forms.MessageBox]::Show('The alarm is already open. Look for its window in the taskbar.', 'Discord alarm')
        exit 0
    }

Write-Host ''
Write-Host ' Discord alarm is running. Keep this window open: closing it turns the alarm off.'

[Windows.Forms.Application]::EnableVisualStyles()
$green = [Drawing.Color]::FromArgb(31, 122, 61)
$amber = [Drawing.Color]::FromArgb(150, 84, 0)
$red = [Drawing.Color]::FromArgb(200, 30, 30)

$form = New-Object Windows.Forms.Form
$form.Text = 'Discord alarm'
$form.ClientSize = New-Object Drawing.Size 560, 380
$form.MinimumSize = New-Object Drawing.Size 460, 340
$form.StartPosition = 'CenterScreen'
$form.ForeColor = [Drawing.Color]::White

$grid = New-Object Windows.Forms.TableLayoutPanel
$grid.Dock = 'Fill'
$grid.Padding = New-Object Windows.Forms.Padding 16
$grid.ColumnCount = 2
$grid.RowCount = 3
[void]$grid.ColumnStyles.Add((New-Object Windows.Forms.ColumnStyle 'Percent', 50))
[void]$grid.ColumnStyles.Add((New-Object Windows.Forms.ColumnStyle 'Percent', 50))
[void]$grid.RowStyles.Add((New-Object Windows.Forms.RowStyle 'Percent', 34))
[void]$grid.RowStyles.Add((New-Object Windows.Forms.RowStyle 'Percent', 33))
[void]$grid.RowStyles.Add((New-Object Windows.Forms.RowStyle 'Percent', 33))
$form.Controls.Add($grid)

function New-Label($size, $style) {
    $label = New-Object Windows.Forms.Label
    $label.Dock = 'Fill'
    $label.TextAlign = 'MiddleCenter'
    $label.Font = New-Object Drawing.Font 'Segoe UI', ([single]$size), ([Drawing.FontStyle]$style)
    $label
}
function New-Button($text, $size) {
    $button = New-Object Windows.Forms.Button
    $button.Text = $text
    $button.Dock = 'Fill'
    $button.Margin = New-Object Windows.Forms.Padding 6
    $button.Font = New-Object Drawing.Font 'Segoe UI', ([single]$size), ([Drawing.FontStyle]::Bold)
    $button.BackColor = [Drawing.Color]::White
    $button.ForeColor = [Drawing.Color]::Black
    $button
}

$title = New-Label 24 'Bold'
$detail = New-Label 12 'Regular'
$test = New-Button 'Test everything' 13
$open = New-Button 'Setup steps' 13
$stop = New-Button 'STOP' 40
$grid.Controls.Add($title, 0, 0); $grid.SetColumnSpan($title, 2)
$grid.Controls.Add($detail, 0, 1); $grid.SetColumnSpan($detail, 2)
$grid.Controls.Add($test, 0, 2)
$grid.Controls.Add($open, 1, 2)

$test.Add_Click({ $alarm.Test() })
$open.Add_Click({ Open-Page $setup })
$stop.Add_Click({ $alarm.Stop() })

$script:wasRinging = $false
function Update-Window {
    $ringing = $alarm.Ringing
    if ($ringing -ne $script:wasRinging) {
        $script:wasRinging = $ringing
        $grid.SuspendLayout()
        if ($ringing) {
            $grid.Controls.Remove($test); $grid.Controls.Remove($open)
            $grid.Controls.Add($stop, 0, 2); $grid.SetColumnSpan($stop, 2)
        } else {
            $grid.Controls.Remove($stop)
            $grid.Controls.Add($test, 0, 2); $grid.Controls.Add($open, 1, 2)
        }
        $grid.ResumeLayout()
        $form.TopMost = $ringing
        if ($ringing) {
            if ($form.WindowState -eq 'Minimized') { $form.WindowState = 'Normal' }
            $form.Activate()
            [void]$stop.Focus()
        }
    }
    $problem = $alarm.Problem
    if ($ringing) {
        $color = $red
        $heading = $alarm.Title
        $text = if ($alarm.IsWarning) { $alarm.Warning } else { 'Press STOP, then answer in Discord.' }
        $noSound = $alarm.SoundError
        if ($noSound) { $text = "No sound: $noSound $text" }
    } elseif ($problem) {
        $color = $amber
        $heading = 'Not watching yet'
        $text = $problem
    } else {
        $color = $green
        $heading = 'Alarm is on'
        $text = 'Keep this window and the Discord tab in Firefox open. Leave the PC on.'
    }
    if ($form.BackColor -ne $color) { $form.BackColor = $color }
    if ($title.Text -ne $heading) { $title.Text = $heading }
    if ($detail.Text -ne $text) { $detail.Text = $text }
}

$timer = New-Object Windows.Forms.Timer
$timer.Interval = 200
$timer.Add_Tick({
    try { Update-Window } catch { $detail.Text = "$_" } # a display error must not stop the alarm
    # Firefox gets 15 seconds to connect by itself before this opens a new Discord tab.
    if ($script:openDiscordAt -and [DateTime]::UtcNow -gt $script:openDiscordAt) {
        $script:openDiscordAt = $null
        if (-not $alarm.Connected) { Open-Page $alarm.DiscordLink }
    }
})
$script:openDiscordAt = if ($first) { $null } else { [DateTime]::UtcNow.AddSeconds(15) }
$form.Add_Shown({
    [DiscordAlarm.Alarm]::MinimizeConsole()
    $form.Activate()
    $timer.Start()
    if ($first) { Open-Page $setup }
})
$form.Add_FormClosing({
    param($sender, $e)
    if ($e.CloseReason -eq 'UserClosing') {
        $answer = [Windows.Forms.MessageBox]::Show('Turn the alarm off? Nothing will wake you on this PC.', 'Discord alarm', 'YesNo', 'Warning')
        if ($answer -ne 'Yes') { $e.Cancel = $true; return }
    }
    $timer.Stop()
    $alarm.Close()
})
[Windows.Forms.Application]::Run($form)
exit 0

} catch {
    Write-Host ''
    Write-Host ' The alarm stopped with an error:'
    Write-Host " $_"
    Write-Host ''
    exit 1
}
