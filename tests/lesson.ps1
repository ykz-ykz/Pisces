param([switch]$LargeLayout,[switch]$QuizLayout,[switch]$UiAudio,[switch]$NativeEdges,[switch]$WorkspaceFlow,[switch]$RhineTheme,[switch]$RhineFlow,[ValidateSet('play','background','recent','handoff','skip','key','minimize','tray','classic','reduced','settings')][string]$LaunchCase,[string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) "Pisces.exe"),[string]$Images)
# Run under Windows PowerShell STA. Never use the live vocabulary for simulated answers.
$ErrorActionPreference='Stop'
if($NativeEdges){
Add-Type -TypeDefinition 'using System;using System.Runtime.InteropServices; public class NativeShot{[DllImport("user32.dll")]public static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);[DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr h);}'
[NativeShot]::SetProcessDpiAwarenessContext([intptr](-4))
}
Add-Type -AssemblyName PresentationFramework,System.Drawing,System.Windows.Forms
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$t=$app.GetType('Pisces.LensWindow')
$desktop=[Windows.Application]::new()
# Button events below run outside Application.Run. Install the same UI context for async continuations.
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($desktop.Dispatcher))
$desktop.ShutdownMode=[Windows.ShutdownMode]::OnExplicitShutdown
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
$s=[Reflection.BindingFlags]'NonPublic,Static'
[string]$root=Join-Path ([IO.Path]::GetTempPath()) ("pisces-lesson-"+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root)|Out-Null
$v=$app.GetType('Pisces.VocabStore')
$b=$app.GetType('Pisces.WordbookStore')
$store=$v.GetConstructors($f)[0].Invoke(@($root))
$books=$b.GetConstructors($f)[0].Invoke(@($root,$store))
$v.GetField('Local',$s).SetValue($null,$store)
$b.GetField('Local',$s).SetValue($null,$books)
if($v.GetField('Local',$s).GetValue($null) -ne $store -or $b.GetField('Local',$s).GetValue($null) -ne $books){throw 'Not isolated'}
$v.GetMethod('SetAutoSpeak',$f).Invoke($store,@($false))
$v.GetMethod('SetAutoAiEnrich',$f).Invoke($store,@($false))
foreach($name in 'RecentStore','UsageHistory'){
 $ty=$app.GetType("Pisces.$name")
 [string]$path=Join-Path $root $name
 $test=$ty.GetConstructors($f)[0].Invoke(@($path))
 $ty.GetField('Local',$s).SetValue($null,$test)
}
$w=[Activator]::CreateInstance($t,@([Drawing.SystemIcons]::Application))
$wPref=$t.GetField('preferences',$f).GetValue($w)
$t.GetField("preferences",$f).SetValue($w,[Activator]::CreateInstance($wPref.GetType()))
$t.GetField('preferences',$f).GetValue($w).AutoMorph=0
$i=0
foreach($word in 'attach','shelter','adopt','quiet','detail','letter'){
 $i++
 $meaning=@('附上','庇护','收养','安静','细节','信件')[$i-1]
 $null=$v.GetMethod('AddManual',$f).Invoke($store,@($word,$meaning,'', "The word **$word** appears here."))
}
function Part($n){$w.Content.FindName($n)}
function Push($n){
 $btn=Part $n
 if(!$btn.IsVisible -or !$btn.IsEnabled){throw "not available $n (visible=$($btn.IsVisible) enabled=$($btn.IsEnabled) window=$($w.WindowState) page=$(Read-Field studyPage) nav=$(Read-Field navCurrent))"}
 $btn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
function Picture($name){
 if(!$Images){return}
 $view=$w.Content
 $dpi=[Windows.Media.VisualTreeHelper]::GetDpi($view)
 $bm=[Windows.Media.Imaging.RenderTargetBitmap]::new([math]::Ceiling($view.ActualWidth*$dpi.DpiScaleX),[math]::Ceiling($view.ActualHeight*$dpi.DpiScaleY),
    $dpi.PixelsPerInchX,$dpi.PixelsPerInchY,[Windows.Media.PixelFormats]::Pbgra32)
 $bm.Render($view)
 $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bm))
 $file=[IO.File]::Create((Join-Path $Images "$name.png"))
 $enc.Save($file)
 $file.Dispose()
}
function Read-Field($n){$t.GetField($n,$f).GetValue($w)}
function Step-Name{
 $route=Read-Field journey
 $step=$route.GetType().GetProperty('Current',$f).GetValue($route,$null)
 $step.GetType().GetField('Stage',$f).GetValue($step).ToString()
}
function ReviewCount{$v.GetMethod('GetStats',$f).Invoke($store,$null).TotalReviews}
function Capture($name){
 $btn=Part $name
 $wasEnabled=$btn.IsEnabled; $btn.IsEnabled=$true
 Wait-Render 400
 $pt=$btn.PointToScreen([Windows.Point]::new(0,0))-$w.PointToScreen([Windows.Point]::new(0,0))
 $scale=[Windows.PresentationSource]::FromVisual($w).CompositionTarget.TransformToDevice.M11
 "$name $pt $scale"
 $bmp=[Drawing.Bitmap]::new([int]($w.ActualWidth*$scale),[int]($w.ActualHeight*$scale))
 $graphics=[Drawing.Graphics]::FromImage($bmp)
 $dc=$graphics.GetHdc()
 [NativeShot]::PrintWindow([Windows.Interop.WindowInteropHelper]::new($w).Handle,$dc,3)
 $graphics.ReleaseHdc($dc)
 $graphics.Dispose()
 $rect=[Drawing.Rectangle]::new([int]$pt.X-6,[int]$pt.Y-5,[int]($btn.ActualWidth*$scale)+12,[int]($btn.ActualHeight*$scale)+10)
 $crop=$bmp.Clone($rect,$bmp.PixelFormat)
 $btn.IsEnabled=$wasEnabled
 if($Images){$crop.Save((Join-Path $Images "$name.png"),[Drawing.Imaging.ImageFormat]::Png)}
 $ink=@(for($y=0;$y -lt $crop.Height;$y++){
    $left=0
    while($left -lt $crop.Width -and $crop.GetPixel($left,$y).R -gt 135){$left++}
    if($left -lt $crop.Width){$left}
 })
 $expected=[math]::Round(($btn.ActualHeight-4)*$scale)
 if($ink.Count -ne $expected -or [math]::Abs($ink[0]-$ink[-1]) -gt 3){throw "$name clipped on screen $($ink.Count) of $expected"}
 "PASS $name native silhouette"
 $crop.Dispose();$bmp.Dispose()
}
function Pause-AndResume {
 $before=ReviewCount
 $word=(Part StudyHeroWord).Text
 $progress=(Part StudyProgressText).Text
 $stage=Step-Name
 Push ExitStudySession
 Wait-Render 320
 if(!(Part PausedLesson).IsVisible){throw 'missing bookmark'}
 if($stage -eq 'Spell'){
   Picture paused
   Push NavHome
   Wait-Render 300
   Push OpenStudy
   Wait-Render 300
 }
 Push ResumeLesson
 Wait-Render 550
 if($before -ne (ReviewCount) -or $word -ne (Part StudyHeroWord).Text -or $progress -ne (Part StudyProgressText).Text -or $stage -ne (Step-Name)){throw "resume changed $stage"}
 "PASS resume $stage"
}
function Simulate([string]$source,[string]$meaning){
 $r=[Activator]::CreateInstance($app.GetType('Pisces.Reading'))
 $r.Selection=$source
 $r.Before=''
 $r.After=''
 $r.Result=$app.GetType('Pisces.Translation').GetMethod('Single').Invoke($null,@($r,'en-zh',$meaning,''))
 $row=$app.GetType('Pisces.RecentTranslation').GetMethod('Text',$s).Invoke($null,@('工作台翻译',$r,$r.Result,$null))
 $ty=$app.GetType('Pisces.RecentStore')
 $ty.GetMethod('Save',$f).Invoke($ty.GetField('Local',$s).GetValue($null),@($row))
 (Part HomeSource).Text=$source
 $t.GetField('workbenchReading',$f).SetValue($w,$r)
 $t.GetMethod('UpdateWorkbench',$f).Invoke($w,$null)
}
function Check-Visible($name,$parent){
 $part=Part $name
 $hostPanel=Part $parent
 $p=$part.TranslatePoint([Windows.Point]::new(0,0),$hostPanel)
 if(!$part.IsVisible -or $part.ActualHeight -le 0 -or $p.Y -lt -1 -or $p.Y+$part.ActualHeight -gt $hostPanel.ActualHeight+1 -or $p.X -lt -1 -or $p.X+$part.ActualWidth -gt $hostPanel.ActualWidth+1){
    throw "$name clipped in $parent at $p"
 }
}
function Check-RecallLayout {
 # A layout clip on the stack can cut off the dial and prompt even when
 # their transformed bounds are entirely inside the scroll viewport.
 $card=Part StudyCardRoot
 $clip=[Windows.Media.VisualTreeHelper]::GetClip($card)
 if($clip){throw "Unexpected recall card clip $($clip.Bounds) in $($w.WindowState) at $($w.ActualWidth)x$($w.ActualHeight)"}
 Check-Visible StudyHeroWord StudyCardScroll
 Check-Visible StudyFlashHeader StudyCardScroll
 Check-Visible StudyContextFrame StudyCardScroll
 $hero=Part StudyHeroWord
 if($hero.FontFamily.Source -notmatch 'HarmonyOS Sans' -or $hero.FontWeight -ne [Windows.FontWeights]::Bold){throw 'Study heading lost its display face'}
 $px=[Windows.Media.VisualTreeHelper]::GetDpi($hero).DpiScaleY*(Part Workspace).LayoutTransform.Value.M22
 foreach($part in 'StudyFlashHeader','StudyContextFrame'){
   $y=(Part $part).RenderTransform.Value.OffsetY*$px
   if([Math]::Abs($y-[Math]::Round($y)) -gt .001){throw "Fractional resting frame on $part at $px"}
 }
 if($RhineTheme -and !(Read-Field studyScope).IsVisible){throw 'Missing recall dial'}
}
function Test-LargeLayout {
 # Logical sizes. 2560 x 1440 at 150% is a 3840 x 2160 desktop.
 $w.Width=2560;$w.Height=1440
 Wait-Render 550
 if($w.ActualWidth -lt 2559 -or $w.ActualHeight -lt 1439){throw 'LargeLayout requires a desktop supporting a 2560 x 1440 DIP window'}
 Check-Visible HomeTranslate HomeScroll
 if((Part HomeScroll).ScrollableHeight -gt 1){throw 'unnecessary workbench scroll'}
 Picture desk
 Push OpenStudy
 Wait-Render 770
 foreach($size in @(@(2560,1440),@(1920,1080),@(852,630),@(1910,630),@(1280,800),@(2560,1440))){
   $w.Width=$size[0];$w.Height=$size[1]
   Wait-Render 760
   $scroll=Part StudyDashScroll
   $body=Part StudyDashBody
   $zoom=(Part Workspace).LayoutTransform.Value.M11
   if([Windows.Media.TextOptions]::GetTextFormattingMode((Part StudyQueueText)) -ne 'Ideal'){throw "wrong text metrics after resize to $size"}
   $records=(Part StudyDetailsFrame).IsVisible
   "dashboard $size scale=$zoom width=$($body.ActualWidth) scroll=$($scroll.ScrollableHeight) records=$records"
   Picture "dash-$($size[0])"
   Check-Visible StartStudyCards StudyDashScroll
   if($size[0] -eq 2560){
     if(!$records -or $body.ActualWidth -lt .82*$scroll.ActualWidth -or $zoom -lt 1.4){throw '4K dashboard too small'}
     if($scroll.ScrollableHeight -gt 1){throw 'unnecessary dashboard scroll'}
     Check-Visible StudyMemoryCard StudyDashScroll
     Check-Visible StudyForecastCard StudyDashScroll
     if([Windows.Controls.Grid]::GetColumn((Part StudyMemoryCard)) -ne 1){throw 'charts not paired'}
   }
   if($size[1] -eq 630 -and ($zoom -ne 1 -or $records)){throw 'short window must retain standard sizing'}
 }
 Push StartStudyCards
 Wait-Render 750
 Check-RecallLayout
 $wordSize=(Part StudyHeroWord).FontSize
 if($RhineTheme -and ($wordSize -lt 55 -or (Part StudyCardRoot).ActualWidth -lt 750)){throw 'small recall card'}
 Picture recall
 # Maximizing adds native frame insets and changes the workspace zoom.
 # A normal 2560 x 1440 window alone misses the 150% rounding regression.
 $opacity=$w.Opacity
 try {
   $w.Opacity=0.01
   $w.WindowState='Maximized'
   Wait-Render 700
   if($w.WindowState -ne 'Maximized'){throw 'window did not maximize'}
   Check-RecallLayout
   Picture recall-maximized
 } finally {
   $w.WindowState='Normal'
   Wait-Render 550
   $w.Opacity=$opacity
 }
 Check-RecallLayout
 Push StudyRevealBtn
 Wait-Render 680
 Check-Visible StudyRateGood StudyCardFooter
 if((Part StudyHeroWord).FontSize -ne $wordSize){throw 'headword resized on reveal'}
 Picture answer
 Push ExitStudySession
 Wait-Render 690
 foreach($size in @(@(1920,1080),@(2560,1392),@(2560,1440))){
   $w.Width=$size[0];$w.Height=$size[1];Wait-Render 590
   Check-Visible ResumeLesson StudyDashScroll
   Check-Visible StudyMemoryCard StudyDashScroll
   if((Part StudyDashScroll).ScrollableHeight -gt 1){throw "paused dashboard overflow at $size"}
 }
 Picture paused
 Push PracticeToggle
 Wait-Render 610
 Picture options
 Push PracticeDone
 Wait-Render 290
 Push StartStudyQuiz
 Wait-Render 700
 $options=Part StudyQuizOptions
 $options.Children[3].Content.Children[1].Text='自然状态的，未加工的；生的；未经分析的，原始的；生疏无知的，未经训练的'
 Wait-Render 130
 Check-Visible StudyQuizOptions StudyCardScroll
 if((Part StudyCardScroll).ScrollableHeight -gt 1){throw 'wrapped quiz options overflow'}
 Picture quiz
 Push ExitStudySession
 Wait-Render 550
 Push StartStudySpell
 Wait-Render 630
 Check-Visible StudySpellInput StudyCardScroll
 Picture spell
 Push ExitStudySession
 Wait-Render 630
 if(!(Part StudyDetailsFrame).IsVisible){throw 'records unavailable with paused session'}
 Push StudyDetailsToggle
 Wait-Render 350
 $w.Width=1900;$w.Height=1040;Wait-Render 200
 $w.Width=2560;$w.Height=1440;Wait-Render 300
 if((Part StudyDetailsFrame).IsVisible){throw 'resizing discarded manual collapse'}
 Push StudyDetailsToggle
 Wait-Render 550
 Check-Visible StudyMemoryCard StudyDashScroll
 Push OpenVocabBook
 Wait-Render 650
 Check-Visible VocabViewport StudyVocab
 Picture vocab
 Push BackFromVocab
 Wait-Render 430
 foreach($tab in 'OpenRecent','OpenUsage','Config'){
   Push $tab
   Wait-Render 720
   switch($tab){
     OpenRecent {Check-Visible RecentOverview RecentPanel}
     OpenUsage {Check-Visible TrendHost UsageOverview}
     Config {Check-Visible SettingsFooter SettingsPanel}
   }
   Picture $tab
 }
 (Part TabAppearance).IsChecked=$true
 Wait-Render 320
 (Part RhineTheme).IsChecked=!$RhineTheme
 Wait-Render 440
 Check-Visible SettingsFooter SettingsPanel
 Push Cancel
 Wait-Render 420
 if([bool](Read-Field rhineShell) -ne [bool]$RhineTheme){throw 'theme not restored'}
 if((Part Workspace).LayoutTransform.Value.M11 -ne $zoom){throw 'incorrect scale after preview rollback'}
 'PASS responsive desktop, disclosure, recall, reveal, quiz, spelling and resume'
}

function Test-QuizLayout {
 $w.Width=852;$w.Height=630
 Push OpenStudy
 Wait-Render 450
 Push StartStudyQuiz
 Wait-Render 550
 $scroll=Part StudyCardScroll
 $options=Part StudyQuizOptions
 $word=Part StudyHeroWord
 if($options.Children.Count -ne 4){throw 'expected four quiz choices'}
 $options.Children[(Read-Field quizCorrectIndex)].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Render 650
 if((Part PracticeNext).IsVisible){Push PracticeNext}else{Push StudyRateGood}
 Wait-Render 520
 $word.Text='incentive'
 (Part StudyContextText).Text='The company offered a cash bonus as an incentive to boost productivity.'
 $long=$options.Children[3].Content.Children[1]
 $long.Text='自然状态的，未加工的；生的；未经分析的，原始的；生疏无知的，未经训练的'
 foreach($size in @(@(852,630),@(675,552),@(1024,768))){
   $w.Width=$size[0];$w.Height=$size[1]
   Wait-Render 350
   Picture "quiz-$($size[0])"
   $top=$word.TranslatePoint([Windows.Point]::new(0,0),$scroll).Y
   $bottom=$scroll.ActualHeight-$options.TranslatePoint([Windows.Point]::new(0,$options.ActualHeight),$scroll).Y
   "quiz $size top=$top bottom=$bottom scroll=$($scroll.ScrollableHeight)"
   Check-Visible StudyQuizOptions StudyCardScroll
   Check-Visible StudyHeroWord StudyCardScroll
   if($top -gt $bottom+12 -or $scroll.ScrollableHeight -gt 1){throw 'quiz space distribution'}
 }
 $long.Text='需要换行且必须可以完整滚动阅读的释义。'*38
 Wait-Render
 if($options.Children[0].ActualHeight -ge $options.Children[3].ActualHeight){throw 'long choice stretched unrelated row'}
 $scroll.ScrollToEnd()
 Wait-Render
 $end=$long.TranslatePoint([Windows.Point]::new(0,$long.ActualHeight),$scroll).Y
 if($scroll.ScrollableHeight -le 0 -or $end -gt $scroll.ActualHeight+1){throw 'last line unreachable'}
 'PASS quiz layout and long choice scrolling'
}
function Enter-Query($query){
 $search=Part RecentSearch
 [void]$search.Focus()
 $search.Text=$query
 $key=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,[Windows.PresentationSource]::FromVisual($search),0,[Windows.Input.Key]::Enter)
 $key.RoutedEvent=[Windows.Input.Keyboard]::KeyDownEvent
 $search.RaiseEvent($key)
 if(!$key.Handled){throw 'Enter ignored'}
}
function Test-WorkspaceFlow{
 $w.Width=410;$w.Height=355
 Wait-Render 380
 $line='When the wind died down, we stepped outside.'
 Simulate $line '风渐渐停了，我们走到屋外。'
 Wait-Render
 Picture output
 Check-Visible HomeTranslate HomeScroll
 if(!(Part HomeOutput).IsVisible -or (Part HomeSource).IsVisible -or !(Part ShowTranslation).IsChecked){throw 'compact result'}
 (Part ShowOriginal).IsChecked=$true
 Wait-Render
 Push HomeClear
 if((Part ShowTranslation).IsEnabled -or (Part HomeSource).Text){throw 'stale translation'}
 [void](Part HomeSource).Undo()
 Wait-Render
 if((Part HomeSource).Text -ne $line -or !(Part ShowTranslation).IsEnabled){throw 'undo failed'}
 $w.Width=840;$w.Height=620
 Wait-Render 320
 Simulate 'A quiet path led us down to the river.' '一条幽静的小径把我们引到河边。'
 Wait-Render 410
 Picture translated
 Check-Visible HomeSource HomeScroll
 Check-Visible HomeOutput HomeScroll
 'PASS compact translation, clear, undo, two panes'
 Push OpenRecent
 Wait-Render 320
 Enter-Query wind
 if(Read-Field recentChoice){throw 'opened previous list during debounce'}
 Wait-Render 500
 if((Read-Field recentChoice).Preview -notlike '*wind*'){throw 'Enter lost during debounce'}
 Push BackFromRecent
 Wait-Render
 Enter-Query quiet
 (Part RecentSearch).Text='wind'
 Wait-Render 450
 if(Read-Field recentChoice){throw 'stale query opened'}
 Enter-Query ''
 Wait-Render 400
 if((Read-Field recentChoice).Preview -notlike '*quiet*'){throw 'wrong first unfiltered row'}
 Push BackFromRecent
 Wait-Render
 Enter-Query quiet
 [void](Part RecentSearchClear).Focus()
 Wait-Render 420
 if(Read-Field recentChoice){throw 'delayed open on focus loss'}
 Enter-Query wind
 Push NavHome
 Wait-Render 420
 if((Read-Field recentChoice) -or (Read-Field historySearch) -or (Part RecentSearch).Text){throw 'stale open after leaving'}
 'PASS history Enter, query changes, clear and navigation'
 $w.Width=410;$w.Height=355
 Wait-Render
 Push Config
 Wait-Render
 $first=(Part TabModels).TranslatePoint([Windows.Point]::new(0,0),$w.Content)
 $last=(Part TabAbout).TranslatePoint([Windows.Point]::new(0,0),$w.Content)
 if(!(Part TabAbout).IsVisible -or [math]::Abs($first.Y-$last.Y) -gt 2){throw 'settings tabs wrapped'}
 Push OpenStudy
 Wait-Render
 Push StartStudyQuiz
 Wait-Render 450
 Picture quizSmall
 if((Part StudyQuizOptions).Children.Count -ne 4){throw 'missing choice'}
 Check-Visible StudyQuizOptions StudyCardScroll
 $size=(Part StudyHeroWord).FontSize
 $index=((Read-Field quizCorrectIndex)+1)%4
 (Part StudyQuizOptions).Children[$index].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Render 850
 Picture quizAnswerSmall
 if($size -ne (Part StudyHeroWord).FontSize){throw 'quiz changed type size'}
 Check-Visible StudyMeaningList StudyCardScroll
 $result=(Part StudyMeaningList).Children[0]
 $feedback=[Windows.Documents.TextRange]::new($result.ContentStart,$result.ContentEnd).Text
 if($feedback -notlike '*×*✓*' -or (Part StudyMeaningList).Children.Count -ne 1){throw "missing or repeated feedback: $feedback"}
 'PASS stable quiz word size and visible correction'
 Push ExitStudySession
 Wait-Render
 Push StartStudyCards
 Wait-Render 350
 Push StudyRevealBtn
 Wait-Render 450
 Picture answerSmall
 Push ExitStudySession
 Wait-Render
 Push DismissLesson
 Wait-Render
 if((Part PausedLesson).IsVisible -or (ReviewCount)){throw 'dismiss altered progress'}
 'PASS small settings, four choices, discard lesson'
}
function Check-Specimen($scope,[bool]$expected){
 $frames=$scope.GetType().GetProperty('FlowFrames',$f)
 $start=$frames.GetValue($scope,$null)
 Wait-Render 245
 $flow=$scope.GetType().GetProperty('IsFlowing',$f).GetValue($scope,$null)
 $delta=$frames.GetValue($scope,$null)-$start
 if($flow -ne $expected -or ($delta -gt 0) -ne $expected){throw "specimen expected=$expected active=$flow frames=$delta"}
}
function Read-MotionField($item,$key){$item.GetType().GetField($key,$f).GetValue($item)}
function Test-RailMotion([bool]$on){
 $fibres=Read-Field railFibres
 if($fibres.GetType().GetProperty('Running',$f).GetValue($fibres,$null) -ne $on){throw 'unexpected plaque clock'}
 $film=Read-Field railGlass
 if($film.Count -ne 5){throw 'glass depth'}
 foreach($sheet in $film){
   if((Read-MotionField $sheet Animated) -ne $on){throw 'glass clock'}
 }
}
function Assert-PracticeEdges($list){
 $right=$null
 foreach($item in $list.Items){
   $x=$item.TranslatePoint([Windows.Point]::new(0,0),$list).X
   if($null -ne $right -and [Math]::Abs($x-$right) -gt .01){throw "gap or overlap in $($list.Name) at $x, expected $right"}
   $right=$x+$item.ActualWidth
 }
}
function Assert-PracticeInk($list){
 # Read a scanline above all lettering. A single white pixel in the travelling plate is a failure.
 $dpi=[Windows.Media.VisualTreeHelper]::GetDpi($list).DpiScaleX
 $width=[int]($list.ActualWidth*$dpi)
 $box=Part PracticeSettingsBox
 $offset=$list.TranslatePoint([Windows.Point]::new(0,0),$box)
 $left=[int]($offset.X*$dpi)
 $y=[int]($offset.Y*$dpi)+4
 $image=[Windows.Media.Imaging.RenderTargetBitmap]::new($left+$width,$y+1,96*$dpi,96*$dpi,[Windows.Media.PixelFormats]::Pbgra32)
 $image.Render($box)
 $pixels=[byte[]]::new($width*4)
 $image.CopyPixels([Windows.Int32Rect]::new($left,$y,$width,1),$pixels,$pixels.Length,0)
 $ink=for($x=0;$x -lt $width;$x++){
   if($pixels[$x*4+3] -gt 245 -and $pixels[$x*4+1] -lt 80){$x}
 }
 if([math]::Abs($ink.Count-$width/4) -gt 3 -or $ink[-1]-$ink[0]+1 -ne $ink.Count){throw "practice selection has a seam or changed width ($($ink.Count) pixels across $width)"}
}
function Wait-PracticeFrame($rows){
 # A low-priority wall clock timer may run after the entire transition.
 # Interrupt on a rendered intermediate frame, keeping a timeout for stalled clocks.
 $gate=[Windows.Threading.DispatcherFrame]::new()
 $timeout=[Windows.Threading.DispatcherTimer]::new()
 $timeout.Interval=[TimeSpan]::FromMilliseconds(700)
 $timeout.add_Tick({$gate.Continue=$false})
 $render=[EventHandler]{if($rows.Opacity -ge .25){$gate.Continue=$false}}
 [Windows.Media.CompositionTarget]::add_Rendering($render)
 try{
   $timeout.Start()
   [Windows.Threading.Dispatcher]::PushFrame($gate)
 }finally{
   $timeout.Stop()
   [Windows.Media.CompositionTarget]::remove_Rendering($render)
 }
}
function Test-PracticeSwitch([bool]$motion){
 $mode=Part PracticeMode
 $frame=Part PracticeCustomFrame
 $box=Part PracticeSettingsBox
 $cue=Part PracticeCueSlot
 $zero=[Windows.Point]::new(0,0)
 $mode.SelectedIndex=2
 Wait-Render 350
 $top=$mode.TranslatePoint($zero,$box).Y
 $bottom=$box.ActualHeight-$cue.TranslatePoint($zero,$box).Y
 $start=$box.ActualHeight
 $mode.SelectedIndex=3
 if($motion){Wait-PracticeFrame $frame}else{Wait-Render 80}
 if($motion){
   if($frame.Opacity -le 0 -or $frame.Opacity -ge 1 -or $box.ActualHeight -le $start){throw "custom rows did not open progressively (opacity=$($frame.Opacity) heights=$start/$($box.ActualHeight))"}
   if((Part PracticeQuizSlot).OpacityMask -or (Part PracticeSpellSlot).OpacityMask){throw 'independent row scan during selection'}
   if([Math]::Abs($box.ActualHeight-$cue.TranslatePoint($zero,$box).Y-$bottom) -gt 1){throw 'cue detached from panel edge'}
   Assert-PracticeInk $mode
 }
 foreach($name in 'PracticeMode','PracticeGroup','PracticeQuiz','PracticeSpell','PracticeCue'){Assert-PracticeEdges (Part $name)}
 $height=$box.ActualHeight
 $mode.SelectedIndex=2
 $box.UpdateLayout()
 if($motion -and [Math]::Abs($box.ActualHeight-$height) -gt 2){throw 'mid-flight reversal jumped'}
 Wait-Render 65
 if($motion){Assert-PracticeInk $mode}
 foreach($index in 0,3,2,0,1){$mode.SelectedIndex=$index;Wait-Render 42}
 Wait-Render 360
 if($frame.IsVisible -or $frame.HasAnimatedProperties -or !$cue.IsVisible -or
    [Math]::Abs($box.ActualHeight-$start) -gt 1 -or $mode.TranslatePoint($zero,$box).Y -ne $top){throw 'stale mode or geometry after interrupts'}
 Assert-PracticeInk $mode
 'PASS continuous practice plate, shared row motion and rapid reversal'
}
function Test-RhineSections([bool]$motion){
 $position=(Part StudyOverview).TranslatePoint([Windows.Point]::new(0,0),$w.Content)
 if($motion){
    $film=Read-Field railGlass
    $before=@($film|ForEach-Object {(Read-MotionField $_ Drift).Y})
    Wait-Render 350
    $after=@($film|ForEach-Object {(Read-MotionField $_ Drift).Y})
    if(($after -join ',') -eq ($before -join ',') -or ($after|Sort-Object -Unique).Count -lt 4){throw 'film layers locked'}
 }
 Push StudyDetailsToggle
 Wait-Render 90
 if($motion -and (Read-Field sectionScans).Count -lt 4){throw 'missing record sections'}
 Wait-Render 680
 $newPosition=(Part StudyOverview).TranslatePoint([Windows.Point]::new(0,0),$w.Content)
 if([Math]::Abs($newPosition.X-$position.X) -gt 1){throw 'focus moved with scrollbar'}
 Push StudyDetailsToggle
 Wait-Render 340
 Push PracticeToggle
 Wait-Render 95
 if($motion -and ((Read-Field sectionScans).Count -lt 2)){throw 'practice plate not exposed'}
 Wait-Render 440
 Test-PracticeSwitch $motion
 (Part PracticeMode).SelectedIndex=3
 Wait-Render 60
 (Part PracticeMode).SelectedIndex=1
 Push PracticeDone
 Wait-Render 710
 if((Read-Field sectionScans).Count -ne 0 -or (Part PracticeLayer).IsVisible){throw 'disclosure leaked'}
 'PASS independent glass, section refresh, chart alignment and interrupted practice options'
}
function Check-Folio {
 $desk=Read-Field rhineBench
 $frame=$desk.FindName('Folio')
 $tab=$desk.FindName('FolioTab')
 $card=$desk.FindName('FolioCard')
 if(!$tab.IsVisible -or !$card.IsVisible){throw 'missing lexicon label'}
 $zero=[Windows.Point]::new(0,0)
 $top=$tab.TranslatePoint($zero,$frame).Y
 $edge=$card.TranslatePoint($zero,$frame).Y
 if($top -lt -.2 -or $edge -lt 8 -or $top+$tab.ActualHeight -le $edge -or $frame.OpacityMask -or $tab.OpacityMask){
   throw "label clipped or detached at $top (card edge $edge)"
 }
}
function Check-Probe($scope){
 $tissue=Read-MotionField $scope tissue
 $project=$tissue.GetType().GetMethod('PointAt',$f)
 $leave=$tissue.GetType().GetMethod('LeavePointer',$f)
 $project.Invoke($tissue,@([Windows.Point]::new(167,167)))
 Wait-Render 290
 $probe=Read-MotionField $tissue pointer
 $weight=$probe.GetType().GetProperty('Weight',$f)
 if($weight.GetValue($probe,$null) -lt .7){throw 'probe did not settle on specimen'}
 $project.Invoke($tissue,@([Windows.Point]::new(225,138)))
 Wait-Render 250
 if([Math]::Abs($probe.GetType().GetProperty('X',$f).GetValue($probe,$null)-225) -gt 4){throw 'pointer did not follow motion'}
 $leave.Invoke($tissue,$null)
 Wait-Render 702
 if($weight.GetValue($probe,$null) -gt .06){throw 'probe left a ghost'}
 # Check the release curve independently of dispatcher load and monitor refresh.
 $kind=$probe.GetType()
 $aim=$kind.GetMethod('Aim',$f);$step=$kind.GetMethod('Step',$f)
 foreach($hz in 30,60,120){
   $sample=[Activator]::CreateInstance($kind)
   $aim.Invoke($sample,@([Windows.Point]::new(167,167),167.0))
   foreach($i in 1..$hz){$step.Invoke($sample,@(1.0/$hz))}
   $aim.Invoke($sample,@([Windows.Point]::new(225,167),167.0))
   for($i=1;$i -le $hz;$i++){
     $step.Invoke($sample,@(1.0/$hz))
     if($i*10 -eq 3*$hz -and (Read-MotionField $sample dx) -lt .35){throw 'fibre tension snapped back on stop'}
   }
   if([Math]::Abs((Read-MotionField $sample dx)) -gt .05){throw 'fibre tension did not settle'}
   $kind.GetMethod('Leave',$f).Invoke($sample,$null)
   $last=1.0
   for($i=1;$i -le $hz;$i++){
     $step.Invoke($sample,@(1.0/$hz))
     $now=$weight.GetValue($sample,$null)
     if($now -gt $last -or $last-$now -gt .12){throw "abrupt release at $hz Hz frame $i"}
     if($i*10 -eq $hz -and ($now -lt .72 -or $now -gt .86)){throw "wrong return speed $now"}
     $last=$now
   }
   if($last -gt .005){throw 'probe did not fade'}
 }
 'PASS pointer response, follow and fade'
}
function Test-UiAudio {
 # Capture the same cues as Program.Main, without sending samples to speakers.
 $sound=$app.GetType('Pisces.UiSound',$true)
 $device=$app.GetType('Pisces.UiAudioPlayer',$true)
 $samples=$device.GetMethod('Load',$s)
 $ids=@($app.GetManifestResourceNames()|Where-Object {$_ -like 'Pisces.UIAudio.*.wav'}|ForEach-Object {($_ -split '\.')[2]})
 if($ids.Count -lt 36){throw 'UI audio pack incomplete'}
 foreach($id in $ids){
   $pcm=$samples.Invoke($null,@($id))
   if(!$pcm -or $pcm.Length%2 -or $pcm.Length -lt 4800 -or $pcm[0] -ne 0 -or $pcm[-1] -ne 0 -or [Array]::IndexOf($pcm,[int16]32767) -ge 0){throw "invalid $id"}
 }
 $script:cues=[Collections.Generic.List[string]]::new()
 $script:volumes=[Collections.Generic.List[double]]::new()
 $tap=[Action[string,double]]{param($cue,$volume)
   $script:cues.Add($cue)
   $script:volumes.Add($volume)
 }
 $sound.GetMethod('Start',$s).Invoke($null,@($tap))
 function Expect([string]$what){
   $actual=$script:cues -join ' '
   if($actual -notmatch ('^'+$what+'$')){throw "expected <$what>, heard <$actual>"}
   foreach($id in $script:cues){if($id -notin $ids){throw "missing sample $id"}}
   $script:cues.Clear()
 }
 function Touch($target){
   $args=[Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice,0,'Left')
   $args.RoutedEvent=[Windows.UIElement]::PreviewMouseUpEvent
   $target.RaiseEvent($args)
 }
 $w.WindowStartupLocation='Manual';$w.Left=-3500;$w.Top=25
 $w.Width=906;$w.Height=670;$w.ShowInTaskbar=$false;$w.ShowActivated=$false
 $pref=Read-Field preferences
 $pref.RhineTheme=$true;$pref.UiSounds=$true;$pref.UiSoundVolume=40
 $t.GetMethod('RequestOpen',$f).Invoke($w,@($false)); Wait-Render 545
 if(Read-Field boot){
   Expect 'boot'
   $t.GetMethod('CloseBoot',$f).Invoke($w,$null)
 }else{Expect ''}
 Wait-Render 100
 (Part HomeSource).Text='No clicks on typing.'
 Wait-Render 180
 Expect ''
 Push HomeClear
 Wait-Render 130
 Expect 'clear'
 if($script:volumes[-1] -ne .4){throw 'default level'}
 $at=$app.GetType('Pisces.AboutWindow')
 $about=$at.GetConstructors($f)[0].Invoke(@($w,$w.Content.Resources))
 $about.WindowStartupLocation='Manual';$about.Left=-3200;$about.Top=40;$about.ShowActivated=$false
 $about.Show();Wait-Render 410;Expect ''
 $license=$at.GetField('terms',$f).GetValue($about)
 Touch $license
 $at.GetMethod('SelectPage',$f).Invoke($about,@($true))
 Wait-Render 350;Expect 'tab[123]'
 $at.GetMethod('SelectPage',$f).Invoke($about,@($false));Wait-Render 350;Expect ''
 $actions=$about.Content.Children[0].Child.Children[0].Children
 $idx=0
 foreach($name in 'MinimizeDesktop','MaximizeDesktop','HideDesktop'){
   if($actions[$idx].ContentTemplate -ne (Part $name).ContentTemplate){throw "different caption $name"}
   $idx++
 }
 $actions[2].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Render 120;Expect 'close'
 if($about.IsVisible){throw 'about close failed'}
 foreach($mode in 'escape','theme'){
   $about=$at.GetConstructors($f)[0].Invoke(@($w,$w.Content.Resources))
   $about.WindowStartupLocation='Manual';$about.Left=-3200;$about.Top=40;$about.ShowActivated=$false
   $about.Show();Wait-Render 160;Expect ''
   if($mode -eq 'theme'){
     $at.GetMethod('CloseForThemeChange',$f).Invoke($about,$null)
     Expect ''
   }else{
     $e=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,[Windows.PresentationSource]::FromVisual($about),0,'Escape')
     $e.RoutedEvent=[Windows.UIElement]::PreviewKeyDownEvent
     $about.RaiseEvent($e)
     Expect 'close'
   }
   if($about.IsVisible){throw "about still visible after $mode"}
 }
 'PASS shared caption icons and single close sound on click/Escape, silent theme change'
 $config=$sound.GetMethod('Configure',$s)
 $preview=$sound.GetMethod('Preview',$s)
   $level=$sound.GetMethod('PreviewLevel',$s)
 $config.Invoke($null,@($false,100));$preview.Invoke($null,$null)
 $config.Invoke($null,@($true,0));$preview.Invoke($null,$null);Expect ''
 $config.Invoke($null,@($true,26))
 $muted=$sound.GetMethod('Quiet',$s)
 $a=$muted.Invoke($null,$null);$b=$muted.Invoke($null,$null)
 $preview.Invoke($null,$null)
 $a.Dispose();$a.Dispose();$preview.Invoke($null,$null);Expect ''
 $b.Dispose()
 for($i=0;$i -lt 8;$i++){$preview.Invoke($null,$null)}
 if($script:cues.Count -ne 8 -or $script:volumes[-1] -ne .26){throw 'preview gain or count'}
   Expect 'nav1 reveal1 turn1 send result right wrong finish'
   $config.Invoke($null,@($true,38))
   $level.Invoke($null,$null)
   if($script:volumes[-1] -ne .38){throw 'preview level not applied'}
   $preview.Invoke($null,$null)
   Expect 'finish nav1'
   $choose=$sound.GetMethod('Take',$s)
   foreach($group in 'nav','turn','tab','tap','reveal'){
     $prev=''
     foreach($attempt in 1..24){
       $pick=$choose.Invoke($null,@($group))
       if($pick -eq $prev -or $pick -notin $ids){throw "invalid take for $group"}
       $prev=$pick
     }
   }
 $config.Invoke($null,@($true,40))
 'PASS PCM assets, cold start, typing, user vs automatic tabs, mute, nested speech/recording, takes'
 Wait-Render 190
 Touch (Part OpenStudy);Push OpenStudy;Wait-Render 610;Expect 'nav[123]'
   $homePeer=[Windows.Automation.Peers.ButtonAutomationPeer]::new((Part NavHome))
   $homePeer.GetPattern([Windows.Automation.Peers.PatternInterface]::Invoke).Invoke()
   Wait-Render 420;Expect 'nav[123]'
   $homePeer.GetPattern([Windows.Automation.Peers.PatternInterface]::Invoke).Invoke()
   Wait-Render 320;Expect ''
   $t.GetMethod('OpenStudy',$f).Invoke($w,$null)
   Wait-Render 480;Expect ''
 Push StartStudyCards;Wait-Render 560;Expect 'start'
 Push StudyRevealBtn;Wait-Render 570;Expect 'reveal[123]'
 Push StudyRateGood;Wait-Render 540;Expect 'turn[123]'
 Push StudyUndoBtn;Wait-Render 570;Expect 'back'
 Push ExitStudySession;Wait-Render 450;Expect 'close'
 Push ResumeLesson;Wait-Render 540;Expect ''
 $sound.GetMethod('Shutdown',$s).Invoke($null,$null)
 'PASS study entry, reveal, answer, undo and silent resume'
}
function Test-Launch([string]$mode){
 $pref=Read-Field preferences
 $pref.RhineTheme=$mode -ne 'classic'
 $pref.ReduceDesktopMotion=$mode -eq 'reduced'
 $w.WindowStartupLocation='Manual';$w.Left=-3400;$w.Top=10
 $w.ShowInTaskbar=$false;$w.ShowActivated=$false
 $launch=$t.GetMethod('RequestOpen',$f)
 if($mode -in 'background','recent'){
   $null=[Windows.Interop.WindowInteropHelper]::new($w).EnsureHandle()
   $t.GetMethod('EnsureWorkspace',$f).Invoke($w,$null)
   Wait-Render 150
   if($w.IsVisible -or (Read-Field boot)){throw 'silent startup began presentation'}
   $command=$app.GetType('Pisces.Resident+Command')
   $action=if($mode -eq 'recent'){'Recent'}else{'Open'}
   $t.GetMethod('TrayCommand',$f).Invoke($w,@([Enum]::Parse($command,$action)))
 }else{$launch.Invoke($w,@(($mode -eq 'settings')))}
 $layer=Read-Field boot
 $buttons=(Part HideDesktop).Parent
 $z=[Windows.Controls.Panel]::GetZIndex($buttons)
 $motion=[Windows.SystemParameters]::ClientAreaAnimation -and ![Windows.SystemParameters]::HighContrast
 if($motion -and $mode -notin 'classic','reduced','settings'){
   if(!$layer -or $z -le [Windows.Controls.Panel]::GetZIndex($layer)){throw 'missing boot or hidden window controls'}
   $time=$layer.GetType().GetField('TimeProperty',$s).GetValue($null)
   Wait-Render 410
   if($layer.GetValue($time) -le 0){throw 'clock stopped'}
   switch($mode){
     {$_ -in 'background','recent'} {
       $launch.Invoke($w,@($false))
       if((Read-Field boot) -ne $layer){throw 'duplicate activation interrupted intro'}
       Wait-Render 2850
       if($mode -eq 'recent' -and !(Part RecentPanel).IsVisible){throw 'startup lost tray destination'}
     }
     'skip' {
       $e=[Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice,0,'Left')
       $e.RoutedEvent=[Windows.UIElement]::PreviewMouseDownEvent
       $layer.RaiseEvent($e)
       if(!$e.Handled){throw 'click escaped into desktop'}
     }
     'key' {
       $e=[Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,[Windows.PresentationSource]::FromVisual($w),0,'Escape')
       $e.RoutedEvent=[Windows.UIElement]::PreviewKeyDownEvent
       $w.RaiseEvent($e)
       if(!$e.Handled){throw 'Escape was not consumed'}
     }
     'minimize' {$w.WindowState='Minimized';Wait-Render 180;$w.WindowState='Normal'}
     'tray' {$w.Close();Wait-Render 210}
     'handoff' {
       # Sample fixed frames so host frame rate cannot hide input leaks.
       $layer.BeginAnimation($time,$null)
       $left=[Windows.Point]::new($layer.ActualWidth*.1,$layer.ActualHeight*.5)
       $right=[Windows.Point]::new($layer.ActualWidth*.9,$layer.ActualHeight*.5)
       foreach($ms in 1890,2020,2335,2640){
         $layer.SetValue($time,[double]$ms)
         Wait-Render 85
         $lhs=($layer.InputHitTest($left) -eq $layer)
         $rhs=($layer.InputHitTest($right) -eq $layer)
         if($lhs -ne ($ms -lt 2335) -or $rhs -ne ($ms -lt 2640)){
           throw "startup hit target differs from exposure at $ms ms ($lhs, $rhs)"
         }
       }
       $t.GetMethod('CloseBoot',$f).Invoke($w,$null)
     }
     'play' {
       $w.Width=410;$w.Height=355;Wait-Render 150
       $w.Width=1190;$w.Height=730;Wait-Render 200
       $limit=[Diagnostics.Stopwatch]::StartNew()
       $seen=$false
       while((Read-Field boot) -and $limit.Elapsed.TotalSeconds -lt 4){
         if($layer.GetValue($time) -gt 1740){$seen=$true}
         Wait-Render 31
       }
       if(!$seen){throw 'did not reach handoff'}
       Push Config
       (Part TabAppearance).IsChecked=$true
       Wait-Render 500
       Push ReplayBoot
       Wait-Render 230
       if(!(Read-Field boot)){throw 'missing replay'}
       Wait-Render 2740
       if((Read-Field boot) -or !(Part TabAppearance).IsChecked -or !(Part SettingsPanel).IsVisible){throw 'replay lost settings'}
       Push NavHome
       Wait-Render 360
     }
   }
   Wait-Render 165
   if($layer.Parent -or $layer.HasAnimatedProperties){throw 'startup plate still attached'}
 }elseif($layer){throw "boot inappropriate in $mode"}
 if((Read-Field boot) -or [Windows.Controls.Panel]::GetZIndex($buttons) -ne 0){throw 'startup cleanup failed'}
 if($mode -notin 'settings','tray'){$w.Close();Wait-Render 115}
 if($mode -ne 'settings'){
   $launch.Invoke($w,@($false));Wait-Render 195
   if((Read-Field boot) -or !(Part HomeSource).IsVisible){throw 'replayed or missing desk on restore'}
 }elseif(!(Part SettingsPanel).IsVisible){throw 'missing settings'}
 "PASS launch $mode"
}
function Test-RhineFlow {
 $pref=Read-Field preferences
 if(!(Read-Field rhineShell) -or !(Read-Field studyInstrument) -or !(Read-Field rhineBench)){throw 'startup theme'}
 Check-Folio
 $editor=Part HomeSource
 $line='Light passes through the translucent membrane.'
 $answer='光线穿过半透明的薄膜。'
 Simulate $line $answer
 $editor.Select($line.IndexOf('translucent'),11)
 Wait-Render 660
 if((Read-Field rhineBench).FindName('Word').Text -ne 'translucent'){throw 'missing definition'}
 $scope=Read-Field rhineScope
 $motion=$t.GetProperty('WorkspaceMotion',$s).GetValue($null,$null)
 $layoutWatch=[Diagnostics.Stopwatch]::StartNew()
 foreach($size in @(@(410,355),@(715,410),@(850,630),@(1200,765),@(1600,1000))){
   $w.Width=$size[0];$w.Height=$size[1]
   Wait-Render 275
   Check-Folio
   if($size[0] -eq 410){Check-Specimen $scope $false}
   Check-Visible HomeTranslate HomeScroll
   if(!(Part HomeScroll).IsArrangeValid -or (Part HomeScroll).ViewportHeight -le 0){throw "unstable layout $size"}
   if($size[0] -ge 850){
     Check-Visible HomeSource HomeScroll
     Check-Visible HomeOutput HomeScroll
   }
   if($size[0] -eq 1600){Picture RhineDesk}
 }
 if($layoutWatch.Elapsed.TotalSeconds -gt 12){throw 'repeated layout on resize'}
 'PASS themed startup, local lookup and five sizes'
 # Sample after the longest entry or translation effect has settled.
 Wait-Render 3200
 Check-Specimen $scope $motion
 Test-RailMotion $motion
 $honey=Read-MotionField $scope lattice
 if($honey.GetType().GetProperty('Flowing',$f).GetValue($honey,$null) -ne $motion){throw 'honeycomb idle'}
 $layers=Read-MotionField $honey plates
 if($motion){
   Check-Probe $scope
   $first=@($layers | ForEach-Object { $_.Opacity })
   Wait-Render 418
   $changes=0
   for($k=0;$k -lt $layers.Length;$k++){
     if([Math]::Abs($layers[$k].Opacity-$first[$k]) -gt .012){$changes++}
   }
   if($changes -lt 4){throw 'honeycomb breathing stalled'}
 }
 $w.WindowState='Minimized'
 Wait-Render 175
 if($layers|Where-Object HasAnimatedProperties){throw 'honeycomb still running while minimized'}
 Check-Specimen $scope $false
 Test-RailMotion $false
 $w.WindowState='Normal'
 Wait-Render 245
 Check-Specimen $scope $motion
 'PASS specimen idle, minimize and restore'
 $w.Width=852;$w.Height=630
 Wait-Render 305
 for($i=0;$i -lt 3;$i++){
   Push Config
   (Part TabAppearance).IsChecked=$true
   Wait-Render 165
   if(!$i){Check-Specimen $scope $false}
   if(!(Part RhineTheme).IsChecked){throw 'theme preference lost'}
   (Part RhineTheme).IsChecked=$false
   Wait-Render 180
   if((Read-Field rhineShell) -or (Read-Field rhineBench) -or (Read-Field studyInstrument)){throw 'theme not detached'}
   if((Read-Field rhineRestore).Count -ne 0){throw 'stale resources'}
   Push Cancel
   Wait-Render 300
   Push NavHome
   Wait-Render 225
   if(!(Read-Field rhineShell) -or $editor -ne (Part HomeSource) -or $editor.Text -ne $line -or (Part HomeOutput).Text -ne $answer){throw 'theme rollback lost editors'}
 }
 Check-Specimen $scope $false
 Check-Specimen (Read-Field rhineScope) $motion
 'PASS reversible settings preview, cancel and editor state'
 $plate=Read-Field railPlate
 $filaments=Read-Field railFibres
 $glare=(Read-Field rhineShell).FindName('RailGlint')
 $marker=(Read-Field rhineShell).FindName('RailMarker')
 foreach($name in 'OpenRecent','OpenStudy','OpenUsage','NavHome','OpenStudy'){
   Push $name
   Wait-Render 86
   if((Read-Field railPlate) -ne $plate -or (Read-Field railFibres) -ne $filaments -or
      !$plate.IsVisible -or $plate.Opacity -ne 1 -or $plate.IsHitTestVisible){throw 'navigation plate replaced, dimmed or blocking input'}
   if($motion -and ($glare.RenderTransform -ne $plate.RenderTransform -or
       [Math]::Abs($marker.RenderTransform.Y-$plate.RenderTransform.Y) -gt 1)){
      throw 'marker or glint drifted away during interrupted navigation'
   }
 }
 if($motion){
   $scans=Read-Field sectionScans
   $phases=foreach($key in 'StartStudyQuiz','StartStudySpell','StartStudyReviewAll'){
      $component=Part $key
      if(!$component.OpacityMask -or !$scans.ContainsKey($component)){throw "navigation missed $key"}
      $scans[$component]
   }
   $effects=@($phases|ForEach-Object {Read-MotionField $_ mode})
   $delays=@($phases|ForEach-Object {Read-MotionField $_ delayMs}|Sort-Object -Unique)
   if($delays.Count -ne 3 -or $effects -notcontains 'matrix'){throw 'unstaggered practice cards'}
   $heading=(Read-Field rhineShell).FindName('PageTitle')
   if(!$scans.ContainsKey($heading) -or (Read-MotionField $scans[$heading] mode) -ne 'cipher'){throw 'previous title mask survived rapid switch'}
 }
 Wait-Render 740
 Test-RailMotion $motion
 if([Math]::Abs($plate.RenderTransform.Y) -gt .1 -or
   [Math]::Abs([Windows.Controls.Canvas]::GetTop($plate)-[Windows.Controls.Canvas]::GetTop((Part OpenStudy))) -gt 1){
   throw 'plate did not settle on final destination'
 }
 foreach($tab in (Read-Field rhineTabs)){
   $active=[int]((Read-MotionField $tab Button).Name -eq 'OpenStudy')
   if((Read-MotionField $tab Lettering).Opacity -ne $active -or (Read-MotionField $tab Row).Opacity -ne (1-$active)){
     throw 'stale navigation lettering or row opacity'
   }
 }
 'PASS continuous navigation plate, marker and final lettering'
 Test-RhineSections $motion
 if((Read-Field navCurrent) -ne 'OpenStudy' -or (Read-Field rhineShell).FindName('RailGlint').Opacity -ne 0){throw 'stale navigation effect'}
 Picture RhinePlan
 Push StartStudyCards
 Wait-Render 690
 if((Read-Field rhineNight).Opacity -ne 1 -or (Part StudyCardScroll).ViewportHeight -le 0){throw 'night card not ready'}
 Test-RailMotion $false
 if($motion -and !(Read-MotionField (Read-Field studyRings) playing)){throw 'night dial stopped'}
 Picture RhineCard
 Push StudyRevealBtn
 Wait-Render 440
 Picture RhineAnswer
 Push ExitStudySession
 Wait-Render 485
 if((Read-Field rhineNight).Opacity -ne 0 -or !(Part DesktopHeader).IsVisible){throw 'dark theme stuck'}
 $pref.ReduceDesktopMotion=$true
 $t.GetMethod('ApplyDesktopAppearance',$f).Invoke($w,$null)
 Push NavHome
 Wait-Render 75
 if((Read-Field rhineShell).FindName('RailBeam').Opacity -gt 0 -or (Part Home).Opacity -ne 1){throw 'reduce motion ignored'}
 Check-Specimen (Read-Field rhineScope) $false
 Test-RailMotion $false
 if((Read-Field sectionScans).Count){throw 'disabled section effects'}
 'PASS rapid navigation, dark session, reveal, restore, reduced motion'
}
try{
 if($UiAudio){Test-UiAudio;return}
 if($LaunchCase){Test-Launch $LaunchCase;return}
 $pref=Read-Field preferences
 if(!$pref.RhineTheme){throw 'new installations should use Rhine'}
 $decode=$pref.GetType().GetMethod('Decode')
 foreach($legacy in '{}','{"RhineTheme":false}','{"RhineTheme":true}'){
   $old=$decode.Invoke($null,@(("Pisces/settings/2`n"+$legacy)))
   if(!$old.RhineTheme){throw 'upgrade did not enable Rhine'}
 }
 foreach($choice in $false,$true){
   $pref.RhineTheme=$choice
   $roundtrip=$decode.Invoke($null,@($pref.Encode()))
   if($roundtrip.RhineTheme -ne $choice){throw 'saved theme preference lost'}
 }
 $pref.RhineTheme=($RhineTheme -or $RhineFlow)
 if($LargeLayout){$w.WindowStartupLocation="Manual";$w.Left=-5500;$w.Top=0;$w.ShowActivated=$false;$w.ShowInTaskbar=$false;$pref.UiSounds=$false}
 'PASS new install, old settings, preview migration and saved appearance'
 Show-Desktop
 if(Read-Field boot){$t.GetMethod('CloseBoot',$f).Invoke($w,$null)}
 if($LargeLayout){Test-LargeLayout;return}
 if($QuizLayout){Test-QuizLayout;return}
 if($RhineFlow){Test-RhineFlow;return}
 if($WorkspaceFlow){Test-WorkspaceFlow;return}
 if($NativeEdges){Capture HomeTranslate}
 Push OpenStudy
 Wait-Render
 if($NativeEdges){Capture StartStudyCards;return}
 Picture home
 $homeTop=(Part StartStudyCards).TranslatePoint([Windows.Point]::new(0,0),$w.Content).Y
 Push PracticeToggle
 Wait-Render
 Picture options
 if((Part StartStudyCards).TranslatePoint([Windows.Point]::new(0,0),$w.Content).Y -ne $homeTop){throw 'settings moved dashboard'}
 if((Part PracticeMode).SelectedIndex -ne 1){throw 'Default should be standard'}
 Push PracticeDone
 Wait-Render
 Push StartStudyCards
 Wait-Render 350
 if((Part ExitStudySession).TranslatePoint([Windows.Point]::new(0,0),(Part StudyPanel)).Y -lt 0){throw 'clipped'}
 Picture recall
 $seen=@{}
 $trace=@()
 for($i=0;$i -lt 30 -and (Part StudySession).IsVisible;$i++){
  $stage=Step-Name
  $trace+=$stage
  $seen[$stage]++
  $word=(Part StudyHeroWord).Text
  "step $stage $word"
  switch($stage){
   Learn {
     Push StudyRevealBtn
     Wait-Render 280
     if($seen[$stage] -eq 1){Pause-AndResume;Push StudyRateAgain}
     elseif($seen[$stage] -eq 2){Push StudyRateHard}
     else{Push StudyRateGood}
   }
   Recall {Push StudyRevealBtn;Wait-Render 300;Push PracticeNext}
   Meaning {
     $index=Read-Field quizCorrectIndex
     $button=(Part StudyQuizOptions).Children[$index]
     $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
     Wait-Render 550
     if($seen.Meaning -eq 1){
       Pause-AndResume
       if(!(Read-Field answerRight) -or $index -ne (Read-Field quizCorrectIndex)){throw 'quiz changed'}
     }
     Push PracticeNext
   }
   default {
     if((Part StudyContextText).Text -match $word){throw 'Answer exposed'}
     if($seen.Spell -eq 1){Picture spelling}
     $promptBefore=(Part StudySpellPrompt).TranslatePoint([Windows.Point]::new(0,0),$w.Content).Y
     $answer=Part StudySpellInput
     $answer.Text=$word
     if($stage -eq 'Spell' -and $seen[$stage] -eq 1){$answer.Text=$word.Remove(1,1)}
     if($stage -eq 'Spell' -and $seen[$stage] -eq 2){
       $answer.Text=''; Push StudySpellHintBtn
       Pause-AndResume
       if($answer.Text -ne $word.Substring(0,1) -or $answer.CaretIndex -ne 1 -or !(Read-Field usedHint)){throw 'lost hint or draft'}
       $answer.Text=$word
     }
     Push StudySpellCheckBtn
     Wait-Render 310
     if($seen.Spell -eq 1){
       Pause-AndResume
       if(!(Part StudySpellFeedback).IsVisible -or (Read-Field answerRight)){throw 'lost correction'}
       Picture error
       $promptAfter=(Part StudySpellPrompt).TranslatePoint([Windows.Point]::new(0,0),$w.Content).Y
       if([math]::Abs($promptBefore-$promptAfter) -gt 1){throw "Spelling prompt jumped $promptBefore -> $promptAfter"}
     }
     Push PracticeNext
   }
  }
  Wait-Render 330
 }
 Picture summary
 if(!(Part StudySummary).IsVisible -or (ReviewCount) -ne 6){throw "wrong review count $(ReviewCount)"}
 if($seen.Learn -ne 6 -or $seen.Recall -ne 1 -or $seen.Meaning -ne 2 -or $seen.Spell -ne 4 -or $seen.Retry -ne 2){throw "unexpected route $trace"}
 if((Part SummaryAccuracy).Text -ne '50%'){throw 'hint counted as independent'}
 'PASS standard flow and no duplicate reviews'
 $t.GetField('reduceDesktopMotion',$s).SetValue($null,$true)
 Push SummaryBack
 Wait-Render 100
 Push PracticeToggle
 (Part PracticeMode).SelectedIndex=3
 (Part PracticeGroup).SelectedIndex=1
 (Part PracticeQuiz).SelectedIndex=0
 (Part PracticeSpell).SelectedIndex=2
 (Part PracticeCue).SelectedIndex=1
 Wait-Render 120
 Picture custom
 $width=$w.Width
 $height=$w.Height
 $w.Width=410
 $w.Height=355
 Wait-Render 350
 Picture slim
 if((Part PracticeCue).ActualWidth -lt 174 -or (Part PracticeScroll).ScrollableHeight -gt 1){throw 'narrow settings clipped'}
 $w.Width=$width
 $w.Height=$height
 Wait-Render 280
 $click=[Windows.Input.MouseButtonEventArgs]::new([Windows.Input.Mouse]::PrimaryDevice,0,[Windows.Input.MouseButton]::Left)
 $click.RoutedEvent=[Windows.UIElement]::PreviewMouseLeftButtonDownEvent
 (Part PracticeLayer).RaiseEvent($click)
 Wait-Render 150
 if((Part PracticeLayer).IsVisible -or !(Part StudyDashScroll).IsHitTestVisible){throw 'outside click failed'}
 (Part StudyActivePlanTitle).Text='四级 (CET-4) + 六级 (CET-6) · 进阶练习'
 (Part StudyActivePlanProgress).Visibility='Visible'
 (Part StudyActivePlanProgress).Text='104 / 3920'
 Wait-Render 100
 Picture plan
 'PASS narrow settings, stable dashboard'
 $saved=$v.GetMethod('PracticeSettings',$f).Invoke($v.GetConstructors($f)[0].Invoke(@($root)),$null)
 if($saved.Mode -ne 3 -or $saved.Group -ne 10 -or $saved.Choices -ne 0 -or $saved.Spelling -ne 2 -or $saved.Cue -ne 1){throw 'custom settings did not persist'}
 'PASS custom options persist'
 $null=$v.GetMethod('AddManual',$f).Invoke($store,@('native','本地的','', ''))
 Push StartStudyCards
 Wait-Render 100
 function Answer-Good {Push StudyRevealBtn;Wait-Render 70;Push StudyRateGood;Wait-Render 90}
 function Answer-Spell($word){(Part StudySpellInput).Text=$word;Push StudySpellCheckBtn;Wait-Render 70;Push PracticeNext;Wait-Render 100}
 Answer-Good
 if((Step-Name) -ne 'Spell'){throw "expected spell, got $(Step-Name) $((Part StudyHeroWord).Text)"}
 Push StudyUndoBtn
 Wait-Render 80
 if((Step-Name) -ne 'Learn' -or (ReviewCount) -ne 6){throw 'undo grading failed'}
 Answer-Good
 Answer-Spell 'x'
 if((Step-Name) -ne 'Retry'){throw 'retry missing'}
 Push StudyUndoBtn
 Wait-Render 100
 if((Step-Name) -ne 'Spell' -or (ReviewCount) -ne 7 -or $v.GetMethod('WeakKeys',$f).Invoke($store,@(2)).Length -ne 0){throw 'undo spell failed'}
 'PASS undo across phases'
 Answer-Spell 'x'
 Answer-Spell 'x'
 Push PracticeRetry
 Wait-Render 100
 Answer-Spell 'x'
 Answer-Spell 'x'
 Push SummaryBack
 Wait-Render 100
 if($v.GetMethod('WeakKeys',$f).Invoke($v.GetConstructors($f)[0].Invoke(@($root)),@(2)).Length -ne 1){throw 'miss did not persist'}
 Push ReviewWriting
 Wait-Render 100
 Answer-Spell (Part StudyHeroWord).Text
 Push SummaryContinue
 Wait-Render 100
 if((Step-Name) -ne 'Spell' -or (Part StudyHeroWord).Text -ne 'native' -or (Part StudyTrainingName).Text -ne '看义拼写'){throw 'repeating changed the exercise'}
 Answer-Spell 'native'
 'PASS repeating retains cue and words'
 Push SummaryBack
 Wait-Render 100
 if((Part ReviewWriting).IsVisible -or (ReviewCount) -ne 7){throw 'weak word not cleared or repeated reviews'}
 'PASS persist, restart and clear weak word'
 Push PracticeToggle
 (Part PracticeMode).SelectedIndex=2
 (Part PracticeCue).SelectedIndex=2
 Wait-Render 80
 Push PracticeDone
 $null=$v.GetMethod('AddManual',$f).Invoke($store,@('flow','流动','', 'Rivers flow downhill.'))
 Push StartStudyCards
 Wait-Render 100
 Answer-Good
 if((Step-Name) -ne 'Meaning'){throw 'deep mode skipped easy word'}
 $bad=((Read-Field quizCorrectIndex)+1)%2
 (Part StudyQuizOptions).Children[$bad].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
 Wait-Render 520
 Push PracticeNext
 Wait-Render 110
 if((Step-Name) -ne 'Spell' -or (Part StudyContextFrame).IsVisible -or (Part StudySpellPrompt).Text -match '流动|flow'){throw 'listening leaked answer'}
 Answer-Spell 'flaw'
 Answer-Spell 'flaw'
 Push SummaryBack
 Wait-Render 100
 if((Part ReviewWriting).IsVisible -or $v.GetMethod('WeakKeys',$f).Invoke($store,@(1)).Length -ne 1){throw 'weak skill mixup'}
 Push ReviewListening
 Wait-Render 100
 Answer-Spell 'FLOW'
 Push SummaryBack
 Wait-Render 100
 if((Part ReviewListening).IsVisible -or (ReviewCount) -ne 8 -or $v.GetMethod('WeakKeys',$f).Invoke($store,@(1)).Length -ne 1){throw 'listening affected recognition'}
 'PASS deep, audio, independent weak skills'
 Push PracticeToggle
 (Part PracticeMode).SelectedIndex=0
 Wait-Render 80
 Push PracticeDone
 $null=$v.GetMethod('AddManual',$f).Invoke($store,@('glass','玻璃','', ''))
 Push StartStudyCards
 Wait-Render 100
 Push StudyRevealBtn
 Wait-Render 100
 Push StudyRateAgain
 Wait-Render 100
 if((Step-Name) -ne 'Recall'){throw 'missing recall in light mode'}
 Push StudyRevealBtn
 Wait-Render 100
 Push PracticeNext
 Wait-Render 100
 if(!(Part StudySummary).IsVisible -or (ReviewCount) -ne 9){throw 'light mode should skip further drills'}
 'PASS light recall only'
 $diff=$app.GetType('Pisces.SpellingDiff')
 foreach($row in @(@('atach','attach','Missing'),@('lettter','letter','Extra'),@('freind','friend','Swapped'),@('mop','map','Replaced'))){
    $result=$diff.GetConstructors($f)[0].Invoke(@($row[0],$row[1]))
    if($diff.GetField($row[2],$f).GetValue($result) -ne 1){throw "incorrect diff $row"}
    "PASS $($row[2])"
 }
}finally{
 $t.GetField('quitting',$f).SetValue($w,$true)
 $w.Close()
 Wait-Render 80
 foreach($name in 'RecentStore','UsageHistory'){
   $path=Join-Path $root $name
   if([IO.Directory]::Exists($path)){[IO.Directory]::Delete($path,$true)}
 }
 foreach($file in [IO.Directory]::GetFiles($root,'*.json')){[IO.File]::Delete($file)}
 if([IO.Directory]::GetFileSystemEntries($root).Length -eq 0){[IO.Directory]::Delete($root)}
}
