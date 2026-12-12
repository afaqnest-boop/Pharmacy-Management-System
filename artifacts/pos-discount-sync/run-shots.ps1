$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

public static class Shots2 {
  public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr hWnd, EnumProc cb, IntPtr lp);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int X, int Y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
  public static readonly IntPtr TOPMOST = new IntPtr(-1);
  public static readonly IntPtr NOTOPMOST = new IntPtr(-2);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  public static List<RECT> Navs = new List<RECT>();

  public static bool Cb(IntPtr h, IntPtr lp) {
    var cn = new StringBuilder(256);
    GetClassName(h, cn, 256);
    if (cn.ToString().IndexOf("Window.8") < 0) return true;
    RECT r; GetWindowRect(h, out r);
    int w = r.R - r.L, hh = r.B - r.T;
    // Sidebar is on the right of a 1366 window placed at x=40.
    if (w >= 180 && w <= 280 && hh >= 30 && hh <= 50 && r.L > 1100) Navs.Add(r);
    return true;
  }

  public static void Front(IntPtr h, int w, int hh) {
    if (IsIconic(h)) ShowWindow(h, 9);
    ShowWindow(h, 5);
    MoveWindow(h, 40, 40, w, hh, true);
    SetWindowPos(h, TOPMOST, 40, 40, w, hh, 0x0040);
    SetForegroundWindow(h);
    System.Threading.Thread.Sleep(250);
  }

  public static void Untop(IntPtr h) {
    SetWindowPos(h, NOTOPMOST, 40, 40, 1366, 768, 0x0040);
  }

  public static void Click(int x, int y) {
    SetCursorPos(x, y);
    System.Threading.Thread.Sleep(40);
    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
    mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
  }

  public static void Save(IntPtr h, string path) {
    RECT r; GetWindowRect(h, out r);
    int w = Math.Max(1, r.R - r.L);
    int hh = Math.Max(1, r.B - r.T);
    using (var bmp = new Bitmap(w, hh, PixelFormat.Format32bppArgb))
    using (var g = Graphics.FromImage(bmp)) {
      g.CopyFromScreen(r.L, r.T, 0, 0, new Size(w, hh), CopyPixelOperation.SourceCopy);
      bmp.Save(path, ImageFormat.Png);
    }
    Console.WriteLine("saved " + path + " " + w + "x" + hh);
  }

  public static void Crop(string src, string dst, int x, int y, int w, int h) {
    using (var bmp = new Bitmap(src)) {
      if (x < 0) x = 0; if (y < 0) y = 0;
      if (x + w > bmp.Width) w = bmp.Width - x;
      if (y + h > bmp.Height) h = bmp.Height - y;
      using (var c = bmp.Clone(new Rectangle(x, y, Math.Max(1,w), Math.Max(1,h)), bmp.PixelFormat))
        c.Save(dst, ImageFormat.Png);
    }
    Console.WriteLine("crop " + dst);
  }

  // Find slate-400-ish input border pixels to locate fields.
  public static Point FindDiscountField(string path) {
    using (var bmp = new Bitmap(path)) {
      // Scan left card for numeric up-down / reason rows (lower half)
      for (int y = 480; y < 680; y++) {
        for (int x = 80; x < 520; x++) {
          Color c = bmp.GetPixel(x, y);
          // slate-400 ~ 148,163,184
          if (Math.Abs(c.R - 148) < 20 && Math.Abs(c.G - 163) < 20 && Math.Abs(c.B - 184) < 20) {
            // walk right-ish into field interior
            return new Point(x + 40, y + 12);
          }
        }
      }
    }
    return new Point(300, 560);
  }
}
"@ -ReferencedAssemblies System.Drawing, System.Windows.Forms

function Find-Win([string]$part) {
  $root = [System.Windows.Automation.AutomationElement]::RootElement
  $wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
  foreach ($w in $wins) {
    if ($w.Current.Name -like "*$part*") { return $w }
  }
  return $null
}

function Set-Val($el, [string]$v) {
  $p = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
  $p.SetValue($v)
}

$dir = "d:\صيدلية\artifacts\pos-discount-sync"

# Login
$login = $null
for ($i = 0; $i -lt 25; $i++) {
  $login = Find-Win "تسجيل الدخول"
  if ($login) { break }
  Start-Sleep -Milliseconds 200
}
if (-not $login) { throw "login not found" }

$lh = [IntPtr]$login.Current.NativeWindowHandle
[Shots2]::Front($lh, 560, 700)
$edits = $login.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
Set-Val $edits[0] "admin"
Set-Val $edits[1] "1234"
$buttons = $login.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
$loginBtn = $null
$bestY = -1
foreach ($b in $buttons) {
  $r = $b.Current.BoundingRectangle
  if ($r.Height -gt 40 -and $r.Y -gt $bestY) { $bestY = $r.Y; $loginBtn = $b }
}
$br = $loginBtn.Current.BoundingRectangle
[Shots2]::Click([int]($br.X + $br.Width / 2), [int]($br.Y + $br.Height / 2))
Start-Sleep -Seconds 2.5

$main = $null
for ($i = 0; $i -lt 30; $i++) {
  $cand = Find-Win "صيدلية الشفاء"
  if ($cand -and $cand.Current.Name -notlike "*تسجيل*") { $main = $cand; break }
  Start-Sleep -Milliseconds 250
}
if (-not $main) { throw "main not found" }
$mh = [IntPtr]$main.Current.NativeWindowHandle
[Shots2]::Front($mh, 1366, 768)

[Shots2]::Navs.Clear()
[Shots2]::EnumChildWindows($mh, [Shots2+EnumProc] { param($a, $b) [Shots2]::Cb($a, $b) }, [IntPtr]::Zero) | Out-Null
$navs = [Shots2]::Navs | Sort-Object { $_.T }
Write-Output "sidebar-navs=$($navs.Count)"
for ($i = 0; $i -lt $navs.Count; $i++) {
  Write-Output ("nav[$i] T=$($navs[$i].T)")
}
# settings..reports..suppliers..purchases..inventory..pos..dashboard  => POS = index 5
if ($navs.Count -lt 6) { throw "expected >=6 sidebar navs" }
$pos = $navs[5]
[Shots2]::Click([int](($pos.L + $pos.R) / 2), [int](($pos.T + $pos.B) / 2))
Start-Sleep -Seconds 1.2
[Shots2]::Front($mh, 1366, 768)
Start-Sleep -Milliseconds 300
[Shots2]::Save($mh, "$dir\pos-discount-0.png")
[Shots2]::Crop("$dir\pos-discount-0.png", "$dir\crop-search-borders.png", 680, 70, 560, 220)
[Shots2]::Crop("$dir\pos-discount-0.png", "$dir\crop-discount-0.png", 20, 380, 660, 340)

# Raise discount: focus the numeric then type a value (spinner is on the left).
$pt = [Shots2]::FindDiscountField("$dir\pos-discount-0.png")
$sx = $pt.X + 40
$sy = $pt.Y + 40
Write-Output "discount click screen=$sx,$sy (image $($pt.X),$($pt.Y))"
[Shots2]::Click($sx, $sy)
Start-Sleep -Milliseconds 250
[System.Windows.Forms.SendKeys]::SendWait("{HOME}+{END}")
Start-Sleep -Milliseconds 80
[System.Windows.Forms.SendKeys]::SendWait("5")
Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait("{TAB}")
Start-Sleep -Milliseconds 700
[Shots2]::Front($mh, 1366, 768)
[Shots2]::Save($mh, "$dir\pos-discount-gt0.png")
[Shots2]::Crop("$dir\pos-discount-gt0.png", "$dir\crop-discount-gt0.png", 20, 380, 660, 340)
[Shots2]::Crop("$dir\pos-discount-0.png", "$dir\crop-search-borders.png", 600, 250, 520, 200)

[Shots2]::Untop($mh)
Write-Output ALL_DONE
