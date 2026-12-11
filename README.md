# QuickSave（Probably QuickSave）

> 《深空当铺》（Probably Stolen）Android 版手机端快速存读档模组。左上角提供半透明 `S` / `L` 触屏工具栏，10 个独立存档槽，支持保存、载入、导出与删除，不占用游戏自带的过夜存档槽。

模组作者：smilewindyy
当前版本：v1.0.0
适用游戏版本：《深空当铺》Android 移植版 (0.46 / 0.46D)
运行环境：LemonLoader / MelonLoader (Android)
开源协议：MIT License

## 功能概览

- 左上角半透明工具栏，`S` 一键保存、`L` 一键打开存档窗口；按钮避开刘海与状态栏安全区，不遮挡游戏画面。
- 10 个独立存档槽位，保存时自动写入下一个空槽，不占用游戏自带的过夜存档槽，随时读档不影响正常流程。
- 载入后完整恢复游戏数值（天数 / 金额 / 背包）、当前顾客与当日剩余顾客队列、柜台上正在售卖的货物，并修复了重复出货问题。
- 每个槽位支持「载入 / 导出 / 删除」三种操作；删除带二次确认（再点一次才生效），防止误触清档。
- 导出把该槽位的 4 个存档文件复制到公共目录 `Download/QuickSave/`，方便备份、转发给他人或换机迁移。
- 全部通过游戏原生存档接口（`PlayerStore.SaveGame` / `LoadGame`）实现，不改写游戏原生存档文件。
- 全程自绘 IMGUI 触屏按钮，不依赖额外前置框架，也不需要授予任何特殊权限。

## 安装方法

**前置准备**

- 手机已安装与游戏版本匹配的 **LemonLoader / MelonLoader（Android）**，并已成功启动过一次游戏。
- 游戏版本为 Android 移植版 `0.46 / 0.46D`。

**方式一：Release 压缩包（推荐）**

1. 从 [Releases](https://github.com/smilewindyy/probablystolen-quicksave/releases) 下载 `QuickSave-v1.0.0.zip`。
2. 解压后把 `Mods/QuickSave/` 整个目录放入游戏目录的 `files/Mods/` 下（与已有目录合并）。
3. 启动游戏，在 Mods 列表中确认作者显示 `smilewindyy`、版本显示 `1.0.0`，勾选启用即可。

**方式二：自行编译**

按「源码编译」一节构建出 `QuickSave.dll`，再与 `manifest.xml`、`README.txt` 一起放入 `files/Mods/QuickSave/`。

> 提示：本模组基于 MelonLoader 原生 Mod API 运行，无需 BepInEx 等外部前置工具。

## 使用说明

- 进入游戏后，左上角会出现半透明工具栏；点 `S` 保存当前进度，点 `L` 打开存档窗口。
- 在存档窗口中点某个槽位的「载入」即可回档；点「导出」把该槽位打包到 `Download/QuickSave/`；点「删除」需再点一次确认。
- 点窗口外侧或右上角 `X` 关闭窗口。
- 保存位置在游戏 `files/Mods/QuickSave/` 下，与游戏自身存档互不干扰。

## 载入后恢复的内容

| 内容 | 恢复方式 |
| --- | --- |
| 游戏数值（天数 / 金额 / 背包） | 走游戏原生 `SaveGame` / `LoadGame` |
| 当前顾客与当日剩余队列 | 用游戏自己的工厂重建（这些字段原生 `[ES3NonSerializable]`，不进存档） |
| 柜台上的货品 | 单独旁挂保存，解码后走原生摆放流程，并修复重复出货 |

## 存档说明

本模组只在 `files/Mods/QuickSave/` 内读写自己的存档文件，**不向游戏原生存档写入任何数据**，中途启用、停用或移除均不影响现有存档。卸载时直接删除 `files/Mods/QuickSave/` 目录即可。

## 常见问题

**按钮点不到？**
按钮在左上角，已避开刘海 / 状态栏安全区。若仍无法点击，请确认游戏允许显示悬浮窗口，并提供屏幕截图。

**载入后没有顾客 / 货品？**
请确认使用的是 `1.0.0` 或更新版本，并用 `S` 重新保存一次槽位（旧版本槽位缺少旁挂文件）。

**怎么备份存档？**
在槽位窗口点「导出」，文件会出现在 `Download/QuickSave/`。恢复时把 4 个文件放回 `files/Mods/QuickSave/` 保持同名即可。

**报障需要提供什么？**
请附上：Mod 版本号、游戏版本、设备与系统、复现步骤、操作前后截图、游戏日志。**日志和截图必须成对**，否则无法区分是数据层还是表现层问题。

## 源码编译

仓库**不包含**游戏 DLL（`Assembly-CSharp.dll` 等）与游戏本体。构建前需要一份游戏目录副本，并用 `GamePath` 指向它：

```bash
dotnet build -c Release -p:GamePath="D:\Games\Probably Stolen"
# 产物：bin/Release/netstandard2.1/QuickSave.dll
```

打包：把 `Mods/QuickSave/` 下三个文件压缩为 `QuickSave-v<版本>.zip`，作为 Release 附件上传。

> 引用必须来自 `MelonLoader/Dependencies/Il2CppAssemblyGenerator/UnityDependencies/`（Mono 版）。
> 使用 Il2Cpp 版引用会导致 Mod 激活失败（`unlisted-reference`）。

## 目录结构

```
.
├── Mods/QuickSave/
│   ├── manifest.xml      模组清单（作者 smilewindyy，版本 1.0.0）
│   ├── QuickSave.dll     模组本体
│   └── README.txt        随包说明
├── src/                  源码
│   ├── Mod.cs            Mod 入口
│   └── QuickSaveController.cs  控制器（存档 / 恢复 / UI）
├── QuickSave.csproj      项目文件（GamePath 可配置）
└── LICENSE               MIT
```

## 开发者

源码结构清晰，`src/QuickSaveController.cs` 内有逐段中文注释，关键流程（原生存档调用、顾客队列重建、柜台货解码）都标注了对应的游戏原生方法。修改后按「源码编译」一节构建即可。

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，作者 **smilewindyy**。

本项目基于对游戏原生存档流程（ES3 / PlayerStore）的分析实现，未修改游戏本体文件。**游戏名称、美术与代码版权归其各自权利人所有**，本项目仅供个人学习与备份用途，不含任何游戏文件。

感谢《深空当铺》（Probably Stolen）官方开发团队提供的 Modding API 支持。
