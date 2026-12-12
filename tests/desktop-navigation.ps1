param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) "Pisces.exe"))
# Interactive Windows PowerShell STA smoke test, opens a temporary window using current settings.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing,System.Windows.Forms
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$t=$app.GetType('Pisces.LensWindow')
$desktop=[Windows.Application]::new()
# Button events below run outside Application.Run. Install the same UI context for async continuations.
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($desktop.Dispatcher))
$desktop.ShutdownMode=[Windows.ShutdownMode]::OnExplicitShutdown
$w=[Activator]::CreateInstance($t,@([Drawing.SystemIcons]::Application))
$f=[Reflection.BindingFlags]'NonPublic,Instance'
function Wait-Render($ms=265) {
 $frame=New-Object Windows.Threading.DispatcherFrame
 $timer=New-Object Windows.Threading.DispatcherTimer
 $timer.Interval=[timespan]::FromMilliseconds($ms)
 $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
 $timer.Start()
 [Windows.Threading.Dispatcher]::PushFrame($frame)
}
function Show-Desktop {$t.GetMethod('RequestOpen',$f).Invoke($w,@($false)); Wait-Render}
function Press-Caption($name){
 $button=$w.Content.FindName($name)
 $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Render
 if($name -eq "HideDesktop" -and $w.IsVisible){throw "Tray hide failed"}
 "$name $($w.WindowState) visible $($w.IsVisible)"
}
Show-Desktop
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class FrameTest {
[DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h,int a,out int v,int n);
[DllImport("user32.dll")] public static extern int GetWindowRgn(IntPtr h,IntPtr r);
[DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr r);
[DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int a,int b,int c,int d);
}
"@
$handle=[Windows.Interop.WindowInteropHelper]::new($w).Handle
$x=0
$hr=[FrameTest]::DwmGetWindowAttribute($handle,33,[ref]$x,4)
$r=[FrameTest]::CreateRectRgn(0,0,1,1)
"corner=$x hr=$hr region=$([FrameTest]::GetWindowRgn($handle,$r))"
[void][FrameTest]::DeleteObject($r)
function Invoke-Nav($name){
 $w.Content.FindName($name).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
foreach($key in 'OpenStudy','OpenRecent','OpenUsage','Config','NavHome'){
 Invoke-Nav $key
 Wait-Render 58
 $page=$t.GetField('currentPage',$f).GetValue($w)
 if($t.GetField("navCurrent",$f).GetValue($w) -ne $key){throw "wrong navigation target $key"}
 $mark=$w.Content.FindName('NavMark').RenderTransform
 "$key -> $($page.Name) alpha $([math]::Round($page.Opacity,3)) shift $([math]::Round($page.RenderTransform.Value.OffsetY,2)) marker $($mark.HasAnimatedProperties)"
 Wait-Render
 if($page.Opacity -ne 1 -or $page.RenderTransform.Value.OffsetY -ne 0){throw 'unsettled'}
}
Invoke-Nav OpenUsage
Invoke-Nav OpenStudy
Invoke-Nav OpenRecent
Wait-Render
if($t.GetField("currentPage",$f).GetValue($w).Name -ne "RecentPanel"){throw "stale target"}
"rapid -> "+$t.GetField('currentPage',$f).GetValue($w).Name
Invoke-Nav NavHome
Wait-Render
"watch idle "+$t.GetField('viewerWatch',$f).GetValue($w).IsEnabled
"Chrome: "+[Windows.Shell.WindowChrome]::GetWindowChrome($w).CaptionHeight
Press-Caption MaximizeDesktop
$w.Content.FindName('HideDesktop').PointToScreen([Windows.Point]::new(0,0)) | Out-String
$w.Content.PointToScreen([Windows.Point]::new(0,0)) | Out-String
[Windows.Forms.Screen]::FromHandle([Windows.Interop.WindowInteropHelper]::new($w).Handle).WorkingArea | Out-String
$w.Content.PointToScreen([Windows.Point]::new($w.Content.ActualWidth,$w.Content.ActualHeight)) | Out-String
Press-Caption MaximizeDesktop
Press-Caption MinimizeDesktop
Show-Desktop
Press-Caption HideDesktop
Show-Desktop
"restored "+$w.IsVisible
$t.GetField('quitting',$f).SetValue($w,$true)
$w.Close()
Wait-Render
"loaded $($w.IsLoaded) visible $($w.IsVisible) hwnd $([Windows.Interop.WindowInteropHelper]::new($w).Handle)"



if($w.IsVisible -or $w.IsLoaded -or [Windows.Interop.WindowInteropHelper]::new($w).Handle -ne [IntPtr]::Zero){throw "window still open"}
"closed window successfully"
