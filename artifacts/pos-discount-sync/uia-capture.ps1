Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$code = @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class WinCap {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int X, int Y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
  public static readonly IntPtr TOPMOST = new IntPtr(-1);
  public static readonly IntPtr NOTOPMOST = new IntPtr(-2);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }

  public static void Front(IntPtr h, int w, int hgt) {
    ShowWindow(h, 5);
    SetWindowPos(h, TOPMOST, 20, 20, w, hgt, 0x0040);
    SetForegroundWindow(h);
    System.Threading.Thread.Sleep(300);
    SetWindowPos(h, NOTOPMOST, 20, 20, w, hgt, 0x0040);
  }

  public static void Save(IntPtr h, string path) {
    RECT r; GetWindowRect(h, out r);
    int w = Math.Max(1, r.R - r.L); int hh = Math.Max(1, r.B - r.T);
    using (var bmp = new Bitmap(w, hh, PixelFormat.Format32bppArgb))
    using (var g = Graphics.FromImage(bmp)) {
      try { g.CopyFromScreen(r.L, r.T, 0, 0, new Size(w, hh), CopyPixelOperation.SourceCopy); }
      catch {
        IntPtr hdc = g.GetHdc(); PrintWindow(h, hdc, 2); g.ReleaseHdc(hdc);
      }
      bmp.Save(path, ImageFormat.Png);
    }
    Console.WriteLine("saved " + path + " " + w + "x" + hh);
  }
}
"@
Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing,System.Windows.Forms

function Get-Root([string]$titlePart) {
  $root = [System.Windows.Automation.AutomationElement]::RootElement
  $cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $titlePart)
  # Name contains - use TreeWalker / FindAll
  $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children,
    [System.Windows.Automation.Condition]::TrueCondition)
  foreach ($w in $wins) {
    if ($w.Current.Name -like "*$titlePart*") { return $w }
  }
  return $null
}

function Set-EditValue($el, [string]$val) {
  $p = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
  $p.SetValue($val)
}

Start-Process "d:\صيدلية\src\Pharmacy.Desktop\bin\Debug\net10.0-windows\Pharmacy.Desktop.exe" | Out-Null
Start-Sleep -Seconds 2.5

$login = $null
for ($i=0; $i -lt 20; $i++) {
  $login = Get-Root "تسجيل الدخول"
  if ($login) { break }
  Start-Sleep -Milliseconds 250
}
if (-not $login) { throw "login window not found" }

$hwnd = [IntPtr]$login.Current.NativeWindowHandle
[WinCap]::Front($hwnd, 560, 720)
Start-Sleep -Milliseconds 400

$edits = $login.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Edit)))
if ($edits.Count -lt 2) { throw "expected 2 edits, got $($edits.Count)" }
# RTL: first edit often password or username depending on order - set both
Set-EditValue $edits[0] "admin"
Set-EditValue $edits[1] "1234"
# Also try reverse if needed after failed login

$buttons = $login.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)))
$loginBtn = $null
foreach ($b in $buttons) {
  $n = $b.Current.Name
  if ($n -match "دخول|Login|تسجيل") { $loginBtn = $b; break }
}
if (-not $loginBtn -and $buttons.Count -gt 0) {
  # pick largest / lowest teal button - last button often
  $loginBtn = $buttons[$buttons.Count - 1]
}
$ip = $loginBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$ip.Invoke()
Start-Sleep -Seconds 2.5

$main = $null
for ($i=0; $i -lt 30; $i++) {
  $main = Get-Root "إدارة الصيدلية"
  if (-not $main) { $main = Get-Root "صيدلية" }
  if ($main -and $main.Current.Name -notlike "*تسجيل الدخول*") { break }
  $main = $null
  Start-Sleep -Milliseconds 300
}
if (-not $main) {
  # maybe credentials were swapped
  $login2 = Get-Root "تسجيل الدخول"
  if ($login2) {
    $edits2 = $login2.FindAll([System.Windows.Automation.TreeScope]::Descendants,
      (New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Edit)))
    Set-EditValue $edits2[0] "1234"
    Set-EditValue $edits2[1] "admin"
    # better: clear and set username/password correctly by looking at labels
    Set-EditValue $edits2[0] "admin"
    Set-EditValue $edits2[1] "1234"
  }
  throw "main window not found after login"
}

$mh = [IntPtr]$main.Current.NativeWindowHandle
[WinCap]::Front($mh, 1366, 768)
Start-Sleep -Milliseconds 600

# Click POS nav if needed
$all = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  [System.Windows.Automation.Condition]::TrueCondition)
foreach ($el in $all) {
  $n = $el.Current.Name
  if ($n -eq "نقطة البيع" -or $n -like "*نقطة البيع*") {
    try {
      $inv = $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
      $inv.Invoke(); break
    } catch {
      try {
        $sel = $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $sel.Select(); break
      } catch {}
    }
  }
}
Start-Sleep -Seconds 1
[WinCap]::Front($mh, 1366, 768)
Start-Sleep -Milliseconds 400
$dir = "d:\صيدلية\artifacts\pos-discount-sync"
[IO.Directory]::CreateDirectory($dir) | Out-Null
[WinCap]::Save($mh, "$dir\pos-discount-0.png")

# Try to set discount via UIA numeric spinner / edit
$nums = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Spinner)))
Write-Output ("spinners=" + $nums.Count)
$edAll = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Edit)))
Write-Output ("edits=" + $edAll.Count)
foreach ($e in $edAll) {
  Write-Output ("EDIT name='" + $e.Current.Name + "' val='" + $e.Current.Name + "' auto='" + $e.Current.AutomationId + "'")
}

Write-Output "DONE_DISCOUNT0"
