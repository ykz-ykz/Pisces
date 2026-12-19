# HarmonyOS Sans 2.400

Pisces bundles the unmodified TrueType files from Huawei’s [HarmonyOS Sans download](https://developer.huawei.com/images/download/next/HarmonyOS-Sans.zip) under the [HarmonyOS Sans Fonts License Agreement](LICENSE). The archive is a component of Pisces. Do not distribute the fonts on their own.

The upstream ZIP used for this version has SHA-256 `ba7ddf71fc4dee33a7170869564ad76d421a2ed5c58e5aac9a573c39945ef654`. The bundled `Fonts.zip` contains the original files from the following folders, the [license notice and agreement](https://github.com/openharmony/global_system_resources/blob/master/LICENSE_Fonts), and a SHA-256 manifest for verifying the local cache.

- `HarmonyOS Sans/HarmonyOS_Sans/` supplies Semibold for English headings and Bold for study words.
- Body text, Chinese and the translation overlay use system fonts. The bundle contains no CJK fonts.

Keep the font bytes intact, including their copyright information. When upgrading, update the cache version in `src/UiFonts.cs`, the manifest and the notice in `THIRD-PARTY-NOTICES.md` together.
