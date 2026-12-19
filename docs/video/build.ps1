#Requires -Version 7.4
# 把逐帧截图和合成背景音编码为 1080p MP4。
param(
    [string]$FrameDirectory = (Join-Path $PSScriptRoot 'frames'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'out'),
    [string]$FfmpegPath,
    [ValidateRange(1, 120)][int]$Fps = 60,
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $FfmpegPath) {
    Push-Location $PSScriptRoot
    try {
        $FfmpegPath = & node -p "require('@ffmpeg-installer/ffmpeg').path"
    } finally {
        Pop-Location
    }
}

$frameCount = 36 * $Fps
$last = Join-Path $FrameDirectory ('f{0:D5}.jpg' -f ($frameCount - 1))
if (-not (Test-Path -LiteralPath $last)) { throw "尚未渲染到最后一帧 $last" }

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$video = Join-Path $OutputDirectory 'SeriTerm-intro-1080p.mp4'
$poster = Join-Path $OutputDirectory 'poster.jpg'
$music = Join-Path $OutputDirectory 'music.wav'
$preset = 'medium'
$crf = 17
$bitrate = '192k'
if ($Preview) {
    $video = Join-Path $OutputDirectory 'SeriTerm-1.3.1-preview.mp4'
    $poster = Join-Path $OutputDirectory 'preview.jpg'
    $preset = 'fast'
    $crf = 21
    $bitrate = '160k'
}

& node (Join-Path $PSScriptRoot 'music.mjs') --stdout > $music
& node (Join-Path $PSScriptRoot 'frames.mjs') $FrameDirectory $frameCount |
    & $FfmpegPath -y -hide_banner -loglevel error -f image2pipe -framerate $Fps -c:v mjpeg -i pipe:0 -i $music `
    -map 0:v -map 1:a -vf 'scale=in_range=full:out_range=tv:in_color_matrix=bt601:out_color_matrix=bt709' `
    -c:v libx264 -preset $preset -crf $crf -pix_fmt yuv420p -g (2 * $Fps) -colorspace bt709 `
    -color_primaries bt709 -color_trc bt709 -c:a aac -b:a $bitrate -movflags +faststart $video
# 从成片首帧提取网页版封面，与 GitHub 内嵌播放器保持一致。
& $FfmpegPath -y -hide_banner -loglevel error -i $video -frames:v 1 -q:v 2 $poster

Get-Item -LiteralPath $video, $poster | Select-Object Name, Length
