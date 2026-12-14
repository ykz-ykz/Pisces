param([string]$ProductPath,[string]$Images)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$g=[Windows.Markup.XamlReader]::Load($app.GetManifestResourceStream('Pisces.Reader.xaml'))
$owner=[Windows.Window]::new()
$owner.Width=560;$owner.Height=520;$owner.Show()
$f=[Reflection.BindingFlags]'NonPublic,Instance'
$t=$app.GetType('Pisces.AboutWindow')
function Wait-Render {
 $frame=[Windows.Threading.DispatcherFrame]::new()
 $timer=[Windows.Threading.DispatcherTimer]::new()
 $timer.Interval=[timespan]::FromMilliseconds(320)
 $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
 $timer.Start()
 [Windows.Threading.Dispatcher]::PushFrame($frame)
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
 $w=$t.GetConstructors($f)[0].Invoke(@($owner,$g.Resources))
 $w.Show()
 Wait-Render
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
 foreach($i in 1,1,2){
  $buttons[$i].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
  Wait-Render
  if($i -eq 1){"State "+$w.WindowState}
 }
 if($w.IsVisible){throw 'close'}
 'PASS About'
}finally{$owner.Close()}
