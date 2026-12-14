param([switch]$NativeEdges,[switch]$WorkspaceFlow,[switch]$RhineTheme,[switch]$RhineFlow,[string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) "Pisces.exe"),[string]$Images)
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
 if(!$btn.IsVisible -or !$btn.IsEnabled){throw "not available $n"}
 $btn.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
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
 $running=0
 foreach($entry in (Read-Field rhineTabs)){
   $fibres=Read-MotionField $entry Fibres
   if($fibres.GetType().GetProperty('Running',$f).GetValue($fibres,$null)){$running++}
 }
 if($running -ne [int]$on){throw "unexpected plaque clocks $running"}
 $film=Read-Field railGlass
 if($film.Count -ne 5){throw 'glass depth'}
 foreach($sheet in $film){
   if((Read-MotionField $sheet Animated) -ne $on){throw 'glass clock'}
 }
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
 (Part PracticeMode).SelectedIndex=3
 Wait-Render 94
 if($motion -and (!(Part PracticeQuizSlot).OpacityMask -or !(Part PracticeSpellSlot).OpacityMask)){throw 'no practice row animation'}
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
 'PASS pointer response, follow and fade'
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
 foreach($name in 'OpenRecent','OpenStudy','OpenUsage','NavHome','OpenStudy'){Push $name; Wait-Render 86}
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
 'PASS new install, old settings, preview migration and saved appearance'
 Show-Desktop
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
