<#
.SYNOPSIS
    End-to-end runtime check for TaskmgrVideo on a real Windows desktop.

.DESCRIPTION
    Starts Task Manager, switches it to Performance -> CPU (UI Automation),
    runs the player unattended (--e2e), captures screenshots of the desktop and
    of the chart area, then inspects the player log for evidence that frames
    were actually shown (chart found, frames shown > 0, buffer state).
    Exits 0 on success, 1 on failure. Every artefact is written to -OutDir so a
    CI job can upload it.

.NOTES
    Run from Windows PowerShell 5.1 (UIAutomationClient + System.Windows.Forms
    are available there); needs an interactive desktop session.
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$Ffmpeg,
    [string]$OutDir = (Join-Path $env:RUNNER_TEMP "tmv-e2e"),
    [double]$Seconds = 10
)

$ErrorActionPreference = "Stop"

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$notesPath = Join-Path $OutDir "harness.txt"
Set-Content -Path $notesPath -Value ("== TaskmgrVideo e2e {0} ==" -f (Get-Date -Format o)) -Encoding UTF8

function Note([string]$message) {
    Write-Host $message
    Add-Content -Path $notesPath -Value $message -Encoding UTF8
}

$winSource = @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class TmvWin
{
    public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TCITEMW
    {
        public uint mask;
        public uint dwState;
        public uint dwStateMask;
        public IntPtr pszText;
        public int cchTextMax;
        public int iImage;
    }

    public static string ClassOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string TextOf(IntPtr h)
    {
        StringBuilder sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string Tree(uint pid)
    {
        StringBuilder sb = new StringBuilder();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if (wpid == pid && IsWindowVisible(h))
            {
                Append(h, 0, sb);
            }
            return true;
        }, IntPtr.Zero);
        return sb.ToString();
    }

    private static void Append(IntPtr h, int depth, StringBuilder sb)
    {
        RECT r;
        GetWindowRect(h, out r);
        string text = TextOf(h);
        if (text.Length > 48) text = text.Substring(0, 48);
        sb.Append(new string(' ', depth * 2));
        sb.Append(ClassOf(h));
        sb.Append(" 0x").Append(h.ToInt64().ToString("X"));
        sb.Append(IsWindowVisible(h) ? " visible " : " hidden ");
        sb.Append(r.Right - r.Left).Append("x").Append(r.Bottom - r.Top);
        sb.Append("@").Append(r.Left).Append(",").Append(r.Top);
        if (text.Length > 0) sb.Append(" \"").Append(text).Append("\"");
        sb.AppendLine();

        for (IntPtr child = GetWindow(h, 5); child != IntPtr.Zero; child = GetWindow(child, 2))
        {
            if (IsWindowVisible(child)) Append(child, depth + 1, sb);
        }
    }

    public static string FindWindowByClass(uint pid, string classNamePrefix)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (found != IntPtr.Zero) return false;
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if (wpid == pid && ClassOf(h).StartsWith(classNamePrefix, StringComparison.Ordinal))
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) return "";
        RECT r;
        GetWindowRect(found, out r);
        return "0x" + found.ToInt64().ToString("X") + " " + r.Left + "," + r.Top + "," + (r.Right - r.Left) + "," + (r.Bottom - r.Top) + (IsWindowVisible(found) ? " visible" : " hidden");
    }

    public static string LargestChart(uint pid)
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if (wpid == pid && IsWindowVisible(h) && ClassOf(h) == "TaskManagerWindow")
            {
                EnumChildWindows(h, delegate(IntPtr c, IntPtr l2)
                {
                    if (IsWindowVisible(c) && ClassOf(c) == "CvChartWindow")
                    {
                        RECT r;
                        GetWindowRect(c, out r);
                        long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                        if (area > bestArea) { bestArea = area; best = c; }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        if (best == IntPtr.Zero) return "";
        RECT br;
        GetWindowRect(best, out br);
        return "0x" + best.ToInt64().ToString("X") + " " + br.Left + "," + br.Top + "," + (br.Right - br.Left) + "," + (br.Bottom - br.Top);
    }

    public static string ForegroundInfo()
    {
        IntPtr fg = GetForegroundWindow();
        uint pid;
        GetWindowThreadProcessId(fg, out pid);
        return "0x" + fg.ToInt64().ToString("X") + " class=" + ClassOf(fg) + " pid=" + pid;
    }

    private static IntPtr FindChildClass(IntPtr parent, string className)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, delegate(IntPtr c, IntPtr l)
        {
            if (found == IntPtr.Zero && ClassOf(c) == className) { found = c; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static string TabTitle(IntPtr tabs, int index)
    {
        IntPtr buffer = Marshal.AllocHGlobal(512);
        IntPtr itemPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TCITEMW)));
        try
        {
            TCITEMW item = new TCITEMW();
            item.mask = 1; // TCIF_TEXT
            item.pszText = buffer;
            item.cchTextMax = 256;
            Marshal.StructureToPtr(item, itemPtr, false);
            IntPtr ok = SendMessage(tabs, 0x133C /*TCM_GETITEMW*/, (IntPtr)index, itemPtr);
            return ok == IntPtr.Zero ? "" : Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(itemPtr);
            Marshal.FreeHGlobal(buffer);
        }
    }

    // The classic Task Manager tabs (SysTabControl32) are not exposed to UI
    // Automation, so click the real tab item: TCM_GETITEMRECT -> client centre ->
    // WM_LBUTTONDOWN/UP. Returns a log line; the chosen tab is left selected.
    public static string ClickTabByName(IntPtr main, string titlePrefix)
    {
        IntPtr tabs = FindChildClass(main, "SysTabControl32");
        if (tabs == IntPtr.Zero) return "no SysTabControl32 child";

        int count = (int)SendMessage(tabs, 0x1304 /*TCM_GETITEMCOUNT*/, IntPtr.Zero, IntPtr.Zero);
        StringBuilder names = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            string title = TabTitle(tabs, i);
            if (i > 0) names.Append(", ");
            names.Append(title);
            if (title.StartsWith(titlePrefix, StringComparison.OrdinalIgnoreCase))
            {
                IntPtr rectPtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(RECT)));
                try
                {
                    RECT rect = new RECT();
                    Marshal.StructureToPtr(rect, rectPtr, false);
                    IntPtr ok = SendMessage(tabs, 0x130A /*TCM_GETITEMRECT*/, (IntPtr)i, rectPtr);
                    if (ok == IntPtr.Zero) return "TCM_GETITEMRECT failed for '" + title + "'";
                    rect = (RECT)Marshal.PtrToStructure(rectPtr, typeof(RECT));
                    int x = (rect.Left + rect.Right) / 2;
                    int y = (rect.Top + rect.Bottom) / 2;
                    IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
                    SendMessage(tabs, 0x0201 /*WM_LBUTTONDOWN*/, (IntPtr)1, lParam);
                    SendMessage(tabs, 0x0202 /*WM_LBUTTONUP*/, IntPtr.Zero, lParam);
                    int selected = (int)SendMessage(tabs, 0x130B /*TCM_GETCURSEL*/, IntPtr.Zero, IntPtr.Zero);
                    return "clicked tab '" + title + "' (index " + i + ", selected " + selected + ") at " + x + "," + y + "; tabs: " + names;
                }
                finally
                {
                    Marshal.FreeHGlobal(rectPtr);
                }
            }
        }
        return "tab '" + titlePrefix + "' not found; tabs: " + names;
    }
}
"@

Add-Type -TypeDefinition $winSource -Language CSharp
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

[TmvWin]::SetProcessDPIAware() | Out-Null

function Save-Screen([string]$path, [int[]]$crop = $null) {
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    }
    finally {
        $graphics.Dispose()
    }

    if ($null -ne $crop -and $crop.Length -eq 4) {
        $x = [Math]::Max(0, [Math]::Min($crop[0], $bounds.Width - 1))
        $y = [Math]::Max(0, [Math]::Min($crop[1], $bounds.Height - 1))
        $w = [Math]::Min($crop[2], $bounds.Width - $x)
        $h = [Math]::Min($crop[3], $bounds.Height - $y)
        if ($w -gt 0 -and $h -gt 0) {
            $rect = New-Object System.Drawing.Rectangle $x, $y, $w, $h
            $part = $bitmap.Clone($rect, $bitmap.PixelFormat)
            try {
                $part.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
            }
            finally {
                $part.Dispose()
            }
            $bitmap.Dispose()
            return
        }
    }

    try {
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bitmap.Dispose()
    }
}

function Find-Uia($root, $controlType, [string]$pattern) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($element in $all) {
        if ($element.Current.Name -match $pattern) {
            return $element
        }
    }
    return $null
}

function Select-Uia($element) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
        $pattern.Select()
        return "SelectionItemPattern"
    }
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
        return "InvokePattern"
    }
    return "none"
}

# One line per UIA element, so a failed run still shows what Task Manager exposed.
function Save-Uia([string]$path, $root) {
    $lines = New-Object System.Collections.Generic.List[string]
    try {
        $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)
        $count = 0
        foreach ($element in $all) {
            if ($count -ge 400) { break }
            $current = $element.Current
            $lines.Add(("{0} | {1} | id={2} | class={3} | offscreen={4}" -f $current.ControlType.ProgrammaticName, $current.Name, $current.AutomationId, $current.ClassName, $current.IsOffscreen))
            $count++
        }
        $lines.Insert(0, ("elements=" + $all.Count))
    }
    catch {
        $lines.Add("UIA dump failed: " + $_.Exception.Message)
    }
    Set-Content -Path $path -Value $lines -Encoding UTF8
}

function Invoke-UiaButton($root, [string]$pattern) {
    $button = Find-Uia $root ([System.Windows.Automation.ControlType]::Button) $pattern
    if ($null -eq $button) { return $false }
    $patternObject = $null
    if ($button.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$patternObject)) {
        $patternObject.Invoke()
        return $true
    }
    return $false
}

$player = $null
$taskmgr = $null
$exitCode = 1
$summary = New-Object System.Collections.Generic.List[string]

try {
    Note ("OS: " + [Environment]::OSVersion.VersionString)
    Note ("PowerShell: " + $PSVersionTable.PSVersion)
    Note ("User: " + $env:USERNAME + " session " + (Get-Process -Id $PID).SessionId)
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    Note ("Elevated: " + $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))
    Note ("Screen: " + [System.Windows.Forms.Screen]::PrimaryScreen.Bounds)
    Note ("Exe: " + $Exe)
    Note ("Ffmpeg: " + $Ffmpeg)

    if (-not (Test-Path $Exe)) { throw "player exe not found: $Exe" }
    if (-not (Test-Path $Ffmpeg)) { throw "ffmpeg not found: $Ffmpeg" }

    # 1. Generate a moving test clip (mpeg4 so any LGPL ffmpeg build can encode it).
    $clip = Join-Path $OutDir "clip.mp4"
    & $Ffmpeg -y -hide_banner -loglevel error -f lavfi -i "testsrc2=size=1280x720:rate=25" -t 4 -c:v mpeg4 -q:v 2 -pix_fmt yuv420p $clip
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $clip)) { throw "ffmpeg failed to generate the test clip" }
    Note ("clip: " + $clip + " (" + (Get-Item $clip).Length + " bytes)")

    # 2. Start Task Manager and bring it to the foreground, maximized.
    $taskmgr = Start-Process -FilePath (Join-Path $env:SystemRoot "System32\taskmgr.exe") -PassThru
    $mainHwnd = [IntPtr]::Zero
    $deadline = (Get-Date).AddSeconds(25)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 250
        $taskmgr.Refresh()
        if ($taskmgr.HasExited) { throw "Task Manager exited early" }
        if ($taskmgr.MainWindowHandle -ne [IntPtr]::Zero) {
            if ([TmvWin]::ClassOf($taskmgr.MainWindowHandle) -eq "TaskManagerWindow") {
                $mainHwnd = $taskmgr.MainWindowHandle
                break
            }
        }
    }
    if ($mainHwnd -eq [IntPtr]::Zero) { throw "Task Manager main window was not found" }

    $tmPid = [uint32]$taskmgr.Id
    [TmvWin]::ShowWindow($mainHwnd, 3) | Out-Null   # SW_MAXIMIZE
    Start-Sleep -Milliseconds 900
    [TmvWin]::SetForegroundWindow($mainHwnd) | Out-Null
    Start-Sleep -Milliseconds 500

    Note ("taskmgr pid=" + $tmPid + " hwnd=0x" + $mainHwnd.ToInt64().ToString("X"))
    Note ("foreground: " + [TmvWin]::ForegroundInfo())
    [TmvWin]::Tree($tmPid) | Out-File (Join-Path $OutDir "tree-0-start.txt") -Encoding UTF8
    Note ("largest chart after start: " + [TmvWin]::LargestChart($tmPid))

    # 3. Switch Task Manager to the expanded view, then Performance -> CPU, through UI Automation.
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    Save-Uia (Join-Path $OutDir "uia-0-start.txt") $root

    # A fresh Task Manager can start in the compact "Fewer details" view: only a
    # process list and a "More details" button, no tabs and no chart at all.
    if (Invoke-UiaButton $root '^More details') {
        Note "clicked 'More details' to expand Task Manager"
        Start-Sleep -Milliseconds 1500
        $taskmgr.Refresh()
        if ($taskmgr.MainWindowHandle -ne [IntPtr]::Zero) { $mainHwnd = $taskmgr.MainWindowHandle }
        # Expanding restores the small default size; maximise again so the chart is large.
        [TmvWin]::ShowWindow($mainHwnd, 3) | Out-Null
        Start-Sleep -Milliseconds 500
        [TmvWin]::SetForegroundWindow($mainHwnd) | Out-Null
        Start-Sleep -Milliseconds 300
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
        [TmvWin]::Tree($tmPid) | Out-File (Join-Path $OutDir "tree-0b-expanded.txt") -Encoding UTF8
        Save-Uia (Join-Path $OutDir "uia-0b-expanded.txt") $root
        Note ("largest chart after expanding: " + [TmvWin]::LargestChart($tmPid))
    }
    else {
        Note "'More details' button not found (Task Manager may already be expanded)"
    }

    # The expanded Task Manager exposes its tabs as a real SysTabControl32 window,
    # which UI Automation does not list as TabItem: click the tab itself.
    Note ("tab: " + [TmvWin]::ClickTabByName($mainHwnd, "Performance"))
    Start-Sleep -Milliseconds 1500
    [TmvWin]::Tree($tmPid) | Out-File (Join-Path $OutDir "tree-1-performance.txt") -Encoding UTF8
    Save-Uia (Join-Path $OutDir "uia-1-performance.txt") $root
    $chart = [TmvWin]::LargestChart($tmPid)
    Note ("largest chart after Performance tab: " + $chart)

    # The sidebar CPU entry selects the big CPU graph if another page was active.
    $needCpu = $false
    if ($chart -eq "") { $needCpu = $true }
    else {
        $parts = $chart.Split(' ')[1].Split(',')
        if ([int]$parts[2] -lt 160 -or [int]$parts[3] -lt 120) { $needCpu = $true }
    }
    if ($needCpu) {
        $item = Find-Uia $root ([System.Windows.Automation.ControlType]::ListItem) '^CPU'
        if ($null -eq $item) { $item = Find-Uia $root ([System.Windows.Automation.ControlType]::DataItem) '^CPU' }
        if ($null -ne $item) {
            $how = Select-Uia $item
            Note ("selected list item '" + $item.Current.Name + "' via " + $how)
            Start-Sleep -Milliseconds 1200
            [TmvWin]::Tree($tmPid) | Out-File (Join-Path $OutDir "tree-2-cpu.txt") -Encoding UTF8
            Save-Uia (Join-Path $OutDir "uia-2-cpu.txt") $root
            $chart = [TmvWin]::LargestChart($tmPid)
            Note ("largest chart after selecting CPU: " + $chart)
        }
        else {
            Note "CPU list item not found via UIA"
        }
    }

    $chartRect = $null
    if ($chart -ne "") {
        $parts = $chart.Split(' ')[1].Split(',')
        $chartRect = @([int]$parts[0], [int]$parts[1], [int]$parts[2], [int]$parts[3])
    }

    # 4. Run the player unattended and capture the desktop while it plays.
    [TmvWin]::SetForegroundWindow($mainHwnd) | Out-Null
    Start-Sleep -Milliseconds 300

    $logPath = Join-Path $OutDir "player.log"
    if (Test-Path $logPath) { Remove-Item $logPath -Force }
    $argLine = '--e2e {0} --video "{1}" --ffmpeg "{2}" --log "{3}"' -f $Seconds, $clip, $Ffmpeg, $logPath
    Note ("starting player: " + $Exe + " " + $argLine)
    $player = Start-Process -FilePath $Exe -ArgumentList $argLine -PassThru
    $playerPid = [uint32]$player.Id

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $shotTimes = @(3.0, 5.0, 7.0, 9.0)
    $shotIndex = 0
    $nextForegroundCheck = 0.0
    while (-not $player.HasExited -and $clock.Elapsed.TotalSeconds -lt ($Seconds + 40)) {
        Start-Sleep -Milliseconds 150
        $player.Refresh()

        $elapsed = $clock.Elapsed.TotalSeconds
        if ($elapsed -ge $nextForegroundCheck) {
            $nextForegroundCheck = $elapsed + 1.0
            $fg = [TmvWin]::ForegroundInfo()
            if ($fg -notmatch "TaskManagerWindow") {
                [TmvWin]::SetForegroundWindow($mainHwnd) | Out-Null
                Note ("t=" + [Math]::Round($elapsed, 1) + "s foreground was '" + $fg + "', re-activated Task Manager")
            }
        }

        if ($shotIndex -lt $shotTimes.Count -and $elapsed -ge $shotTimes[$shotIndex] -and $elapsed -lt ($Seconds - 0.3)) {
            $n = $shotIndex + 1
            Save-Screen (Join-Path $OutDir ("screen-" + $n + ".png"))
            $liveChart = [TmvWin]::LargestChart($tmPid)
            if ($liveChart -ne "") {
                $parts = $liveChart.Split(' ')[1].Split(',')
                $chartRect = @([int]$parts[0], [int]$parts[1], [int]$parts[2], [int]$parts[3])
            }
            if ($null -ne $chartRect) {
                Save-Screen (Join-Path $OutDir ("chart-" + $n + ".png")) $chartRect
            }
            $overlay = [TmvWin]::FindWindowByClass($playerPid, "TaskmgrVideo.ExternalOverlay")
            Note ("t=" + [Math]::Round($elapsed, 1) + "s shot " + $n + ": chart=" + $liveChart + " overlay=" + $overlay + " fg=" + [TmvWin]::ForegroundInfo())
            $shotIndex++
        }
    }

    if (-not $player.HasExited) {
        Note "player did not exit in time, killing it"
        try { $player.Kill() } catch { }
    }
    $clock.Stop()
    $exitCode = $player.ExitCode
    Note ("player exit code: " + $exitCode + " after " + [Math]::Round($clock.Elapsed.TotalSeconds, 1) + "s")

    # 5. Analyse the log.
    $foundChart = $false
    $maxFrames = 0
    $maxFps = 0.0
    $doneFrames = -1
    $lastStats = ""
    $sawSmall = $false
    if (Test-Path $logPath) {
        $log = Get-Content -Path $logPath -Raw -Encoding UTF8
        $foundChart = $log -match "found chart"
        if ($log -match "chart window too small") { $sawSmall = $true }
        foreach ($m in [regex]::Matches($log, "(\d+\.\d) fps \| (\d+) frames shown")) {
            $frames = [int]$m.Groups[2].Value
            $fps = [double]$m.Groups[1].Value
            if ($frames -gt $maxFrames) { $maxFrames = $frames }
            if ($fps -gt $maxFps) { $maxFps = $fps }
        }
        foreach ($m in [regex]::Matches($log, "\d{2}:\d{2}:\d{2}\.\d{3} \[player\] .*frames shown.*")) {
            $lastStats = $m.Value
        }
        $dm = [regex]::Match($log, "\[e2e\] done: frames shown (\d+)")
        if ($dm.Success) { $doneFrames = [int]$dm.Groups[1].Value }

        $tail = ($log -split "`n" | Select-Object -Last 25) -join "`n"
        Note ("--- player.log tail ---`n" + $tail + "`n--- end tail ---")
    }
    else {
        Note "player.log was not written"
    }

    $pass = ($exitCode -eq 0) -and $foundChart -and ($maxFrames -gt 0) -and ($doneFrames -gt 0)
    $summary.Add("verdict=" + $(if ($pass) { "PASS" } else { "FAIL" }))
    $summary.Add("exit_code=" + $exitCode)
    $summary.Add("chart_found=" + $foundChart)
    $summary.Add("chart_too_small_logged=" + $sawSmall)
    $summary.Add("max_frames_shown=" + $maxFrames)
    $summary.Add("max_fps=" + $maxFps)
    $summary.Add("e2e_done_frames=" + $doneFrames)
    $summary.Add("chart=" + $chart)
    $summary.Add("last_stats=" + $lastStats)
}
catch {
    Note ("HARNESS ERROR: " + $_.Exception.Message)
    $summary.Add("verdict=ERROR")
    $summary.Add("error=" + $_.Exception.Message)
    $exitCode = 1
}
finally {
    if ($null -ne $player) {
        try { if (-not $player.HasExited) { $player.Kill() } } catch { }
    }
    if ($null -ne $taskmgr) {
        try { if (-not $taskmgr.HasExited) { $taskmgr.Kill() } } catch { }
    }
    Get-Process -Name TaskmgrVideo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

$summaryText = $summary -join "`n"
Write-Host $summaryText
Set-Content -Path (Join-Path $OutDir "summary.txt") -Value $summaryText -Encoding UTF8

if ($summaryText -notmatch "verdict=PASS") {
    exit 1
}

exit 0