$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

public static class CapOnly {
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
    if (w >= 180 && w <= 280 && hh >= 30 && hh <= 50 && r.L > 1100) Navs.Add(r);
    return true;
  }

  public static void Front(IntPtr h) {
    ShowWindow(h, 5);
    MoveWindow(h, 40, 40, 1366, 768, true);
    SetWindowPos(h, TOPMOST, 40, 40, 1366, 768, 0x0040);
    SetForegroundWindow(h);
    System.Threading.Thread.Sleep(200);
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
    Console.WriteLine("saved " + path);
  }

  public static void Crop(string src, string dst, int x, int y, int w, int h) {
    using (var bmp = new Bitmap(src)) {
      if (x + w > bmp.Width) w = bmp.Width - x;
      if (y + h > bmp.Height) h = bmp.Height - y;
      using (var c = bmp.Clone(new Rectangle(x, y, w, h), bmp.PixelFormat))
        c.Save(dst, ImageFormat.Png);
    }
  }
}
"@ -ReferencedAssemblies System.Drawing, System.Windows.Forms

$dir = "d:\صيدلية\artifacts\pos-discount-sync"
$p = Get-Process Pharmacy.Desktop
$h = $p.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { throw "no hwnd" }

[CapOnly]::Front($h)
[CapOnly]::Navs.Clear()
[CapOnly]::EnumChildWindows($h, [CapOnly+EnumProc] { param($a, $b) [CapOnly]::Cb($a, $b) }, [IntPtr]::Zero) | Out-Null
$navs = [CapOnly]::Navs | Sort-Object { $_.T }
Write-Output "navs=$($navs.Count)"
if ($navs.Count -lt 6) { throw "nav missing" }
$pos = $navs[5]
[CapOnly]::Click([int](($pos.L + $pos.R) / 2), [int](($pos.T + $pos.B) / 2))
Start-Sleep -Seconds 1.2
[CapOnly]::Front($h)
[CapOnly]::Save($h, "$dir\pos-discount-0.png")
[CapOnly]::Crop("$dir\pos-discount-0.png", "$dir\crop-search-borders.png", 600, 250, 520, 200)
[CapOnly]::Crop("$dir\pos-discount-0.png", "$dir\crop-discount-0.png", 20, 400, 640, 320)

$bmp = [System.Drawing.Bitmap]::FromFile("$dir\pos-discount-0.png")
$found = $false
for ($y = 480; $y -lt 620 -and -not $found; $y++) {
  for ($x = 100; $x -lt 450; $x++) {
    $c = $bmp.GetPixel($x, $y)
    if ([Math]::Abs($c.R - 13) -lt 30 -and [Math]::Abs($c.G - 148) -lt 35 -and [Math]::Abs($c.B - 136) -lt 35) {
      $cx = $x + 80; $cy = $y + 8
      Write-Output "discount click $($cx + 40),$($cy + 40)"
      [CapOnly]::Click($cx + 40, $cy + 40)
      $found = $true
      break
    }
  }
}
$bmp.Dispose()
Start-Sleep -Milliseconds 300
[System.Windows.Forms.SendKeys]::SendWait("{HOME}+{END}5{TAB}")
Start-Sleep -Milliseconds 900
[CapOnly]::Front($h)
[CapOnly]::Save($h, "$dir\pos-discount-gt0.png")
[CapOnly]::Crop("$dir\pos-discount-gt0.png", "$dir\crop-discount-gt0.png", 20, 400, 640, 320)
[CapOnly]::Untop($h)

$b = [System.Drawing.Bitmap]::FromFile("$dir\pos-discount-0.png")
Write-Output "--- borders ---"
for ($y = 280; $y -le 420; $y++) {
  $run = 0; $max = 0
  for ($x = 600; $x -lt 1120; $x++) {
    $c = $b.GetPixel($x, $y)
    $ok = ([Math]::Abs($c.R - 148) -lt 30 -and [Math]::Abs($c.G - 163) -lt 30 -and [Math]::Abs($c.B - 184) -lt 35) -or
          ([Math]::Abs($c.R - 13) -lt 30 -and [Math]::Abs($c.G - 148) -lt 35 -and $c.G -gt 80)
    if ($ok) { $run++; if ($run -gt $max) { $max = $run } } else { $run = 0 }
  }
  if ($max -gt 40) { Write-Output "y=$y max=$max" }
}
for ($x = 580; $x -lt 1140; $x++) {
  $run = 0; $max = 0
  for ($y = 280; $y -lt 420; $y++) {
    $c = $b.GetPixel($x, $y)
    $ok = ([Math]::Abs($c.R - 148) -lt 30 -and [Math]::Abs($c.G - 163) -lt 30 -and [Math]::Abs($c.B - 184) -lt 35) -or
          ([Math]::Abs($c.R - 13) -lt 30 -and [Math]::Abs($c.G - 148) -lt 35 -and $c.G -gt 80)
    if ($ok) { $run++; if ($run -gt $max) { $max = $run } } else { $run = 0 }
  }
  if ($max -gt 15) { Write-Output "x=$x max=$max" }
}
$b.Dispose()
Write-Output DONE
