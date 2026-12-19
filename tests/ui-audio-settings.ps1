param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
# Windows PowerShell STA. Exercise the actual XAML and draft operations without
# constructing a resident application, connecting to an audio device or reading credentials.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing,System.Windows.Forms
$app=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $ProductPath).Path))
$prefs=$app.GetType('Pisces.Preferences',$true)
function Decode-Preferences([string]$body){
    $prefs.GetMethod('Decode').Invoke($null,@($body))
}
$clean=[Activator]::CreateInstance($prefs)
$header="Pisces/settings/2`n"
$legacy=Decode-Preferences ($header+'{"AppearanceVersion":1,"RhineTheme":false}')
if(!$clean.UiSounds -or $clean.UiSoundVolume -ne 40 -or !$legacy.UiSounds -or $legacy.UiSoundVolume -ne 40 -or $legacy.RhineTheme){
    throw 'new install or migration changed the defaults'
}
foreach($n in -45,0,41,100,105){
    $stored=Decode-Preferences ($header+'{"UiSounds":false,"UiSoundVolume":'+$n+'}')
    if($stored.UiSounds -or $stored.UiSoundVolume -ne [Math]::Max(0,[Math]::Min(100,$n))){throw "invalid volume $n"}
}
'PASS new and migrated settings, explicit mute and volume limits'

$view=$app.GetType('Pisces.LensWindow').GetMethod('ReadWorkspace',[Reflection.BindingFlags]'NonPublic,Static').Invoke($null,$null)
$t=$app.GetType('Pisces.LensWindow',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$owner=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($t)
[Windows.Window].GetConstructor([type[]]@()).Invoke($owner,$null)
$t.GetField('view',$flags).SetValue($owner,$view)
$t.GetField('preferences',$flags).SetValue($owner,$legacy)
$load=$t.GetMethod('LoadUiSoundFields',$flags)
$save=$t.GetMethod('StoreUiSoundFields',$flags)
$toggle=$view.FindName('UiSounds')
$level=$view.FindName('UiSoundVolume')
$preview=$view.FindName('PreviewUiSound')
if(!$toggle -or !$level -or !$preview -or !$level.Focusable -or !$level.IsSnapToTickEnabled){throw 'missing volume controls'}
$load.Invoke($owner,$null)
$sliderRow=$level.Parent
foreach($width in 224,580){
    $size=[Windows.Size]::new($width,38)
    $sliderRow.Measure($size)
    $sliderRow.Arrange([Windows.Rect]::new($size))
    $sliderRow.UpdateLayout()
    $track=$level.Template.FindName('PART_Track',$level)
    if(!$track -or $level.ActualWidth -lt 60 -or !$level.IsEnabled){throw "narrow track $width"}
    $previous=-1
    foreach($n in 0,40,100){
        $level.Value=$n
        $sliderRow.UpdateLayout()
        $pt=$track.Thumb.TranslatePoint([Windows.Point]::new(0,0),$level)
        if($pt.X -le $previous -or $pt.X+$track.Thumb.ActualWidth -gt $level.ActualWidth+.1){throw "thumb outside track at $n"}
        $previous=$pt.X
    }
}
$level.Value=73
$toggle.IsChecked=$false
if($level.IsEnabled){throw 'level is editable while muted'}
$draft=Decode-Preferences $legacy.Encode()
$save.Invoke($owner,@($draft))
$saved=Decode-Preferences $draft.Encode()
if($saved.UiSounds -or $saved.UiSoundVolume -ne 73 -or $saved.RhineTheme){throw 'muted preference did not survive save'}
$load.Invoke($owner,$null)
if(!$toggle.IsChecked -or !$level.IsEnabled -or $level.Value -ne 40){throw 'draft changed the saved settings'}
'PASS narrow and wide volume track, draft rollback and save round trip'

# The small off indicator must leave room for antialiasing on every edge.
$theme=[Windows.Markup.XamlReader]::Load($app.GetManifestResourceStream('Pisces.RhineControls.xaml'))
$sample=[Windows.Controls.CheckBox]::new()
$sample.Style=$theme[[Windows.Controls.CheckBox]]
$sample.Content='Sound'
$sample.SnapsToDevicePixels=$sample.UseLayoutRounding=$true
foreach($scale in 1,1.25,1.5,1.75,2){
    [Windows.Media.VisualTreeHelper]::SetRootDpi($sample,[Windows.DpiScale]::new($scale,$scale))
    $sample.Measure([Windows.Size]::new(192,48))
    $sample.Arrange([Windows.Rect]::new(0,0,192,48))
    $ring=$sample.Template.FindName('OffRing',$sample)
    $bounds=$ring.RenderedGeometry.Bounds
    if($ring.SnapsToDevicePixels -or $bounds.Left -lt 1 -or $bounds.Top -lt 1 -or
       $ring.ActualWidth-$bounds.Right -lt 1 -or $ring.ActualHeight-$bounds.Bottom -lt 1){
        throw "Clipped indicator at scale $scale"
    }
}
'PASS switch ring clearance at 100-200% DPI'
