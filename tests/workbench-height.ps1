param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'),[double]$Scale=0)
# Windows PowerShell STA. Use the packaged XAML and WPF text views without
# loading credentials, history, the resident app, any models or the clipboard.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing,System.Windows.Forms
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $ProductPath).Path))
$view=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,$null)
$t=$app.GetType('Pisces.LensWindow',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$owner=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($t)
[Windows.Window].GetConstructor([Type[]]@()).Invoke($owner,$null)
function Set-Field($name,$value){$t.GetField($name,$flags).SetValue($owner,$value)}
function Invoke-Desk($name){
    try{$t.GetMethod($name,$flags).Invoke($owner,$null)}
    catch{throw "$name failed. $($_.Exception.GetBaseException())"}
}
function Get-Part($name){$view.FindName($name)}
function Get-Desk($name){$bench.FindName($name)}
foreach($name in 'rhineRestore','requests','speech','preferences','rhineReferences','rhineReturnSlots','deskCues','sectionScans','rhineRandom'){
    $field=$t.GetField($name,$flags)
    $field.SetValue($owner,[Activator]::CreateInstance($field.FieldType))
}
Set-Field view $view
Set-Field quitting $true
Set-Field rhineStyles ([Windows.Markup.XamlReader]::Load($app.GetManifestResourceStream('Pisces.RhineControls.xaml')))
$prefs=$t.GetField('preferences',$flags).GetValue($owner)
$prefs.ReduceDesktopMotion=$true
$t.GetProperty('RhineActive',$flags).SetValue($owner,$true)
Invoke-Desk WireWorkbench
Invoke-Desk SetRhineResources
Invoke-Desk ApplyRhineWorkbench
if($Scale -gt 0){[Windows.Media.VisualTreeHelper]::SetRootDpi($view,[Windows.DpiScale]::new($Scale,$Scale))}
$bench=$t.GetField('rhineBench',$flags).GetValue($owner)
$desk=Get-Part Home
$source=Get-Part HomeSource
$desk.Visibility='Visible'
function Measure-Desk {
    $desk.Measure($size)
    $desk.Arrange([Windows.Rect]::new($size))
    $desk.UpdateLayout()
}
function Get-Box($item){
    # At fractional DPI, long text can render a pixel beyond its clipped grid.
    # Compare the visible viewport, including its exact origin and both edges.
    $box=[Windows.Rect]::new($item.RenderSize)
    $clip=[Windows.Media.VisualTreeHelper]::GetClip($item)
    if($clip){$box.Intersect($clip.Bounds)}
    [Windows.Rect]::new($item.TranslatePoint($box.Location,$desk),$box.Size)
}
function Test-Layout($state){
    Measure-Desk
    foreach($key in @($initial.Keys)){
        $item=if($key -eq 'HomeTranslate'){Get-Part $key}elseif($key -eq 'Editor'){
            if((Get-Desk Source).Visibility -eq 'Visible'){Get-Desk Source}else{Get-Desk Output}
        }else{Get-Desk $key}
        $actual=Get-Box $item
        if($null -eq $initial[$key]){$initial[$key]=$actual}
        elseif($actual -ne $initial[$key]){
            throw "$size $state $key changed from $($initial[$key]) to $actual"
        }
    }
}
# Reproduce the usable home viewport of an 852 x 630 window. Keep the full
# history and real key labels so the second (usage) row participates in layout.
$scroll=Get-Part HomeScroll
$rows=Get-Part HomeRecentRows
$choice=$app.GetType('Pisces.RecentChoice')
$recent=[array]::CreateInstance($choice,3)
foreach($i in 0..2){
    $recent.SetValue($choice.GetConstructors($flags)[0].Invoke(@("$i",'2026-12-15 16:07:24',"Translation $i",'English',$null)),$i)
}
(Get-Part SnipHint).Text='Ctrl+Alt+S'
(Get-Part SelectHint).Text='Ctrl+Alt+L'
$t.GetMethod('ShowDeskHistory',$flags).Invoke($owner,@($rows,$recent))
foreach($enabled in $true,$false){
    $prefs.ShowTokenUsage=$enabled
    Invoke-Desk UpdateWorkbench
    $size=[Windows.Size]::new(648,600)
    Measure-Desk
    $size=[Windows.Size]::new(648,600+524-$scroll.ActualHeight)
    Measure-Desk
    Invoke-Desk FitRhineWorkbench
    Measure-Desk
    $last=Get-Box $rows.Children[2]
    if($scroll.ScrollableHeight -gt 0 -or $last.Height -le 0 -or $last.Bottom -gt $desk.ActualHeight+.5){
        throw "History overflow at scale $Scale with usage $enabled (scroll=$($scroll.ScrollableHeight), last=$last)"
    }
}
'PASS default desk with three history rows and usage on/off'
foreach($pair in @(@(312,240),@(435,310),@(425,362),@(558,460),@(559,423),@(620,460),@(742,529),@(1120,748),@(1540,955))){
    $size=[Windows.Size]::new($pair[0],$pair[1])
    foreach($tokens in $false,$true){
        $prefs.ShowTokenUsage=$tokens
        Set-Field workbenchReading $null
        Invoke-Desk UpdateWorkbench
        Measure-Desk
        Invoke-Desk FitRhineWorkbench
        $initial=@{Editor=$null;ResultBar=$null;Actions=$null;HomeTranslate=$null;QuickBar=$null;Files=$null}
        if((Get-Desk LanguageBar).Visibility -eq 'Visible'){
            foreach($name in 'LanguageBar','SourceBar','Output'){$initial[$name]=$null}
        }
        Test-Layout 'empty'
        $caret=$source.GetRectFromCharacterIndex(0)
        $hint=Get-Part HomeSourceHint
        $baseline=$caret.Y+$source.FontSize*$source.FontFamily.Baseline
        if([math]::Abs($baseline-$hint.Margin.Top-$hint.FontSize*$hint.FontFamily.Baseline) -gt 1){throw "Hint moved at $size"}
        $source.SelectedText='x'
        Test-Layout 'first letter'
        $typed=$source.GetRectFromCharacterIndex(0)
        $dpi=[Windows.Media.VisualTreeHelper]::GetDpi($source).DpiScaleY
        if($caret.Location -ne $typed.Location -or [math]::Round($caret.Height*$dpi) -ne [math]::Round($typed.Height*$dpi)){
            throw "Caret moved at $size"
        }
        $source.Text=[string][char]0x597d
        Test-Layout 'CJK'
        $source.SelectAll()
        $source.SelectedText='This is a sentence about something. '*200
        Test-Layout 'paste'
        $r=[Activator]::CreateInstance($app.GetType('Pisces.Reading'))
        $r.Selection=$source.Text.Trim()
        $r.Before=$r.After=''
        $r.Result=$app.GetType('Pisces.Translation').GetMethod('Single').Invoke($null,@($r,'en-zh',('Translated '*80),''))
        $usage=[Activator]::CreateInstance($app.GetType('Pisces.Gemini+Usage'))
        $usage.GetType().GetField('ModelId',$flags).SetValue($usage,('long-model-name-'*6))
        $r.LastUsage=$usage
        Set-Field workbenchReading $r
        Invoke-Desk UpdateWorkbench
        Test-Layout 'translated'
        if(!(Get-Part HomeOutput).Text.Length -or ((Get-Part HomeTokens).Visibility -eq 'Visible') -ne $tokens){throw "Missing result at $size"}
        $source.SelectAll()
        $source.SelectedText=''
        Test-Layout 'clear'
        if(!$source.Undo()){throw "Undo failed at $size"}
        Test-Layout 'undo'
        $source.Text=''
        Test-Layout 'delete'
    }
    "PASS workbench $size with usage off and on"
}
$source.Text='Retain this draft.'
$source.Select(7,4)
foreach($enabled in $false,$true){
    $t.GetProperty('RhineActive',$flags).SetValue($owner,$enabled)
    Invoke-Desk ApplyRhineWorkbench
    Measure-Desk
    if($source.Text -ne 'Retain this draft.' -or $source.SelectedText -ne 'this'){throw 'Lost draft or selection'}
    if(!$enabled -and $source.Parent -isnot [Windows.Controls.Grid]){throw 'Original editor was not restored'}
}
"PASS theme round trip at scale $dpi"
