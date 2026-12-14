Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms @"
using System;using System.Runtime.InteropServices;using System.Text;using System.Drawing;using System.Drawing.Imaging;
public class CapX {
  public static readonly IntPtr TOPMOST=new IntPtr(-1);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int n);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out RECT r);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc lp,IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h,StringBuilder s,int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h,IntPtr hdc,uint flags);
  public delegate bool EnumProc(IntPtr h,IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
  public static IntPtr FindTitle(uint pid,string part){
    IntPtr f=IntPtr.Zero;
    EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p); if(p!=pid||!IsWindowVisible(h)) return true;
      var sb=new StringBuilder(512); GetWindowText(h,sb,512);
      if(sb.ToString().IndexOf(part)>=0){ f=h; return false; } return true; },IntPtr.Zero);
    return f;
  }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(40); mouse_event(0x0002,0,0,0,UIntPtr.Zero); mouse_event(0x0004,0,0,0,UIntPtr.Zero); }
  public static void Shot(IntPtr h,string path){
    RECT r; GetWindowRect(h,out r); int w=r.Right-r.Left; int ht=r.Bottom-r.Top;
    using(var bmp=new Bitmap(w,ht,PixelFormat.Format32bppArgb))
    using(var g=Graphics.FromImage(bmp)){
      IntPtr hdc=g.GetHdc(); bool ok=PrintWindow(h,hdc,2); g.ReleaseHdc(hdc);
      if(!ok) g.CopyFromScreen(r.Left,r.Top,0,0,new Size(w,ht));
      bmp.Save(path,ImageFormat.Png);
    }
  }
}
"@
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$out = "d:\صيدلية\artifacts\users-tab"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$p = Get-Process Pharmacy.Desktop | Select-Object -First 1
if (-not $p) { throw "Pharmacy.Desktop not running" }

Get-Process | Where-Object { $_.MainWindowTitle -match "Grok Build|Cursor" -and $_.MainWindowHandle -ne 0 } |
  ForEach-Object { [CapX]::ShowWindow($_.MainWindowHandle, 6) | Out-Null }

foreach ($part in @("تغيير كلمة","تنبيه","تعذر","إضافة مستخدم","تعديل مستخدم","سجل النشاط")) {
  $d = [CapX]::FindTitle([uint32]$p.Id, $part)
  if ($d -ne [IntPtr]::Zero -and $d -ne $p.MainWindowHandle) {
    [CapX]::PostMessage($d, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
  }
}

[CapX]::ShowWindow($p.MainWindowHandle, 3) | Out-Null
[CapX]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 500

function Invoke-ByName([System.Windows.Automation.AutomationElement]$root, [string]$name) {
  $cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $name)
  $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
  if (-not $el) { return $false }
  try {
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    return $true
  } catch {
    try {
      $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
      return $true
    } catch {
      $r = $el.Current.BoundingRectangle
      [CapX]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
      return $true
    }
  }
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
# Ensure Settings then Users
Invoke-ByName $root "الإعدادات" | Out-Null
Start-Sleep -Milliseconds 400
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$okUsers = Invoke-ByName $root "المستخدمون"
"usersTab=$okUsers"
Start-Sleep -Milliseconds 600

$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
[CapX]::Shot($p.MainWindowHandle, "$out\01-users-actions-bar.png")
"saved 01"

# List matching buttons
$btnCond = New-Object System.Windows.Automation.PropertyCondition(
  [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
  [System.Windows.Automation.ControlType]::Button)
$btns = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
foreach ($b in $btns) {
  $n = $b.Current.Name
  if ($n -match "مستخدم|نشاط|تفعيل|كلمة|إضافة") { "btn: $n enabled=$($b.Current.IsEnabled)" }
}

$openedAdd = Invoke-ByName $root "+ إضافة مستخدم جديد"
if (-not $openedAdd) { $openedAdd = Invoke-ByName $root "إضافة مستخدم جديد" }
"openAdd=$openedAdd"
Start-Sleep -Milliseconds 700
$add = [CapX]::FindTitle([uint32]$p.Id, "إضافة مستخدم")
if ($add -ne [IntPtr]::Zero) {
  [CapX]::SetWindowPos($add, [CapX]::TOPMOST, 0, 0, 0, 0, 3) | Out-Null
  [CapX]::Shot($add, "$out\02-add-user-basic.png"); "saved 02"
  $droot = [System.Windows.Automation.AutomationElement]::FromHandle($add)
  Invoke-ByName $droot "الصلاحيات" | Out-Null
  Start-Sleep -Milliseconds 400
  [CapX]::Shot($add, "$out\03-add-user-permissions.png"); "saved 03"
  [CapX]::PostMessage($add, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
  Start-Sleep -Milliseconds 400
} else { "ADD FAILED" }

$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
# Select admin cell
$admin = $root.FindFirst(
  [System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "admin")))
if ($admin) {
  $ar = $admin.Current.BoundingRectangle
  [CapX]::Click([int]($ar.X + $ar.Width / 2), [int]($ar.Y + $ar.Height / 2))
  "selected admin"
  Start-Sleep -Milliseconds 400
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$openedAct = Invoke-ByName $root "سجل النشاط"
"openAct=$openedAct"
Start-Sleep -Milliseconds 700
$act = [CapX]::FindTitle([uint32]$p.Id, "سجل النشاط")
if ($act -ne [IntPtr]::Zero) {
  [CapX]::SetWindowPos($act, [CapX]::TOPMOST, 0, 0, 0, 0, 3) | Out-Null
  [CapX]::Shot($act, "$out\04-activity-log.png"); "saved 04"
  [CapX]::PostMessage($act, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
} else { "ACT FAILED" }

Get-ChildItem "$out\0*.png" | Format-Table Name, Length -AutoSize
