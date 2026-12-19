param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) "Pisces.exe"))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing,System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ShellIconTest {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern uint PrivateExtractIcons(string file,int index,int w,int h,out IntPtr icon,out uint id,uint count,uint flags);
 [DllImport("user32.dll")]public static extern bool DestroyIcon(IntPtr h);
 [DllImport("user32.dll")]public static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
 [DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
"@
$null=[ShellIconTest]::SetProcessDpiAwarenessContext([intptr](-4))
$ProductPath=(Resolve-Path -LiteralPath $ProductPath).Path
$asm=[Reflection.Assembly]::LoadFrom($ProductPath)
$icons=$asm.GetType('Pisces.BrandIcons')
$f=[Reflection.BindingFlags]'Static,NonPublic'
$wm=$icons.GetMethod('WindowImage',$f).Invoke($null,$null)
$sizes=16,20,24,28,32,36,40,48,56,64,72,80,96,128,256
if((($wm.Decoder.Frames.PixelWidth | Sort-Object) -join ',') -ne ($sizes -join ',')){throw "incomplete WPF ICO"}
function Assert-Tile([Drawing.Bitmap]$bitmap,[string]$name){
 $n=$bitmap.Width
 $edge=$bitmap.GetPixel(0,0)
 $fill=$bitmap.GetPixel([int]($n/2),[int]($n*.2))
 $center=$bitmap.GetPixel([int]($n/2),[int]($n/2))
 if($edge.A -gt 10 -or $fill.Name -ne 'fff8f7f2' -or $center.R -gt 160 -or $center.A -ne 255){throw "invalid $name at $n ($edge $fill $center)"}
}
foreach($n in $sizes){
 $h=[IntPtr]::Zero
 $id=[uint32]0
 if([ShellIconTest]::PrivateExtractIcons($ProductPath,0,$n,$n,[ref]$h,[ref]$id,1,0) -ne 1){throw "native extraction $n"}
 try{
  $icon=[Drawing.Icon]::FromHandle($h)
  $bitmap=$icon.ToBitmap()
  if($bitmap.Width -ne $n){throw "size $n"}
  Assert-Tile $bitmap "EXE"
  $bitmap.Dispose()
 }finally{$null=[ShellIconTest]::DestroyIcon($h)}
}
'PASS native EXE and WPF sizes'
foreach($dark in $false,$true){
 $tray=$icons.GetMethod('Tray',$f).Invoke($null,@($dark))
 $bmp=$tray.ToBitmap()
 $maxAlpha=0
 $p=$null
 for($x=0;$x -lt $bmp.Width;$x++){for($y=0;$y -lt $bmp.Height;$y++){
  $c=$bmp.GetPixel($x,$y)
  if($c.A -gt $maxAlpha){$maxAlpha=$c.A;$p=$c}
 }}
 if($maxAlpha -lt 210 -or $bmp.GetPixel(0,0).A -ne 0 -or (($p.R -gt 200) -ne $dark)){throw "wrong notification icon $p"}
 $bmp.Dispose()
 $tray.Dispose()
}
'PASS transparent notification icons'
$window=[Windows.Window]::new()
$window.Icon=$wm
$window.ShowInTaskbar=$false
$window.ShowActivated=$false
$window.WindowStartupLocation='Manual'
$window.Left=-2900;$window.Top=20;$window.Width=410;$window.Height=355
$window.Show()
try{
 $handle=[Windows.Interop.WindowInteropHelper]::new($window).Handle
 foreach($kind in 0,1){
  $h=[ShellIconTest]::SendMessage($handle,127,[IntPtr]$kind,[IntPtr]::Zero)
  $bitmap=[Drawing.Icon]::FromHandle($h).ToBitmap()
  Assert-Tile $bitmap "WPF $kind"
  "PASS WM_GETICON $kind $($bitmap.Width)px"
  $bitmap.Dispose()
 }
}finally{$window.Close()}
