param([string]$ProductPath,[string]$Images,[switch]$NoMaximize)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$g=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,$null)
$owner=[Windows.Window]::new()
$owner.Width=560;$owner.Height=520;$owner.ShowInTaskbar=$false;$owner.ShowActivated=$false
$owner.Left=-2700;$owner.Top=12;$owner.Show()
$f=[Reflection.BindingFlags]'NonPublic,Instance'
$t=$app.GetType('Pisces.AboutWindow')
function Wait-Render($ms=320) {
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $timer=[Windows.Threading.DispatcherTimer]::new()
 $timer.Interval=[timespan]::FromMilliseconds($ms)
 $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
 $timer.Start()
 [Windows.Threading.Dispatcher]::PushFrame($frame)
}
function Open-IsolatedAbout {
 $script:w=$t.GetConstructors($f)[0].Invoke(@($owner,$g.Resources))
 $w.WindowStartupLocation='Manual';$w.Left=-2700;$w.Top=12;$w.ShowActivated=$false
 $w.Show(); Wait-Render
}
function Read-AboutField($name){$t.GetField($name,$f).GetValue($w)}
function Select-AboutTab([bool]$license){$t.GetMethod('SelectPage',$f).Invoke($w,@($license))}
function Find-Glyph($parent,$name){
 if($parent.Name -eq $name){return $parent}
 for($i=0;$i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($parent);$i++){
   $child=Find-Glyph ([Windows.Media.VisualTreeHelper]::GetChild($parent,$i)) $name
   if($child){return $child}
 }
}
function Test-Caption([double]$radius){
 $button=$w.Content.Children[0].Child.Children[0].Children[1]
 $square=Find-Glyph $button CaptionSquare
 $restore=Find-Glyph $button CaptionRestore
 $full=$w.WindowState -eq 'Maximized'
 if(!$square -or !$restore -or $square.RadiusX -ne $radius -or $square.RadiusY -ne $radius -or
    $square.IsVisible -eq $full -or $restore.IsVisible -ne $full){throw "wrong caption for $radius/$full"}
}
function Assert-AboutSettled([bool]$license){
 if(Read-AboutField reveal){throw 'stale page motion'}
 $visible=Read-AboutField article
 if(!$visible.IsVisible -or !$visible.IsHitTestVisible -or $visible.Clip -or $visible.OpacityMask){throw 'active article masked'}
 $target=if($license){'licenses'}else{'credits'}
 if($visible.Document -ne (Read-AboutField $target)){throw "wrong document $target"}
 foreach($name in 'names','terms'){
   $tab=Read-AboutField $name
   $ink=$tab.Template.FindName('TabInk',$tab)
   if(!$ink -or $ink.Clip -or $ink.IsVisible -ne ($license -eq ($name -eq 'terms'))){throw "wrong final tab $name"}
 }
}
function Picture($name){
 if(!$Images){return}
 $view=$w.Content
 $bm=[Windows.Media.Imaging.RenderTargetBitmap]::new([int]$view.ActualWidth,[int]$view.ActualHeight,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $bm.Render($view)
 $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bm))
 $file=[IO.File]::Create((Join-Path $Images "$name.png"))
 $enc.Save($file)
 $file.Dispose()
}
try{
 Open-IsolatedAbout
 Test-Caption 3
 Picture about
 $article=$t.GetField('article',$f).GetValue($w)
 if($article.Document.Blocks.Count -lt 5){throw 'empty credits'}
 $article.ScrollToEnd()
 Wait-Render
 if($article.VerticalOffset -le 0){throw 'scroll'}
 $w.Width=340;$w.Height=310
 $t.GetMethod('SelectPage',$f).Invoke($w,@($true))
 Wait-Render
 Picture license
 if($article.VerticalOffset -gt 1 -or $article.Document.Blocks.Count -lt 10){throw 'licenses'}
 $buttons=$w.Content.Children[0].Child.Children[0].Children
 $actions=if($NoMaximize){@(2)}else{@(1,1,2)}
 foreach($i in $actions){
  $buttons[$i].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
  Wait-Render
  if($i -eq 1){Test-Caption 3;"State "+$w.WindowState}
 }
 if($w.IsVisible){throw 'close'}
 'PASS About'
 # Reuse the embedded control templates without constructing a reader or opening any account.
 $lab=[Windows.Markup.XamlReader]::Load($app.GetManifestResourceStream('Pisces.RhineControls.xaml'))
 foreach($key in $lab.Keys){$g.Resources[$key]=$lab[$key]}
 $g.Resources['RhineControlsMotion']=$true
 $g.Resources['AppBackdrop']=[Windows.Media.BrushConverter]::new().ConvertFromString('#E8E6E0')
 $lt=$app.GetType('Pisces.LensWindow')
 $static=[Reflection.BindingFlags]'NonPublic,Static'
 $reduced=$lt.GetField('reduceDesktopMotion',$static)
 $before=$reduced.GetValue($null)
 try{
   Open-IsolatedAbout
   Test-Caption 0
   Assert-AboutSettled $false
   Picture rhine-credits
   $credits=Read-AboutField article
   $credits.ScrollToEnd();Wait-Render
   if($credits.VerticalOffset -le 0){throw 'Rhine credit scroll'}
   $moving=$lt.GetProperty('WorkspaceMotion',$static).GetValue($null,$null)
   Select-AboutTab $true
   Wait-Render 44
   if($moving){
     $tab=Read-AboutField terms
     if(!$tab.Template.FindName('TabInk',$tab).Clip){throw 'no plate animation'}
     $seam=Read-AboutField reveal
     if(!$seam -or $seam.Y -le 0 -or $seam.Y -ge $credits.ActualHeight){throw 'inactive document motion'}
     Picture rhine-switch
     $start=$seam.Y
     Select-AboutTab $false
     $back=Read-AboutField reveal
     if(!$back -or [Math]::Abs($back.Y-$start) -gt .01){throw 'page interrupted discontinuously'}
     Wait-Render 350
     Assert-AboutSettled $false
     if($credits.VerticalOffset -le 0){throw 'scroll reset during reversal'}
     foreach($state in $true,$false,$true,$false,$true){Select-AboutTab $state;Wait-Render 48}
   }
   Wait-Render 360
   Assert-AboutSettled $true
   Picture rhine-licenses
   $licenseView=Read-AboutField article
   if($licenseView.VerticalOffset -gt 1 -or $licenseView.Document.Blocks.Count -lt 10){throw 'license content'}
   $licenseView.ScrollToEnd(); Wait-Render
   if($licenseView.VerticalOffset -le 0){throw 'license scroll'}
   Select-AboutTab $false;Wait-Render 51
   $w.Width=340;$w.Height=310;Wait-Render 160
   Assert-AboutSettled $false
   Picture rhine-narrow
   $reduced.SetValue($null,$true)
   Select-AboutTab $true
   Assert-AboutSettled $true
   Select-AboutTab $false
   Assert-AboutSettled $false
   $reduced.SetValue($null,$before)
   Select-AboutTab $true; Wait-Render 47
   $w.Hide();Wait-Render 82
   if(Read-AboutField reveal){throw 'hidden animation'}
   $w.Show();Wait-Render
   Assert-AboutSettled $true
   $w.Close()
   "PASS Rhine About switch, reversal, geometry, scrolling and motion setting (motion=$moving)"
 }finally{$reduced.SetValue($null,$before)}
}finally{$owner.Close()}
