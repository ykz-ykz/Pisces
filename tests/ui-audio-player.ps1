param([switch]$Hardware)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$folder=[IO.Directory]::CreateDirectory((Join-Path $root ('build\rhine-audio-engine\test-'+[Guid]::NewGuid().ToString('N'))))
$work=$folder.FullName
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source=Join-Path $root 'src\UiAudioPlayer.cs'
$checks=Join-Path $PSScriptRoot 'UiAudioPlayerChecks.cs'

# These fixtures contain only zeros. The native test never opens the user's sound bank.
function New-SilentFixture([string]$name,[int]$rate){
    $file=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $work "$name.wav")))
    try{
        $n=48000*4
        $file.Write([Text.Encoding]::ASCII.GetBytes("RIFF"))
        $file.Write([int]($n+48))
        $file.Write([Text.Encoding]::ASCII.GetBytes("WAVEfmt "))
        $file.Write([int]16)
        $file.Write([int16]1)
        $file.Write([int16]2)
        $file.Write([int]$rate)
        $file.Write([int]($rate*4))
        $file.Write([int16]4)
        $file.Write([int16]16)
        $file.Write([Text.Encoding]::ASCII.GetBytes("JUNK"))
        $file.Write([int]3)
        $file.Write([int]0)
        $file.Write([Text.Encoding]::ASCII.GetBytes("data"))
        $file.Write([int]$n)
        $file.Write([byte[]]::new($n))
    }finally{$file.Dispose()}
}
try {
    New-SilentFixture silence 48000
    New-SilentFixture wrong 44100
    $fault=Join-Path $work 'MissingDevice.cs'
    # Force a real invalid device ID in a separate test executable, without
    # muting, disconnecting, or changing the default device on the host.
    $code=[IO.File]::ReadAllText($source)
    $missing=$code.Replace('waveOutOpen(out handle,UInt32.MaxValue,','waveOutOpen(out handle,0x7FFFFFFEu,')
    if($missing -ceq $code){throw 'Check the missing-device fixture'}
    [IO.File]::WriteAllText($fault,$missing)
    foreach($mode in 'offline','mixer','hardware'){
        if($mode -eq 'hardware' -and !$Hardware){continue}
        $player=if($mode -eq 'offline'){$fault}else{$source}
        $output=Join-Path $work "$mode.exe"
        & $csc /nologo /codepage:65001 /platform:x64 "/out:$output" $player $checks "/resource:$work\silence.wav,Pisces.UIAudio.silence.wav" "/resource:$work\wrong.wav,Pisces.UIAudio.wrong.wav"
        if($LASTEXITCODE){throw "Cannot compile $mode"}
        & $output $mode
        if($LASTEXITCODE){throw "UI audio test failed in $mode"}
    }
}finally{
    foreach($file in $folder.GetFiles()){$file.Delete()}
    $folder.Delete()
}
