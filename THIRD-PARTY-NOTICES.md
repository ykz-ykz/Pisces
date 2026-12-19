# Pisces 项目致谢

## 界面字体

Pisces 的英文标题和学习卡片使用华为提供的 [HarmonyOS Sans](https://developer.huawei.com/consumer/cn/doc/design-guides/font-0000001828772001)。Copyright 2021-2025 Huawei Device Co., Ltd. All Rights Reserved. 字体适用 HarmonyOS Sans Fonts License Agreement，全文见「开源许可」。

## 界面与动效参考

「莱茵生命」主题的视觉与动效灵感来自鹰角网络《明日方舟》的莱茵生命系列宣传片。感谢原作美术与动效团队。

感谢彗心提供设计灵感。

感谢 [WPF UI](https://github.com/lepoco/wpfui) 与 [WinUI Gallery](https://github.com/microsoft/WinUI-Gallery) 提供桌面导航、控件状态与页面层级的参考。[LiveCharts2](https://github.com/Live-Charts/LiveCharts2) 的折线图示例用于对照时间轴和读数体验。

感谢 feitangyuan 的 [motion-web](https://github.com/feitangyuan/motion-web)。Pisces 的 WPF 动效参考了其中的时长、缓动、中断和减少动态效果的指导。该开发技能的文档和素材遵循其 [CC BY-NC 4.0 声明](https://github.com/feitangyuan/motion-web/blob/main/LICENSE)。

浮窗的玻璃边缘与高光参考了 Liquid Glass Design 收录的 Allan Langer 作品 [Liquid Glass Mode: On](https://liquidglassdesign.com/gallery/liquid-glass-mode-on)。

## 词典与构词数据

美式音标来自 [ipa-dict](https://github.com/open-dict-data/ipa-dict) 的 dohliam 及贡献者。该词表沿用卡内基梅隆大学与社区的 [CMUdict](https://github.com/cmusphinx/cmudict)，由 Lingliang Zhang 的 [cmudict-ipa](https://github.com/lingz/cmudict-ipa) 转写，重音标注受益于 Kyle Gorman 的 [syllabify](https://github.com/kylebgorman/syllabify)。Pisces 将词表按首字母重新打包，保留了 ipa-dict、cmudict-ipa 的 MIT 声明及 CMUdict 的原始许可。

常用词短释义与频率来自 Linwei 及贡献者的 [ECDICT](https://github.com/skywind3000/ECDICT)。Pisces 对词汇做了筛选、释义缩写和义项校订，保留上游 MIT 声明。

英语派生关系来自 Khuyagbaatar Batsuren、Gábor Bella、Fausto Giunchiglia 的 [MorphyNet](https://github.com/kbatsuren/MorphyNet/tree/378144f64df58c78db5245af19d16a511ccecf3a/eng) 及 Wiktionary 贡献者。按需下载的英语派生表及本地生成的双向索引沿用 [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/)。

历史词根资料来自 [英语维基词典](https://en.wiktionary.org/wiki/Wiktionary:Copyrights) 的各词条贡献者。Pisces 整理的 morphology.tsv 学习表含中文说明与例词，按 [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) 提供。各词条来源保存在表内。

## 英语跟读与评分

感谢橙千语提供支持。

[Pronunciada](https://github.com/moglearn/pronunciada) 提供离线音素匹配和评分。引擎代码使用 Apache-2.0，词典、校准数据与模型按各自许可提供。感谢 FLEURS、speechocean762 及相关语料贡献者。随引擎交付的数据清单和逐项归属可查阅 [Pronunciada 1.1.7 NOTICE](https://github.com/moglearn/pronunciada/blob/v1.1.7/NOTICE)。

感谢 Zhu 等作者及 AnySpeech 的 [ZIPA](https://huggingface.co/anyspeech/zipa-small-crctc-500k) 音素识别模型，并感谢 [kimitonatsu 的量化 ONNX 版本](https://huggingface.co/kimitonatsu/pronunciada)。本项目按需使用的 zipa-small-crctc-500k 权重及其量化版本采用 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)。

按需安装的英语跟读环境使用 [CPython](https://www.python.org/)、[NumPy](https://numpy.org/)、[ONNX Runtime](https://onnxruntime.ai/)、[kaldi-native-fbank](https://github.com/csukuangfj/kaldi-native-fbank)、[SoundFile](https://github.com/bastibe/python-soundfile) 与其音频库 [libsndfile](https://libsndfile.github.io/libsndfile/)。

运行环境还包含 [Protocol Buffers](https://protobuf.dev/)、[FlatBuffers](https://flatbuffers.dev/)、[CFFI](https://cffi.readthedocs.io/)、[pycparser](https://github.com/eliben/pycparser)、[packaging](https://packaging.pypa.io/) 和 [typing_extensions](https://typing-extensions.readthedocs.io/)。包版本及下载校验值列在 src/practice-win64.lock，各包原始许可随下载包保留。

## 项目实现与桌面平台

Pisces 在 Windows 的 .NET Framework 上运行，使用 WPF、Windows Forms、UI Automation、Windows OCR 与系统语音。感谢 Microsoft 及相关项目贡献者。在线翻译使用用户选择的模型服务，云朗读可选阿里云百炼。

[Html Agility Pack](https://github.com/zzzprojects/html-agility-pack/tree/v1.12.4) 用于提取剪贴板中的 HTML 正文和解析 GitHub 发布说明。程序内附 MIT 许可原文。

感谢 OpenAI 的 ChatGPT 和 Codex 在代码实现、测试和文档整理方面提供协助。
