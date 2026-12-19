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
$type.GetMethod('InitializeVocabViewport',$flags).Invoke($hostView,$null)
$list=(Get-Part VocabViewport).Child
foreach($child in (Get-Part Workspace).Children){$child.Visibility='Collapsed'}
(Get-Part StudyPanel).Visibility='Visible'
(Get-Part StudyDashboard).Visibility='Collapsed'
(Get-Part StudyVocab).Visibility='Visible'
$entryType=$app.GetType('Pisces.VocabEntry')
$rows=foreach($n in 1..5000){
    $item=[Activator]::CreateInstance($entryType,$true)
    $item.Word=$item.Key="word$n"
    $item.Translation="test $n"
    $item
}
$list.ItemsSource=$rows
Measure-View 838 592
$field=$list.GetType().GetField('realized',$flags)
$count=$field.GetValue($list).Count
if(!$count -or $count -gt 60){throw "Unexpected realized count $count"}
"PASS $count of 5000 rows realized"
$type.GetMethod('ToggleVocabEditor',$flags).Invoke($hostView,@('word1'))
Measure-View 838 592
$first=$list.ItemContainerGenerator.ContainerFromIndex(0).Content
$editor=$first.Child.Children[1].Child.Children[1].Children[0]
$editor.Text='unsaved'
$list.ScrollIntoView($rows[4999])
Measure-View 838 592
if(!$list.ItemContainerGenerator.ContainerFromIndex(4999)){throw 'Scroll failed'}
$list.ScrollIntoView($rows[0])
Measure-View 838 592
if($first -ne $list.ItemContainerGenerator.ContainerFromIndex(0).Content -or $editor.Text -ne 'unsaved'){throw 'Editor discarded'}
"PASS retained draft, returned to first row"
$list.ItemsSource=$null
Measure-View 838 592
if($field.GetValue($list).Count){throw 'Retained containers'}
"PASS released containers"
