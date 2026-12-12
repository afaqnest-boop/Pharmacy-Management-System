$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing,System.Windows.Forms,UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @"
using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices; using System.Text;
public static class FullShot {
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
    var cn = new StringBuilder(256); GetClassName(h, cn, 256);
    if (cn.ToString().IndexOf("Window.8") < 0) return true;
    RECT r; GetWindowRect(h, out r);
    int w = r.R-r.L, hh=r.B-r.T;
    if (w>=180 && w<=280 && hh>=30 && hh<=50 && r.L>1000) Navs.Add(r);
    return true;
  }
  public static void Front(IntPtr h, int w, int hh) {
    if (IsIconic(h)) ShowWindow(h, 9);
    ShowWindow(h, 5);
    MoveWindow(h, 40, 40, w, hh, true);
    SetWindowPos(h, TOPMOST, 40, 40, w, hh, 0x0040);
    SetForegroundWindow(h);
    System.Threading.Thread.Sleep(300);
  }
  public static void Untop(IntPtr h) { SetWindowPos(h, NOTOPMOST, 40, 40, 1366, 768, 0x0040); }
  public static void Click(int x, int y) { SetCursorPos(x,y); System.Threading.Thread.Sleep(50); mouse_event(0x0002,0,0,0,UIntPtr.Zero); mouse_event(0x0004,0,0,0,UIntPtr.Zero); }
  public static void Save(IntPtr h, string path) {
    RECT r; GetWindowRect(h, out r);
    int w=Math.Max(1,r.R-r.L), hh=Math.Max(1,r.B-r.T);
    using (var bmp=new Bitmap(w,hh,PixelFormat.Format32bppArgb))
    using (var g=Graphics.FromImage(bmp)) {
      g.CopyFromScreen(r.L,r.T,0,0,new Size(w,hh),CopyPixelOperation.SourceCopy);
      bmp.Save(path, ImageFormat.Png);
    }
    Console.WriteLine("saved "+path+" "+w+"x"+hh+" @"+r.L+","+r.T);
  }
  public static void Crop(string src,string dst,int x,int y,int w,int h) {
    using (var bmp=new Bitmap(src)) {
      if (x+w>bmp.Width) w=bmp.Width-x; if (y+h>bmp.Height) h=bmp.Height-y;
      using (var c=bmp.Clone(new Rectangle(x,y,Math.Max(1,w),Math.Max(1,h)), bmp.PixelFormat)) c.Save(dst, ImageFormat.Png);
    }
  }
}
"@ -ReferencedAssemblies System.Drawing,System.Windows.Forms

function Find-Win([string]$part) {
  $root=[System.Windows.Automation.AutomationElement]::RootElement
  foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.Condition]::TrueCondition)) {
    if ($w.Current.Name -like "*$part*") { return $w }
  }
  $null
}
function Set-Val($el,[string]$v) {
  $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($v)
}

$dir='d:\صيدلية\artifacts\pos-discount-sync'
$login=$null
for($i=0;$i -lt 30;$i++){ $login=Find-Win 'تسجيل الدخول'; if($login){break}; Start-Sleep -Milliseconds 200 }
if(-not $login){ throw 'login missing' }
$lh=[IntPtr]$login.Current.NativeWindowHandle
[FullShot]::Front($lh,560,700)
$edits=$login.FindAll([System.Windows.Automation.TreeScope]::Descendants,(New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit)))
# Try both credential orders
Set-Val $edits[0] 'admin'; Set-Val $edits[1] '1234'
$buttons=$login.FindAll([System.Windows.Automation.TreeScope]::Descendants,(New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)))
$best=$null;$bestY=-1
foreach($b in $buttons){ $r=$b.Current.BoundingRectangle; if($r.Height -gt 40 -and $r.Y -gt $bestY){ $bestY=$r.Y; $best=$b } }
$br=$best.Current.BoundingRectangle
[FullShot]::Click([int]($br.X+$br.Width/2),[int]($br.Y+$br.Height/2))
Start-Sleep -Seconds 3

$main=$null
for($i=0;$i -lt 40;$i++){
  $c=Find-Win 'صيدلية الشفاء'
  if($c -and $c.Current.Name -notlike '*تسجيل*'){ $main=$c; break }
  # retry password swap if still on login
  $still=Find-Win 'تسجيل الدخول'
  if($still -and $i -eq 8){
    $ed=$still.FindAll([System.Windows.Automation.TreeScope]::Descendants,(New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit)))
    Set-Val $ed[0] '1234'; Set-Val $ed[1] 'admin'
    Start-Sleep -Milliseconds 100
    Set-Val $ed[0] 'admin'; Set-Val $ed[1] '1234'
    $bt=$still.FindAll([System.Windows.Automation.TreeScope]::Descendants,(New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button)))
    $bb=$null;$by=-1
    foreach($b in $bt){ $r=$b.Current.BoundingRectangle; if($r.Height -gt 40 -and $r.Y -gt $by){ $by=$r.Y; $bb=$b } }
    $r=$bb.Current.BoundingRectangle
    [FullShot]::Click([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
  }
  Start-Sleep -Milliseconds 250
}
if(-not $main){ throw 'main missing' }
$mh=[IntPtr]$main.Current.NativeWindowHandle
[FullShot]::Front($mh,1366,768)
Start-Sleep -Milliseconds 400
[FullShot]::Navs.Clear()
[FullShot]::EnumChildWindows($mh,[FullShot+EnumProc]{param($a,$b)[FullShot]::Cb($a,$b)},[IntPtr]::Zero)|Out-Null
$navs=[FullShot]::Navs | Sort-Object {$_.T}
Write-Output "navs=$($navs.Count)"
$pos=$navs[5]
[FullShot]::Click([int](($pos.L+$pos.R)/2),[int](($pos.T+$pos.B)/2))
Start-Sleep -Seconds 1.3
[FullShot]::Front($mh,1366,768)
[FullShot]::Save($mh,"$dir\pos-discount-0.png")
[FullShot]::Crop("$dir\pos-discount-0.png","$dir\crop-search-borders.png",600,250,520,200)
[FullShot]::Crop("$dir\pos-discount-0.png","$dir\crop-discount-0.png",20,400,640,320)

# discount via spinner-up (empty cart no longer zeroes the value)
for($i=0;$i -lt 8;$i++){ [FullShot]::Click(40+255, 40+548); Start-Sleep -Milliseconds 70 }
Start-Sleep -Milliseconds 600
[FullShot]::Front($mh,1366,768)
[FullShot]::Save($mh,"$dir\pos-discount-gt0.png")
[FullShot]::Crop("$dir\pos-discount-gt0.png","$dir\crop-discount-gt0.png",20,400,640,320)

# border check shell color
$b=[System.Drawing.Bitmap]::FromFile("$dir\pos-discount-0.png")
Write-Output '---borders---'
for($y=280;$y -le 420;$y++){
  $max=0;$run=0
  for($x=600;$x -lt 1120;$x++){
    $c=$b.GetPixel($x,$y)
    $ok=([Math]::Abs($c.R-148) -lt 30 -and [Math]::Abs($c.G-163) -lt 30 -and [Math]::Abs($c.B-184) -lt 35) -or ([Math]::Abs($c.R-13) -lt 30 -and [Math]::Abs($c.G-148) -lt 35 -and $c.G -gt 80)
    if($ok){$run++;if($run -gt $max){$max=$run}}else{$run=0}
  }
  if($max -gt 40){Write-Output "y=$y max=$max"}
}
for($x=580;$x -lt 1140;$x++){
  $max=0;$run=0
  for($y=280;$y -lt 420;$y++){
    $c=$b.GetPixel($x,$y)
    $ok=([Math]::Abs($c.R-148) -lt 30 -and [Math]::Abs($c.G-163) -lt 30 -and [Math]::Abs($c.B-184) -lt 35) -or ([Math]::Abs($c.R-13) -lt 30 -and [Math]::Abs($c.G-148) -lt 35 -and $c.G -gt 80)
    if($ok){$run++;if($run -gt $max){$max=$run}}else{$run=0}
  }
  if($max -gt 15){Write-Output "x=$x max=$max"}
}
$b.Dispose()
[FullShot]::Untop($mh)
Write-Output ALL_OK

