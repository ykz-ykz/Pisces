# Pisces · 莱茵生命界面音效

## 试听

- 直接打开 Pisces-Soundboard.html，点击任一卡片即可播放。Esc 停止，可调音量或下载单条 WAV，离线可用。
- Pisces-AB.wav 是 14 秒的实录对比。前 7 秒旧版，后 7 秒新版。两段都为 −26.5 LUFS。动作依次为开机、主栏目、页签、展开释义、翻卡、发送、收到译文、进入学习。
- Pisces-Audio.mp4 是约 28 秒的主窗口录屏。使用隔离词库和本地译文样例，按程序实际播放时间录制。最后八次点击依次试听栏目、释义、翻卡、发送、回复、答对、订正、归档。
- 设置 → 外观 → 主窗口 → 界面音效可开关和调节。默认音量为 40%。点「试听」换一种声音，拖动音量后松手重听当前声音。单词发音和跟读录音期间界面音效暂停。

## 声音与动作

36 条音效均为程序合成，无人声、现成音乐或参考片原声采样。主栏目用带齿滑轨，页签用更小的触点，翻卡用纸张弯折和纤维摩擦。发送有两簇短脉冲，收到回复时落在较低的两次轻触。栏目、页签、轻按、展开和翻卡各有三个版本，相邻两次不重复。

开机声长 2.63 秒，按动画起点计时。每 400 毫秒为一拍，显影和触点根据矢量动画的实际时刻细调。

| 时间 | 动画 | 声音 |
| --- | --- | --- |
| 0.04–0.36 秒 | 校准环、字符揭示 | 14 个微小的棘齿触点从左移到右 |
| 0.65–0.77 秒 | 两片镜片就位 | 左右两个独立快门 |
| 0.82–1.09 秒 | 向中心对焦 | 较轻的气流渐近，合拢前短暂停顿 |
| 1.15 秒 | 双鱼合拢 | 低频扣合与缓慢消退的腔体共鸣 |
| 1.37–1.62 秒 | 字标显影 | PISCES 六个字母各一个压印 |
| 1.96–2.63 秒 | 工作台展开 | 空气掠过玻璃，留出下一个操作的空间 |

## 素材与生成

Masters 是 36 条 48 kHz 双声道 PCM24 母带，InterfaceAudio 为同名 PCM16 程序资源。Pisces-Sounds.wav 为 21.85 秒的全库连播。index.csv 记录对应事件、时长、峰值、均方根电平和连播起点。

在独立的输出目录内运行下列命令。仓库内脚本在 tools/sound-design，音效包内脚本在 source。使用 Python 3.10 以上版本及 NumPy。本次生成环境为 Python 3.13 和 NumPy 2.5.5。

```powershell
python -m pip install numpy
python "脚本目录/render.py"
python "脚本目录/catalog.py"
```

## 回录与响度检查

录屏在 Windows 上以自动化操作驱动实际 WPF 窗口，只用 WASAPI 进程回录采集该测试进程的音频。按系统时钟对齐首帧，没有根据事件表重新铺声音。device.wav 保存 40% 档的原始回录，preview-events.csv 记录操作时间、样本名、实测声音相对操作的偏移、与素材的归一化相关性和播放中途偏移变化。最后一项应接近零，与开头的响应延迟分开看。

录屏预览只整体提高约 12.3 dB 便于试听。本次导出采用以下 FFmpeg 命令。Desktop.mp4 表示未混音窗口录屏，包内仅存成片。全库连播为 −30.5 LUFS、−6.5 dBTP，成片为 −25.7 LUFS、−2.2 dBTP。

```powershell
ffmpeg -i device.wav -af "loudnorm=I=-26:TP=-1.8:LRA=20:print_format=json" -f null -
ffmpeg -i Desktop.mp4 -i device.wav -map 0:v -map 1:a -c:v copy -af "loudnorm=I=-26:TP=-1.8:LRA=20:measured_I=-38.31:measured_TP=-14.46:measured_LRA=11.10:measured_thresh=-48.89:offset=2.70:linear=true:print_format=summary" -ar 48000 -c:a aac -b:a 256k -shortest -movflags +faststart Pisces-Audio.mp4
ffmpeg -i Pisces-Sounds.wav -af ebur128=peak=true -f null -
ffmpeg -i Pisces-Audio.mp4 -vn -af ebur128=peak=true -f null -
```
