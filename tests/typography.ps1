param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
# Windows PowerShell STA. No live session, credentials, screen capture or model calls.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$fonts=$app.GetType('Pisces.UiFonts',$true)
$bundle=$app.GetManifestResourceStream('Pisces.Fonts')
if(!$bundle -or $bundle.Length -gt 128KB){throw 'Expected only the two Latin display weights'}
$bundle.Dispose()

# An interrupted first run or a damaged file must not force a download or a new installation.
[string]$cache=Join-Path ([IO.Path]::GetTempPath()) ('pisces-fonts-'+[guid]::NewGuid().ToString('N'))
$extract=$fonts.GetMethod('Extract',$static)
try{
 $watch=[Diagnostics.Stopwatch]::StartNew()
 $null=$extract.Invoke($null,@($cache))
 $cold=$watch.ElapsedMilliseconds
 $path=Join-Path $cache 'HarmonyOS_Sans_Bold.ttf'
 $files=(Get-ChildItem -LiteralPath $cache -Filter '*.ttf' -Name|Sort-Object) -join ','
 if($files -cne 'HarmonyOS_Sans_Bold.ttf,HarmonyOS_Sans_Semibold.ttf'){throw "Unexpected bundled fonts: $files"}
 if($null -ne $fonts.GetMethod('PrepareCache',$static).Invoke($null,@([string]$path))){throw 'No system fallback on unusable storage'}
 $expected=(Get-FileHash -LiteralPath $path).Hash
 $stamp=(Get-Item $path).LastWriteTimeUtc
 $watch.Restart()
 $null=$extract.Invoke($null,@($cache))
 $warm=$watch.ElapsedMilliseconds
 if((Get-Item $path).LastWriteTimeUtc -ne $stamp){throw 'Rewrote healthy font'}
 $file=[IO.File]::OpenWrite($path)
 try{$file.Position=4000;$file.Write([byte[]](1,2,3,4),0,4)}finally{$file.Dispose()}
 if((Get-FileHash $path).Hash -eq $expected){throw 'Invalid corruption fixture'}
 $null=$extract.Invoke($null,@($cache))
 if((Get-FileHash $path).Hash -ne $expected -or (Get-ChildItem $cache -Filter '*.tmp')){throw 'Cache recovery failed'}
 if(!(Select-String -LiteralPath (Join-Path $cache LICENSE) -SimpleMatch 'GRANT OF LICENSE')){throw 'License missing'}
 "PASS offline fonts, no warm rewrite, same-size damage repaired (first $cold ms, warm $warm ms)"
}finally{
 if(Test-Path -LiteralPath $cache){
  Get-ChildItem -LiteralPath $cache -File | ForEach-Object {Remove-Item -LiteralPath $_.FullName}
  [IO.Directory]::Delete($cache)
 }
}

$desktop=[Windows.Application]::new()
$desktop.ShutdownMode='OnExplicitShutdown'
$window=[Windows.Window]::new()
$fonts.GetMethod('Apply',$static).Invoke($null,@($window))
$view=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',$static).Invoke($null,$null)
function Part($name){$view.FindName($name)}
function Glyphs($drawing) {
 if($drawing -is [Windows.Media.GlyphRunDrawing]){$drawing.GlyphRun}
 elseif($drawing -is [Windows.Media.DrawingGroup]){foreach($ch in $drawing.Children){Glyphs $ch}}
}
function Measure-Text($element){
 $element.Measure([Windows.Size]::new(930,260))
 $element.Arrange([Windows.Rect]::new($element.DesiredSize))
 $element.UpdateLayout()
}
foreach($part in 'HomeSource','HomeOutput','HomeSourceHint','WordSpeechPicker','StudyHeroWord','StudyRateHard','StudyTodayText','StudyContextText','Question','HomeTranslate','Send'){
 if((Part $part).FontFamily -ne $window.FontFamily){throw "Unexpected family on $part"}
}
if((Part ModelMenu).FontFamily.Source -notmatch 'MDL2'){throw 'Icon font replaced'}
if($window.FontFamily.Source -match 'HarmonyOS' -or $window.FontFamily.Source -notmatch 'Microsoft YaHei UI'){throw 'System body face lost'}
foreach($where in $window,(Part HomeSource),(Part Question),(Part StudyContextText),(Part StudyRateHard)){
 if([Windows.Media.TextOptions]::GetTextFormattingMode($where) -ne 'Ideal' -or
    [Windows.Media.TextOptions]::GetTextRenderingMode($where) -ne 'Auto'){throw "Unexpected text rendering: $where"}
}
if([Windows.Media.TextOptions]::GetTextFormattingMode((Part StudyHeroWord)) -ne 'Ideal'){throw 'Large word metrics must match FormattedText'}
$tip=[Windows.Controls.ToolTip]::new()
$tip.Content='朗读'
Measure-Text $tip
if($tip.FontFamily -ne $window.FontFamily -or [Windows.Media.TextOptions]::GetTextFormattingMode($tip) -ne 'Ideal'){throw 'Tooltip missed application typography'}
$menu=[Windows.Controls.ContextMenu]::new()
$item=[Windows.Controls.MenuItem]::new()
$item.Header='翻译'
$null=$menu.Items.Add($item)
Measure-Text $menu
if($item.FontFamily -ne $window.FontFamily){throw 'Menu missed application typography'}
$label=$app.GetType('Pisces.TranslationBubble').GetMethod('Label',$static)
$heading=$fonts.GetMethod('Heading',$static)
$lazy=$fonts.GetField('display',$static).GetValue($null)
foreach($sample in '选中单词','学习 02','123','Пример','中文 Title'){
 if($heading.Invoke($null,@($sample)) -ne $window.FontFamily){throw "Unexpected heading: $sample"}
}
$style=$fonts.GetMethod('PartOfSpeech',$static)
if($style.Invoke($null,@('释义')) -ne [Windows.FontStyles]::Normal -or
   $style.Invoke($null,@('adj.')) -ne [Windows.FontStyles]::Italic){throw 'Part of speech styling'}
function Test-Ink($block,[double]$scale,$expected,[double]$gutter){
 [Windows.Media.VisualTreeHelper]::SetRootDpi($block,[Windows.DpiScale]::new($scale,$scale))
 Measure-Text $block
 $runs=@(Glyphs ([Windows.Media.VisualTreeHelper]::GetDrawing($block)))
 if(!$runs.Count){throw "No glyphs at $scale"}
 foreach($run in $runs){
  $file=[IO.Path]::GetFileName($run.GlyphTypeface.FontUri.LocalPath)
  if($file -notmatch $expected -or $run.GlyphIndices.Contains([UInt16]0) -or
     $run.GlyphTypeface.StyleSimulations -ne 'None'){throw "Unexpected typeface $file for $($block.Text) at $scale"}
  $ink=$run.BuildGeometry().Bounds
  # The leading j extends to the left of the advance box. Its limit is
  # the host's viewport, not the first glyph's advance.
  if($ink.Top -lt -1 -or $ink.Bottom -gt $block.ActualHeight+1 -or
     $ink.Left -lt -$gutter -or $ink.Right -gt $block.ActualWidth+$gutter){throw "Clipped $file at $scale ($ink)"}
 }
}
function Test-Raster($block,[double]$scale){
 # Inspect antialiasing on alpha, independently of the wallpaper or ClearType.
 # Require intermediate coverage AND opaque stems, without fixing a particular
 # machine's font version, gamma, or number of distinct gray levels.
 $block.Text='开始学习 翻译 附上  Quick'
 $block.Foreground=[Windows.Media.Brushes]::White
 $block.UseLayoutRounding=$true
 Measure-Text $block
 $w=[int][Math]::Ceiling($block.ActualWidth*$scale)
 $h=[int][Math]::Ceiling($block.ActualHeight*$scale)
 $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96*$scale,96*$scale,[Windows.Media.PixelFormats]::Pbgra32)
 $bmp.Render($block)
 $pixels=[byte[]]::new(4*$w*$h)
 $bmp.CopyPixels($pixels,4*$w,0)
 $edge=0;$solid=0
 for($i=3;$i -lt $pixels.Length;$i+=4){
  $a=$pixels[$i]
  if($a -ge 240){$solid++}elseif($a -gt 15){$edge++}
 }
 if($edge -lt 20 -or $solid -lt 20 -or $solid -lt .18*($edge+$solid)){
  throw "Missing smooth edges or lost stroke contrast at $scale ($edge edge, $solid core)"
 }
}
$scales=1,1.25,1.5,1.75,2
$bleed=$app.GetType('Pisces.BubblePanel').GetField('InkBleed',$static).GetRawConstantValue()
foreach($scale in $scales){
 foreach($size in 11,14,16,21){
  foreach($weight in 'Normal','SemiBold','Bold'){
   foreach($scope in 'workspace','popup'){
    $block=$label.Invoke($null,@([double]$size))
    if($scope -eq 'workspace'){$block.FontFamily=$window.FontFamily}
    elseif($block.FontFamily.Source -ne 'Segoe UI, Microsoft YaHei UI'){throw 'Unexpected popup font'}
    if($scope -eq 'workspace'){
     [Windows.Media.TextOptions]::SetTextFormattingMode($block,[Windows.Media.TextOptions]::GetTextFormattingMode((Part HomeSource)))
    }
    $block.FontWeight=$weight
    $gutter=if($scope -eq 'popup'){$bleed}else{2}
    $block.Text='翻译词义学习'
    Test-Ink $block $scale '^(msyh|msyhbd)\.(ttc|ttf)$' $gutter
    $block.Text='jeopardize gypqj 8023'
    Test-Ink $block $scale '^seg.*\.ttf$' $gutter
    if($weight -eq 'Bold' -and $size -in 14,21){Test-Raster $block $scale}
   }
  }
 }
}
if($lazy.IsValueCreated){throw 'Translation unnecessarily loaded study fonts'}
$type=$app.GetType('Pisces.LensWindow')
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$owner=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
$place=$type.GetMethod('PlacePrompt',$flags)
foreach($scale in $scales){
 foreach($weight in 'Semibold','Bold'){
  $block=[Windows.Controls.TextBlock]::new()
  $block.Text='jeopardize gypqj'
  $block.FontFamily=$heading.Invoke($null,@($block.Text))
  $block.FontWeight=$weight
  $block.FontSize=if($weight -eq 'Bold'){63}else{23}
  # The study scroll presenter reserves 11 DIPs and the lexicon inset is at least 11.
  Test-Ink $block $scale "^HarmonyOS_Sans_$weight\.ttf$" 11
 }
 foreach($zoom in 1.0,1.092,1.625){
  $type.GetField('workspaceScale',$flags).SetValue($owner,[double]$zoom)
  $place.Invoke($owner,@($block,[double]37))
  $pixels=$block.RenderTransform.Value.OffsetY*$scale*$zoom
  if([math]::Abs($pixels-[math]::Round($pixels)) -gt .001 -or
     [math]::Abs($pixels-37*$scale*$zoom) -gt .501){throw "Fractional prompt at $scale x $zoom"}
 }
 "PASS real Latin and CJK faces, edge coverage, stem contrast and ink bounds at scale $scale"
}
$phonetic=Part StudyHeroIpa
$phonetic.Text='/dʒɛpədɑɪz/ ɪʊɛʌɔɒɜɚɝˈˌːʃ'
Measure-Text $phonetic
$runs=@(Glyphs ([Windows.Media.VisualTreeHelper]::GetDrawing($phonetic)))
if(!$runs.Count){throw 'No pronunciation glyphs'}
foreach($run in $runs){
 if($run.GlyphIndices.Contains([UInt16]0) -or $run.GlyphTypeface.FontUri.LocalPath -match 'HarmonyOS'){throw 'IPA coverage'}
}
$screen=$fonts.GetMethod('Screen',$static)
foreach($weight in [Drawing.FontStyle]::Regular,[Drawing.FontStyle]::Bold){
 $face=$screen.Invoke($null,@([single]18,$weight))
 try{if($face.Name -ne 'Microsoft YaHei UI' -or $face.Height -lt 16){throw 'Screenshot font'}}finally{$face.Dispose()}
}
'PASS system body and popup, lazy Latin display, tooltip, screenshot, IPA and icon fonts'
