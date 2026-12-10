QuickSave 1.0.0 — Probably Stolen Android (native Mod API)
作者 / Author: smilewindyy

本次改动（1.0.0）— 正式版命名 + 恢复按钮触摸尺寸
==================================================
- 版本正式重命名为 1.0.0：manifest.xml 的 ModVersion 已改为 1.0.0，
  游戏载入 Mod 后 Mods 列表显示的版本就是 1.0.0；日志也输出 v1.0.0 awake。
- S / L 按钮恢复原始尺寸 68 * scale（v1.9.1 曾缩到 2/3 = 45.3 * scale，
  手指不好点），点击热区同步恢复 10 * scale，工具栏间距恢复原样。
- 保留上版的「去掉 ×10 字样」和「半透明配色」（按钮常态 alpha 0.42、
  按下 0.72；工具栏底色 0.42），不再扎眼。
- 功能不变：保存 / 载入 / 导出 / 删除全部照旧，v1.8 防重复货修复保留。

本次改动（1.9.0）— 槽位新增「导出存档」和「删除」
==================================================
存档窗口每个已用槽位，「载入」按钮左边新增两个按钮（就在原来留白较多的区域）：

  [导出]  把该槽位的 4 个文件（.qsave / .meta / .client / .counter）原样复制到
          公共可访问目录「Download/QuickSave/slotN_第X天_时间戳/」，
          并附一份 README.txt 说明各文件用途和恢复到方法。
          目的：Android/data 下的存档普通文件管理器看不到，导出后可在
          「我的文件 → Download → QuickSave」里直接看到、备份或发给别的设备。
          若系统限制写入公共 Download（Android 11+ 分区存储），自动回退到
          游戏目录内的 QuickSaveExport 兜底目录，并写日志说明实际位置。
          恢复：把 4 个文件放回 Mods/QuickSave/ 保持同名即可。

  [删除]  二次确认防误触：第一次点，按钮变红显示「确认删?」，
          5 秒内再点同一槽位才真正删除 4 个文件并释放槽位；
          点别的槽位或超时则取消，不会误删。

  [载入]  功能不变（v1.8 的防重复货修复保留）。

本次改动（1.8.0）— 修「载入后客人出货区出现两份货 / 残留货物」
============================================================
现象：载入 quicksave 后，红框出货区同时出现存档里的货和另一份相同的货。
根因（反编译源码确认）：
  顾客摆货的 EndAction 不在主对话首句 mainDialogue 上，而在第 2 句
  （Dialogue.nextDialogue，例如 food_scav_story 的定义：
   mainDialogue.SetText(...).NextDialogue().SetText(...).SetEndAction(摆 galaxy_blend/soda_red...)）。
  v1.7 只调用 bp.mainDialogue.ExecuteEndAction() —— 首句 endAction 是 null，等于什么都没标。
  于是 0.25 秒后原生 OnNextClientArrived() 启动对话，玩家推进到第 2 句时 EndAction 又摆一批，
  和已解码的存档货叠加 = 两份。

1.8.0 修复（顺序：先清残留，再载入客人货物）：
  1) EmporiumEntry.ClearFrontInv() 全清柜台（不再只清非自有货），任何残留先清掉；
  2) 遍历 mainDialogue → nextDialogue → … 整条链，把所有 EndAction 标 isEndActionExecuted=true
     （只标记、不执行，保留原生对话与人物状态），对话推进时不再补货；
  3) 最后才 DecodeSaveItem() 摆存档货 + TryAcceptAllOrDestroy 重建渲染。
  顺带：保存时 save_bag 不再跨场景缓存，避免 "write counter failed: Object reference..."
  导致某些槽位没有柜台货文件。

验证日志（1.8.0）：
  dialogue end actions marked: N/M       ← 整条对话链确实被封住
  counter restored: clearedRandom=A now=B
  post-load check: ... counter=[6:tutorial_pagex1,...]
  post-load check+4s: counter=[6:tutorial_pagex1,...]   ← 对话推进后数量不变即修复成功

本次改动（1.7.0）— 修「载入后客人出货区（红框）永远不显示货物」
================================================================
根因（已由反编译源码 100% 确认，不是猜）：
EmporiumEntry.Start() 的最后一句是
    frontInvWindow.Hide();          // EmporiumEntry.cs:394
也就是说，客人出货区那个窗口在每次场景初始化后都被隐藏，
全游戏只有 StoreShutterButton.OpenShutter() 里的这一句会把它显示出来：
    EmporiumEntry.Instance.ShowFrontArea();   // StoreShutterButton.cs:98
读档时我们只做了卷帘门动画，从来没调过 ShowFrontArea，窗口一直是隐藏的。
结果：柜台数据还原得再正确（日志 now=5/10 都对），也一件都画不出来；
      而且之后每位新客人摆上来的货同样画在那个隐藏窗口里 —— 于是「后续客人也一直不显示」。

1.7.0 就在开门视觉里补上游戏原生的这一步（顺序与 OpenShutter 完全一致）：
    EmporiumEntry.Instance.ShowFrontArea();   // Show + 定位到议价区上方
    EmporiumEntry.Instance.Validate();
并加了兜底：若窗口仍不可见，再显式 Show() 一次并 Validate()。
日志新增一行自检：
    post-load check: ... frontWindowVisible=yes
只要这句是 yes，红框的货就一定在画面上。

（说明：1.6.0 的「解码后用 TryAcceptAllOrDestroy 重新落位」仍然保留，两者缺一不可：
  解码只进数据不进渲染树，落位建显示对象；窗口不显示则显示对象也看不见。）

本次改动（1.5.0）— 修 1.4.0「柜台货品解码失败、载入后出货区空着」
===============================================================
1.4.0 的写法有个硬伤：把柜台（frontInvinvElement）直接当根节点编码，
而游戏的解码端 DecodeSaveItem 默认根节点是一个「收纳袋」物品，
会去访问 gameItem.contentWindow.child 取里面的格子 —— 没有袋就空引用。
日志表现就是：
    counter written: nodes=7 ...      （存进去了）
    decode counter goods failed: Object reference not set to an instance of an object.
    counter restored: clearedRandom=0 now=0
所以载入后客人的出货区（柜台）一件货都没有，要等玩家走完对话才由 EndAction 现场生成。

1.5.0 改成和游戏存背包完全一样的写法：
    counterBag = DirectoryMaster.Item("save_bag");
    counterBag.contentWindow.Attach(frontInvinvElement);
    SaveManager.EncodeNodes(counterBag)  → JsonUtility.ToJson(new SaveState{...})
    frontInvWindow.Attach(frontInvinvElement);     // 无论成功失败都挂回原位
这样解码出来的根节点就是那个袋，格子里的货能被 DecodeSaveItem 原样送回柜台。

顺带把解码失败的日志改成带异常类型和堆栈首行，方便定位。

本次改动（1.4.0）— 修复「载入存档后顾客的货品消失 / 对不上」
==============================================================
根因（查代码确认，不是猜）：
柜台（EmporiumEntry.frontInvinvElement）在游戏里是"临时"的：
  · 它不是 ES3 字段，LoadGame() 只解码 mainInv / backInv / hidden / showcase / sold 等，
    柜台由 EmporiumEntry.Start() 每次 new 一个空的；
  · 而且每天过夜 PlayerStore 会调 EmporiumEntry.ClearFrontInv() 把柜台清空。
顾客带来的货，是「顾客主对话的 EndAction」在玩家走完对话时现场 AddDirectSellingItemToTable()
摆上柜台的（数量/种类还带 RNG）。
所以 1.3 的"重建顾客 + 走原生到店流程"只能让顾客重新随机一批货：
看日志就是 post-load check: counterClientItems=0，等到走完对话才出现一批"不一样的货"。

1.4 的做法（还是只用游戏自己的函数）：
  · 保存时：额外写 slotN.qsave.counter —— 用游戏自己的 SaveManager.EncodeNodes()
    把柜台上的货编码成 JSON（和游戏存玩家背包是同一套编码，标识/数量/形状/价格/状态全带走）。
  · 读档时，在把顾客送到柜台之前：
      1) bp.mainDialogue.ExecuteEndAction()  跑一次原生 EndAction，
         既把顾客侧状态（批发标记 / OnIntroduced）置成"货已上柜"，
         又把 isEndActionExecuted 置 true —— 玩家之后走完对话不会再补一批随机货；
      2) EmporiumEntry.ClearFrontInvNonOwned()  清掉它顺势摆上来的那份随机货
         （只清非自有物品，玩家自己的东西不动）；
      3) PlayerStore.DecodeSaveItem(json, frontInvinvElement)  把存档里那份货原样还原。
  · 结果：载入后柜台上的货、件数、单价、议价起点都和你保存时一致。

历史改动（1.3.0）— 修复「载入存档后后续顾客被清零」
====================================================
  · PlayerStore.currentClientInstance 标了 [ES3NonSerializable] → 读档后必为 null
  · StoreClientManager.clientStack（当日队列）同样 → 读档后必为空
  它们只在开门时由 OnShutterOpened() → GenerateClient() 生成，所以原生 LoadGame() 只恢复数字、不恢复人。
  1.3 起另存 slotN.qsave.client 记「当前顾客 + 后面排队的人」，读档后用
  StoreClientListDict.CreateStoreClient(id) + StoreClientManager.AddClient() 原样装回，
  不调 OnShutterOpened()，所以不会重复发开门奖励、也不会把未来顾客提前一天。

保存逻辑（1.1 起已验证正确）
----------------------------
  · 内部暂存槽 997 → 原生 SaveGame() → 复制到 Mods/QuickSave/slotN.qsave → SaveFiles.DeleteSlot(997)。
    玩家真实存档槽一个字节都不动，游戏「载入游戏」界面也不会出现 QuickSave 条目。

界面不变：左上角半透明工具栏 S/L；点 L 弹出 10 槽位窗口（第几天/信用点/时间/顾客）。

安装 / INSTALL
--------------
方式 A（推荐，游戏内导入）
1. 游戏 → 主菜单「改造件 / Mods」。
2. 在「已激活」里选中旧 QuickSave → 删除。
3. 点「导入模组（zip）」→ 选 QuickSave-v1.5.0.zip。
4. 在「未激活」里选中 QuickSave → 启用 → 批准（files / reflection-external）→ 重启游戏。

方式 B（文件覆盖）
1. 关闭游戏。
2. 把本文件夹内容覆盖到：Android/data/com.port.probablystolen/files/Mods/QuickSave/
   确保 QuickSave.dll 与 manifest.xml 在同一层。
3. 启动游戏，在 Mods 界面重新批准（DLL 变了需重新信任）。

重要：旧槽位请重存
------------------
1.4 新增的 slotN.qsave.counter 只有 1.4 保存的槽位才有。
1.3 及更早存的槽位仍能载入，但柜台货品只能退化成"对话现场生成"，件数/价格会和当时不同。
→ 升级后请进游戏按一次 S 重存一遍。

使用 / USAGE
------------
- 绿色 S：保存当前进度到下一槽位（1→2→…→10→1），下方提示存到第几槽、第几天、多少信用点。
- 蓝色 L：打开存档窗口，点某行「载入」读取；点窗口外或右上角 X 关闭。
- 存档：Android/data/com.port.probablystolen/files/Mods/QuickSave/
    slot1.qsave          原生数据（游戏自己写的）
    slot1.qsave.client   当前顾客 + 当日剩余队列（1.3 新增）
    slot1.qsave.counter  柜台上的货（1.4 新增）
    slot1.qsave.meta     天数/信用点/时间/顾客名（仅列表显示用）
  删掉 .client 会变成"店里没人"，删掉 .counter 会变成"货重新随机"，其它数据不受影响。

与游戏存档的关系
----------------
- 游戏过夜存档完全不受影响；QuickSave 不往游戏存档槽写东西。
- 读 QuickSave 后，游戏后续正常存档仍写回你原来的槽位，不串档。

排障 / TROUBLESHOOTING（日志 GameLog_*.txt）
---------------------------------------------
- "[QuickSave] sidecar written: client=xxx sprite=yyy queued=N"  → 保存时记下了人
- "[QuickSave] counter written: nodes=N bytes=M"                  → 保存时记下了柜台（1.4 起）
- "[QuickSave] sidecar read: client=... queued=..."               → 读档时取回了人
- "[QuickSave] counter read: bytes=M"                             → 读档时取回了柜台
- "[QuickSave] OnGameLoadedLate fired (native data restored)"     → 原生读档完成
- "[QuickSave] restored: day=X cash=Y storeOpen=Z"                → 原生恢复后的状态（应与存档一致）
- "[QuickSave] queue restored: added=N skipped=M"                 → 后续顾客已按原名单装回
- "[QuickSave] rebuilt current client: xxx"                       → 当前顾客已重建
- "[QuickSave] counter restored: clearedRandom=A now=B"           → 柜台已还原（B 应等于保存时的件数）
- "[QuickSave] restored client: xxx (SELL)"                       → 已走完原生到店逻辑
- "[QuickSave] post-load check: dialogue=.. counterClientItems=N queue=M"
      → 自检：N 应该 > 0 且与保存时一致；若 N=0 请把这次日志发我
- "[QuickSave] no counter sidecar for slot N"                     → 该槽是 1.4 之前存的，会退化成随机生成
- "[QuickSave] queue skip (no factory): xxx"                      → 该 id 没有可复用的构造入口（已跳过）
- "[QuickSave] load callback timeout..."                          → 走了兜底（若出现请反馈）

注意 / NOTES
------------
- S 在过场/枪战/被逮捕等特殊状态可能失败，等状态结束再按。
- 读档会重载场景（约 1~2 秒），期间不要连点。
- 读档后当前顾客会重新走进来、对话从头开始：这是刻意的（顾客实例无法序列化，只能按蓝图重建）；
  但柜台上的货是 1.4 从存档还原的，不会变。
- 顾客的"议价进度"、"验货"这类面向当前顾客的操作会被重置（符合设计）。
- 卸载：关闭游戏后删除 QuickSave 文件夹即可，游戏存档不受影响。
