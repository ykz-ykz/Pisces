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
foreach($dim in @(@(410,355),@(650,465),@(838,592),@(1280,800))){
    $w,$h=$dim
    (Get-Part Sidebar).Width=if($w -lt 715){66}else{164}
    foreach($child in (Get-Part Workspace).Children){$child.Visibility='Collapsed'}
    (Get-Part ReadingArea).Visibility='Visible'
    (Get-Part Home).Visibility='Visible'
    Measure-View $w $h
    $type.GetMethod('FitWorkbenchPair',$flags).Invoke($hostView,$null)
    Measure-View $w $h
    $y=(Get-Position HomeTranslate).Y
    $box=Get-Part HomeSource
    $box.Text='Long original text '*500
    (Get-Part HomeOutput).Text='result '*500
    (Get-Part HomeClear).Visibility='Visible'
    Measure-View $w $h
    if($y -ne (Get-Position HomeTranslate).Y -or $box.ActualWidth -lt 100){throw "Unstable translation layout at $w"}
    $box.SelectAll()
    $box.SelectedText=''
    if(!$box.Undo() -or !$box.Text.Length){throw 'Undo failed'}
    $box.Text=''
    (Get-Part HomeOutput).Text=''
    (Get-Part HomeClear).Visibility='Collapsed'
    (Get-Part ReadingArea).Visibility='Collapsed'
    (Get-Part SettingsPanel).Visibility='Visible'
    Measure-View $w $h
    $rail=Get-Part SectionRail
    foreach($tab in $rail.Children[0].Children){
        $at=$tab.TranslatePoint([Windows.Point]::new(0,0),$rail)
        if($tab.ActualWidth -lt 30 -or $at.X+$tab.ActualWidth -gt $rail.ActualWidth+1 -or $at.Y+$tab.ActualHeight -gt $rail.ActualHeight+1){throw "Clipped tab at $w"}
    }
    "PASS workspace $w x $h"
}
