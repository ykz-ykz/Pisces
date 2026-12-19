param([string]$ProductPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Add-Type -AssemblyName PresentationFramework
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $ProductPath).Path))
$g=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,$null)
function Get-Part($name){$g.FindName($name)}
# Exercise layout in isolation, without initializing accounts, hotkeys or the tray.
$type=$app.GetType('Pisces.LensWindow',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$hostView=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($type)
$type.GetField('view',$flags).SetValue($hostView,$g)
function Measure-View($w,$h) {
    $size=[Windows.Size]::new($w,$h)
    $g.Measure($size)
    $g.Arrange([Windows.Rect]::new($size))
    $g.UpdateLayout()
}
function Get-Position($name){(Get-Part $name).TranslatePoint([Windows.Point]::new(0,0),$g)}
foreach($child in (Get-Part Workspace).Children){$child.Visibility='Collapsed'}
(Get-Part StudyPanel).Visibility='Visible'
$button=Get-Part GoChooseNewBook
$null=$button.ApplyTemplate()
foreach($layer in 'Wash','PressFeedback'){
    $radius=$button.Template.FindName($layer,$button).CornerRadius.TopLeft
    if($radius -ne 11){throw "New plan $layer radius $radius"}
}
'PASS short primary button corners'
foreach($name in 'TranslationMenu','HomeTranslate','Send','RecentContinue','StartStudyCards','StudyRevealBtn','PracticeNext','PracticeRetry','SummaryContinue'){
    $btn=Get-Part $name
    $null=$btn.ApplyTemplate()
    $radius=[Math]::Ceiling(($btn.MinHeight-4)/2)
    foreach($layer in 'Surface','Face','Wash','PressFeedback'){
        if($btn.Template.FindName($layer,$btn).CornerRadius -ne [Windows.CornerRadius]::new($radius)){throw "$name $layer corners"}
    }
    "PASS $name round ends"
}
(Get-Part StudyHeroWord).Text='attach'
(Get-Part StudyHeroWord).FontFamily=$app.GetType('Pisces.UiFonts').GetMethod('Heading',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,@('attach'))
(Get-Part StudyProgressText).Text='10 / 12'
(Get-Part StudyContextText).Text='The contract attaches certain obligations to the agreement.'
foreach($dim in @(@(410,355),@(650,465),@(838,592),@(1280,800))){
    $w,$h=$dim
    (Get-Part DesktopHeader).Visibility='Visible'
    (Get-Part StudyDashboard).Visibility='Visible'
    (Get-Part StudySession).Visibility='Collapsed'
    (Get-Part Sidebar).Width=if($w -lt 715){66}else{164}
    Measure-View $w $h
    $width=(Get-Part StudyOverview).ActualWidth
    $type.GetMethod('FitStudyOverview',$flags).Invoke($hostView,@($width))
    Measure-View $w $h
    if(((Get-Part StudyModes).Columns -eq 1) -ne ($width -lt 405)){throw "Practice layout $w"}
    (Get-Part Sidebar).Width=0
    (Get-Part DesktopHeader).Visibility='Collapsed'
    (Get-Part StudyDashboard).Visibility='Collapsed'
    (Get-Part StudySession).Visibility='Visible'
    (Get-Part StudyRevealArea).Visibility='Collapsed'
    foreach($label in 'Again','Hard','Good','Easy'){(Get-Part "StudyRate${label}Sub").Text='15 days'}
    (Get-Part StudyRevealBtn).Visibility='Visible'
    (Get-Part StudyRateRow).Visibility='Collapsed'
    Measure-View $w $h
    $type.GetMethod('FitStudyCard',$flags).Invoke($hostView,$null)
    Measure-View $w $h
    $word=(Get-Position StudyHeroWord).Y
    $footer=(Get-Position StudyCardFooter).Y
    if((Get-Position ExitStudySession).Y -lt (Get-Position StudyPanel).Y){throw "Return hover clipped at $w"}
    if($h -ge 592){
        $top=(Get-Position StudyCardScroll).Y
        $gap=(Get-Position StudyContextFrame).Y-$word-(Get-Part StudyFlashHeader).ActualHeight
        if($word-$top -lt ($footer-$top)*.19 -or $gap -lt 10 -or $gap -gt 40){throw "Recall grouping at $w"}
        "PASS attach recall grouping at $w"
    }
    if((Get-Position StudyProgressPill).X+(Get-Part StudyProgressPill).ActualWidth -gt (Get-Position StudyTools).X){throw "Toolbar overlap at $w"}
    (Get-Part StudyRevealArea).Visibility='Visible'
    (Get-Part StudyMeaningList).Height=450
    (Get-Part StudyRevealBtn).Visibility='Collapsed'
    (Get-Part StudyRateRow).Visibility='Visible'
    Measure-View $w $h
    if($word -ne (Get-Position StudyHeroWord).Y -or $footer -ne (Get-Position StudyCardFooter).Y){throw "Layout jump at $w"}
    if($footer+(Get-Part StudyCardFooter).ActualHeight -gt $h -or (Get-Part StudyRateGood).ActualHeight -lt 45){throw "Clipped ratings at $w"}
    "PASS layout ${w}x$h"
}
$static=[Reflection.BindingFlags]'NonPublic,Static'
$move=$type.GetMethod('MoveStudyVisual',$static)
$target=Get-Part StudyCardRoot
if($type.GetProperty('WorkspaceMotion',$static).GetValue($null,$null)){
    foreach($delay in 0,55){
        $move.Invoke($null,@($target,[double]8,[double]0,[double]0,[double]0,[double]1,175,$null,$delay))
        if($target.Opacity -ne 0 -or $target.RenderTransform.X -ne 8){throw 'Incoming card flashes before first tick'}
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $timer=[Windows.Threading.DispatcherTimer]::new()
        $timer.Interval=[TimeSpan]::FromMilliseconds(400)
        $timer.add_Tick({$timer.Stop();$frame.Continue=$false})
        $timer.Start()
        [Windows.Threading.Dispatcher]::PushFrame($frame)
        if($target.Opacity -ne 1 -or $target.RenderTransform.Value.OffsetX -ne 0){throw 'Card transition did not settle'}
        "PASS card animation start and end, delay $delay"
    }
}
$type.GetField('reduceDesktopMotion',$static).SetValue($null,$true)
$move.Invoke($null,@($target,[double]8,[double]0,[double]0,[double]0,[double]1,175,$null,55))
if($target.Opacity -ne 1 -or $target.RenderTransform.Value.OffsetX -ne 0){throw 'Reduced motion did not settle immediately'}
'PASS reduced motion'
