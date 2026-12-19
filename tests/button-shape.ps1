param([string]$ProductPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $ProductPath).Path))
$g=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,$null)
$b=$g.FindName('HomeTranslate')
foreach($enabled in $false,$true){
 $b.IsEnabled=$enabled
 $size=[Windows.Size]::new(96,$b.MinHeight)
 $b.Measure($size)
 $b.Arrange([Windows.Rect]::new($size))
 $b.UpdateLayout()
 foreach($scale in 1,1.25,1.5,1.75,2){
  $w=[int]($scale*$b.ActualWidth)
  $h=[int]($scale*$b.ActualHeight)
  $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96*$scale,96*$scale,[Windows.Media.PixelFormats]::Pbgra32)
  $bmp.Render($b)
  $pixels=[byte[]]::new($w*$h*4)
  $bmp.CopyPixels($pixels,$w*4,0)
  $rows=for($y=0;$y -lt $h;$y++){
    $left=0;$right=0
    while($left -lt $w -and $pixels[4*($y*$w+$left)+3] -lt 60){$left++}
    while($right -lt $w -and $pixels[4*($y*$w+$w-1-$right)+3] -lt 60){$right++}
    if([Math]::Abs($left-$right) -gt 1){throw 'asymmetric sides'}
    $left
  }
  $rows=@($rows|Where-Object {$_ -lt $w})
  if([math]::Abs($rows.Count - 38*$scale) -gt 1){throw 'clipped height'}
  $h=$rows.Count
  for($y=0;$y -lt $h/2;$y++){
    if([Math]::Abs($rows[$y]-$rows[$h-1-$y]) -gt 2){throw "uneven top and bottom at $scale ($y)"}
  }
  if($rows[0] -lt $h*.28 -or $rows[0] -gt $h*.55 -or $rows[[int]($h/2)] -gt 1){throw "wrong silhouette at $scale"}
  "PASS translated action enabled=$enabled scale=$scale"
 }
}
