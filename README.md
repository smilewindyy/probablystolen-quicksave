# QuickSave

> Android 版《Probably Stolen》手机端快速存读档模组 · by **smilewindyy**


左上角半透明 `S` / `L` 触屏按钮，10 个独立存档槽，支持保存 / 载入 / 导出 / 删除。**不占用游戏自带的过夜存档槽**，载入后当前顾客、当日剩余队列、柜台货物全部精确恢复。

## 版本
- Mod 版本：（在 Mods 列表查看，如 1.0.0）
- 游戏版本：（ Android移植版 VERSION 100-REV6-0.46D）
- 设备 / 系统：（如 Redmi K50 Pro / Android 13）

## 功能

| 操作 | 说明 |
| --- | --- |
| `S` | 保存当前进度到 QuickSave 自己的槽位（自动写入下一个空槽） |
| `L` | 打开槽位窗口，每个槽位可「载入 / 导出 / 删除」 |
| 导出 | 把 4 个存档文件复制到 `Download/QuickSave/`，方便备份或转发 |
| 删除 | 二次确认，防止误触 |

### 载入后恢复的内容

- 游戏数值（天数 / 金额 / 背包）——用游戏原生 `SaveGame` / `LoadGame`
- 当前顾客与当日剩余队列——用游戏自己的工厂重建（这些字段原生 `[ES3NonSerializable]`，不进存档）
- 柜台上的货品——单独旁挂保存，解码后走原生摆放流程，并修复重复出货

存档位于游戏 `files/Mods/QuickSave/`，不改动游戏原生存档文件。

## 安装

1. 手机已安装与游戏版本匹配的 **LemonLoader / MelonLoader（Android）**，并成功启动过一次游戏。
2. 从 [Releases](https://github.com/smilewindyy/probablystolen-quicksave/releases) 下载 `QuickSave-v1.0.0.zip`。
3. 解压后把 `Mods/QuickSave/` 整个目录放到游戏目录的 `files/Mods/` 下（与现有目录合并）。
4. 启动游戏，在 Mods 列表中确认显示作者 `smilewindyy`、版本 `1.0.0`。

卸载：删除 `files/Mods/QuickSave/` 即可，存档不会被游戏使用。

> 兼容游戏版本：`0.46`。其他版本未测试，如遇加载失败请提 Issue 并附上日志。

## 常见问题

**按钮点不到？**
按钮在左上角，已避开刘海/状态栏安全区。若仍无法点击，请确认游戏允许显示悬浮窗口，并提供屏幕截图。

**载入后没有顾客 / 货品？**
请确认使用的是 1.0.0 或更新版本，并用 `S` 重新保存一次槽位（旧版本槽位缺少旁挂文件）。

**怎么备份存档？**
在槽位窗口点「导出」，文件会出现在 `Download/QuickSave/`。恢复时把 4 个文件放回 `files/Mods/QuickSave/` 保持同名即可。

## 构建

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
│   └── QuickSaveController.cs  控制器（存档/恢复/UI）
├── QuickSave.csproj      项目文件（GamePath 可配置）
└── LICENSE               MIT
```

## 版本历史

| 版本 | 说明 |
| --- | --- |
| 1.0.0 | 正式命名；恢复 S/L 按钮触摸尺寸；去 ×10 与半透明样式；全渠道署名 smilewindyy |
| 1.9.1 | 工具栏视觉调整（按钮缩小，已回退） |
| 1.9.0 | 槽位新增导出 / 删除 |
| 1.8.0 | 修复载入后出货区出现两份货 |
| 1.7.0 | 修复载入后出货区不显示 |
| 1.5.0 | 修复柜台货解码 NRE（改用 `save_bag` 作根） |
| 1.3.0 | 修复载入后顾客队列清零 |
| 1.1.0 | 独立存档槽，不占用游戏存档 |

## 开发者

后续维护请先看 [`docs/05-QuickSave开发备忘录与工作流.md`](docs/05-QuickSave开发备忘录与工作流.md)——记录了十余个版本的返工原因与固化的六阶段工作流；[`docs/06-QuickSave开发提示词模板.md`](docs/06-QuickSave开发提示词模板.md) 可复制到新会话直接开场使用。

遇到 bug 请按 Issue 模板提供：版本号、复现步骤、操作前后截图、日志。**日志和截图必须成对**，否则无法区分是数据层还是表现层问题。

## 许可与声明

作者：**smilewindyy**。MIT 许可证，详见 [LICENSE](LICENSE)。

本项目基于对游戏原生存档流程（ES3 / PlayerStore）的分析实现，未修改游戏本体文件。**游戏名称、美术与代码版权归其各自权利人所有**，本项目仅供个人学习与备份用途，不含任何游戏文件。
