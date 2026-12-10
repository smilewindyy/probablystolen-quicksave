using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace QuickSave
{
    /// <summary>
    /// QuickSave v1.0.0 — 手机端存读档（正式版命名；功能为 v1.9.0 + 工具栏视觉调整）。
    /// 作者 / Author: smilewindyy。
    ///
    /// 设计要点（基于对游戏代码的分析）：
    /// 1) 存档文件完全独立：保存时把 PlayerStore.saveSlotId 临时指向内部暂存槽 997，
    ///    调游戏原生 SaveGame() 序列化当前状态，再把 save_997.es3 复制到 Mods/QuickSave/slotN.qsave，
    ///    最后用 SaveFiles.DeleteSlot(997) 清掉索引/缓存/历史，玩家真实存档槽一个字节都不动。
    /// 2) 读档不覆盖游戏存档：设置 NewGameData.saveFile 指向我们的文件，
    ///    EmporiumEntry.Start() 里的原生 PlayerStore.LoadGame() 会直接从该文件读档
    ///    （SaveFiles.ResolveLoadFile 支持 saveFile 覆盖）。
    /// 3) 「人」必须自己补：游戏里 currentClientInstance 和 storeClientManager.clientStack
    ///    都是 [ES3NonSerializable]，原生 SaveGame() 根本不会写进存档，LoadGame() 之后
    ///    店里必然没有当前顾客、也没有当日剩余队列（这就是"载入后后续顾客被清零"的根因）。
    ///    因此保存时额外写一份旁挂文件 slotN.qsave.client，只记顾客/队列的 identifier；
    ///    读档后调用游戏自己的工厂 StoreClientListDict.CreateStoreClient(id) 重建同一位顾客与队列，
    ///    再走原生到店流程（isClientArrived + StoreUIManager.OnNextClientArrived），
    ///    顾客货物由蓝图主对话的 EndAction 摆上柜台——和玩家正常接待时一模一样。
    /// 4) 柜台货品也不在存档里（frontInvinvElement 在 Start() 里新建，且每天过夜 ClearFrontInv()），
    ///    玩家接待顾客时货是「主对话 EndAction」现场生成的。因此保存时另存 slotN.qsave.counter
    ///    （用游戏自己的 SaveManager.EncodeNodes 编码），读档后用 PlayerStore.DecodeSaveItem 原样还原，
    ///    并把 EndAction 标记成已执行，避免玩家走完对话又补一批随机货。
    /// 5) 不碰 futurStoreClientIdQueue / clientTracker 等原生字段，也不重放 OnShutterOpened()，
    ///    避免"未来顾客提前一天到"和开门奖励重复发放。
    /// 6) UI：左上角 S / L 工具栏；点 L 弹出 QuickSave 自己的 10 槽位窗口，点某个槽位载入。
    /// 7) v1.8 修「载入后柜台出现两份货」：顾客的摆货 EndAction 往往挂在主对话「第二句」
    ///    （Dialogue.nextDialogue，见 food_scav_story 定义），老代码只 ExecuteEndAction() 了首句
    ///    （endAction 为 null，等于没标），对话推进到第二句时原生又摆一批货，和存档货叠加成两份。
    ///    现在：先 ClearFrontInv() 全清柜台残留 → 把整条对话链所有 EndAction 标成已执行 →
    ///    再 DecodeSaveItem() 摆存档货；顺序保证「先清残留，再载入客人货物」。
    /// 8) v1.9 槽位管理：在「载入」按钮前加「导出」「删除」两个按钮。
    ///    导出 = 把该槽位的 4 个文件（.qsave/.meta/.client/.counter）复制到公共可访问目录
    ///    （Android/data 下的存档普通文件管理器看不到，导出到 Download/QuickSave 方便备份/转发）；
    ///    删除 = 二次确认后删掉这 4 个文件，释放槽位。
    /// 9) 工具栏视觉：去掉「×10」字样；底色与按钮统一降低不透明度（半透明），减少遮挡游戏画面。
    ///    v1.9.1 曾把 S/L 缩到 2/3，手指不易触碰；1.0.0 已恢复原始 68*scale 尺寸与 10*scale 热区。
    /// </summary>
    public sealed class QuickSaveController : MonoBehaviour
    {
        private const int MaxSlots = 10;
        private const int ScratchSlot = 997;          // 仅用于序列化的内部暂存槽
        private const string LogTag = "[QuickSave] ";
        private const string ModFolderName = "QuickSave";

        private string saveFolder;
        private bool busy;
        private string message = "";
        private bool messageError;
        private float messageUntil;

        private Texture2D whiteTex;
        private GUIStyle buttonStyle;
        private GUIStyle labelStyle;
        private GUIStyle noteStyle;
        private GUIStyle titleStyle;
        private GUIStyle subStyle;
        private float styleScale = -1f;
        private bool loggedFirstGui;
        private float nextHeartbeat;
        private int heartbeatCount;

        private bool windowOpen;
        private bool loadCallbackFired;
        private bool pendingVisualRestore;
        private float flashS;
        private float flashL;
        private bool inputUnavailableLogged;

        // v1.9 槽位管理：删除二次确认（点一次进入确认态，5 秒内再点同槽位才真删）
        private int pendingDeleteSlot;
        private float pendingDeleteUntil;
        private string exportDir = "";   // 缓存探测到的可写导出目录

        // 读档时要补回来的「人」（原生存档不含这些字段，见类注释第 3 点）
        private string pendingClientId = "";
        private string pendingClientSprite = "";
        private bool pendingSidecarFound;
        private readonly List<string> pendingQueue = new List<string>();

        // 柜台货品（原生存档同样不含：EmporiumEntry.ClearFrontInv() 每天过夜清空柜台，
        // frontInvinvElement 也是在 Start() 里新建的，不进 ES3）
        private string pendingCounterJson = "";
        private bool pendingCounterFound;

        // 编码柜台用的「收纳袋」根节点（游戏存背包用的同一个 save_bag 物品，复用即可）
        private GameItem counterBag;

        private Rect rectS, rectL, rectBar, rectWindow;
        private bool hasRects;

        private sealed class ClickTarget
        {
            public Rect rect;
            public int kind;     // 1=保存 2=打开窗口 3=关闭窗口 4=载入某槽 5=窗口外关闭 6=导出某槽 7=删除某槽
            public int slot;
        }

        private readonly List<ClickTarget> targets = new List<ClickTarget>();
        private ClickTarget pendingClick;

        private sealed class SlotMeta
        {
            public int day;
            public int cash;
            public string time = "";
            public string client = "";
        }

        private void Awake()
        {
            try
            {
                saveFolder = System.IO.Path.Combine(Application.persistentDataPath, "Mods", ModFolderName);
            }
            catch (Exception ex)
            {
                Debug.LogError(LogTag + "Awake path error: " + ex);
            }
            Debug.Log(LogTag + "v1.0.0 awake. by smilewindyy. persistent=" + SafePersistentPath());
        }

        private static string SafePersistentPath()
        {
            try { return Application.persistentDataPath; }
            catch { return "<unavailable>"; }
        }

        private float visualRestoreDeadline;

        private void Update()
        {
            if (heartbeatCount < 3 && Time.realtimeSinceStartup >= nextHeartbeat)
            {
                heartbeatCount++;
                nextHeartbeat = Time.realtimeSinceStartup + 15f;
                Debug.Log(LogTag + "heartbeat " + heartbeatCount + " t=" + Time.realtimeSinceStartup.ToString("F1"));
            }

            // 兜底：若原生读档回调迟迟未到（例如场景未触发 OnGameLoadedLate），
            // 超时后主动做纯视觉恢复，避免界面一直停在"正在载入"。
            if (pendingVisualRestore && Time.realtimeSinceStartup >= visualRestoreDeadline)
            {
                pendingVisualRestore = false;
                Debug.LogWarning(LogTag + "load callback timeout, forcing visual restore");
                try { StartCoroutine(RestoreVisualOnly()); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "forced visual restore failed: " + ex.Message); }
            }

            PollPointer();
        }

        // ---------------- 输入 ----------------

        private void PollPointer()
        {
            if (!hasRects) return;

            Vector2 pos = Vector2.zero;
            bool pressed = false;

            try
            {
                if (Input.touchCount > 0)
                {
                    Touch t = Input.GetTouch(0);
                    if (t.phase == TouchPhase.Began)
                    {
                        pos = t.position;
                        pressed = true;
                    }
                }
                else if (Input.GetMouseButtonDown(0))
                {
                    pos = Input.mousePosition;
                    pressed = true;
                }
            }
            catch (Exception ex)
            {
                if (!inputUnavailableLogged)
                {
                    inputUnavailableLogged = true;
                    Debug.LogWarning(LogTag + "Input unavailable: " + ex.Message);
                }
                return;
            }

            if (!pressed) return;

            Vector2 guiPoint = new Vector2(pos.x, Screen.height - pos.y);

            ClickTarget hit = null;
            for (int i = targets.Count - 1; i >= 0; i--)
            {
                ClickTarget t = targets[i];
                if (t.rect.Contains(guiPoint)) { hit = t; break; }
            }
            if (hit == null) return;

            switch (hit.kind)
            {
                case 1:
                    flashS = Time.realtimeSinceStartup + 0.18f;
                    Debug.Log(LogTag + "click S at " + guiPoint);
                    SaveCurrent();
                    break;
                case 2:
                    flashL = Time.realtimeSinceStartup + 0.18f;
                    Debug.Log(LogTag + "click L at " + guiPoint);
                    windowOpen = true;
                    break;
                case 3:
                case 5:
                    windowOpen = false;
                    break;
                case 4:
                    Debug.Log(LogTag + "click load slot " + hit.slot);
                    windowOpen = false;
                    LoadSlot(hit.slot);
                    break;
                case 6:
                    Debug.Log(LogTag + "click export slot " + hit.slot);
                    ExportSlot(hit.slot);
                    break;
                case 7:
                    Debug.Log(LogTag + "click delete slot " + hit.slot);
                    DeleteSlot(hit.slot);
                    break;
            }
        }

        private float CurrentScale
        {
            get { return Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.6f); }
        }

        private float SafeTop
        {
            get
            {
                try
                {
                    Rect sa = Screen.safeArea;
                    return Mathf.Max(0f, Screen.height - (sa.y + sa.height));
                }
                catch (Exception)
                {
                    return 0f;
                }
            }
        }

        private void Notice(string text, bool error = false)
        {
            message = text;
            messageError = error;
            messageUntil = Time.realtimeSinceStartup + (error ? 7f : 3.5f);
            if (error) Debug.LogError(LogTag + text);
            else Debug.Log(LogTag + text);
        }

        // ---------------- 纹理 / 样式 ----------------

        private Texture2D WhiteTex()
        {
            if (whiteTex == null)
            {
                whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                whiteTex.SetPixel(0, 0, Color.white);
                whiteTex.Apply();
                whiteTex.hideFlags = HideFlags.HideAndDontSave;
            }
            return whiteTex;
        }

        private void EnsureStyles(float scale)
        {
            if (buttonStyle != null && Mathf.Abs(styleScale - scale) < 0.01f) return;
            styleScale = scale;

            buttonStyle = MakeStyle(Mathf.Max(18, Mathf.RoundToInt(30f * scale)), TextAnchor.MiddleCenter, Color.white, true);
            labelStyle = MakeStyle(Mathf.Max(14, Mathf.RoundToInt(20f * scale)), TextAnchor.MiddleCenter, new Color(1f, 1f, 1f, 0.95f), true);
            noteStyle = MakeStyle(Mathf.Max(14, Mathf.RoundToInt(18f * scale)), TextAnchor.MiddleCenter, Color.white, false);
            titleStyle = MakeStyle(Mathf.Max(15, Mathf.RoundToInt(21f * scale)), TextAnchor.MiddleLeft, Color.white, true);
            subStyle = MakeStyle(Mathf.Max(12, Mathf.RoundToInt(15f * scale)), TextAnchor.MiddleLeft, new Color(0.82f, 0.88f, 0.94f, 0.92f), false);
        }

        private static GUIStyle MakeStyle(int fontSize, TextAnchor anchor, Color color, bool bold)
        {
            GUIStyle s = new GUIStyle();
            s.normal.background = null;
            s.hover.background = null;
            s.active.background = null;
            s.focused.background = null;
            s.normal.textColor = color;
            s.hover.textColor = color;
            s.active.textColor = color;
            s.alignment = anchor;
            s.fontSize = fontSize;
            if (bold) s.fontStyle = FontStyle.Bold;
            s.wordWrap = false;
            return s;
        }

        private void Fill(Rect r, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(r, WhiteTex());
            GUI.color = Color.white;
        }

        // ---------------- 存档 ----------------

        private bool EnsureFolder()
        {
            if (string.IsNullOrEmpty(saveFolder) || saveFolder.Trim().Length == 0)
            {
                Notice("存档目录不可用", true);
                return false;
            }
            try
            {
                if (!System.IO.Directory.Exists(saveFolder))
                    System.IO.Directory.CreateDirectory(saveFolder);
                return true;
            }
            catch (Exception ex)
            {
                Notice("创建存档目录失败: " + ex.Message, true);
                return false;
            }
        }

        private string SlotFile(int slot)
        {
            return System.IO.Path.Combine(saveFolder, "slot" + slot + ".qsave");
        }

        /// <summary>
        /// 旁挂文件：原生存档不包含 currentClientInstance / clientStack，
        /// 我们只额外记录「当前顾客是谁、后面还排着谁」，其余数据一律以原生存档为准。
        /// </summary>
        private string SidecarFile(int slot)
        {
            return SlotFile(slot) + ".client";
        }

        /// <summary>
        /// 柜台货品旁挂文件：柜台（frontInvinvElement）同样不在原生存档里，
        /// 用游戏自己的 SaveManager.EncodeNodes 编码成 JSON 存下来，读档时用
        /// PlayerStore.DecodeSaveItem 原样还原（价格、状态、形状、数量全部保留）。
        /// </summary>
        private string CounterFile(int slot)
        {
            return SlotFile(slot) + ".counter";
        }

        private void WriteSidecar(int slot)
        {
            try
            {
                string clientId = "";
                string sprite = "";
                List<string> queue = new List<string>();

                PlayerStore p = PlayerStore.Instance;
                if (p != null)
                {
                    try
                    {
                        if (p.currentClientInstance != null)
                        {
                            StoreClient bp = p.currentClientInstance.GetClientBlueprint();
                            if (bp != null)
                            {
                                clientId = bp.identifier ?? "";
                                sprite = bp.GetSprite() ?? "";
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning(LogTag + "sidecar: read current client failed: " + ex.Message);
                    }

                    try
                    {
                        if (p.storeClientManager != null && p.storeClientManager.clientStack != null)
                        {
                            foreach (StoreClient c in p.storeClientManager.clientStack)
                                if (c != null && !string.IsNullOrEmpty(c.identifier))
                                    queue.Add(c.identifier);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning(LogTag + "sidecar: read queue failed: " + ex.Message);
                    }
                }

                string text =
                    "v=1\n" +
                    "client=" + Clean(clientId) + "\n" +
                    "sprite=" + Clean(sprite) + "\n" +
                    "queue=" + string.Join(",", queue.ToArray()) + "\n";

                System.IO.File.WriteAllText(SidecarFile(slot), text, System.Text.Encoding.UTF8);
                Debug.Log(LogTag + "sidecar written: client=" + clientId + " sprite=" + sprite +
                          " queued=" + queue.Count);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "write sidecar failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 用游戏自己的编码器把柜台上的货存成 JSON。
        /// SaveManager.EncodeNodes / PlayerStore.DecodeSaveItem 就是游戏存/读玩家背包用的同一对函数，
        /// 只是游戏故意没存柜台（过夜会 ClearFrontInv），这里补上这一份。
        ///
        /// 关键：必须先套一个「收纳袋」物品当根节点（游戏存背包就是这么做的：
        /// saveBag.contentWindow.Attach(invElement) → EncodeNodes(saveBag) → pixelWindow.Attach(invElement)）。
        /// 否则解码端 DecodeSaveItem 会拿第一个普通物品当根，去访问 contentWindow.child 直接空引用。
        /// </summary>
        private void WriteCounter(int slot)
        {
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em == null || em.frontInvinvElement == null)
                {
                    Debug.LogWarning(LogTag + "counter: EmporiumEntry missing, skip");
                    return;
                }

                // 场景重载后上次缓存的 save_bag 可能已被 Unity 销毁（fake null），每次重新取，
                // 避免「write counter failed: Object reference...」导致这一槽没有柜台货。
                try { counterBag = DirectoryMaster.Item("save_bag"); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "counter: get save_bag failed: " + ex.Message); }
                if (counterBag == null || counterBag.contentWindow == null)
                {
                    Debug.LogWarning(LogTag + "counter: save bag unavailable (bag=" + (counterBag != null) +
                                     " window=" + (counterBag != null && counterBag.contentWindow != null) + "), skip");
                    return;
                }

                string json = null;
                int nodes = 0;
                counterBag.contentWindow.Attach(em.frontInvinvElement);
                try
                {
                    List<SaveItemNode> list = SaveManager.EncodeNodes(counterBag);
                    nodes = list.Count;
                    json = JsonUtility.ToJson(new SaveState { saveItems = list });
                }
                finally
                {
                    // 无论成功失败，把柜台挂回原位（和游戏 EncodeSaveItem 的收尾一致）
                    if (em.frontInvWindow != null) em.frontInvWindow.Attach(em.frontInvinvElement);
                }

                if (string.IsNullOrEmpty(json)) return;
                System.IO.File.WriteAllText(CounterFile(slot), json, System.Text.Encoding.UTF8);
                Debug.Log(LogTag + "counter written: nodes=" + nodes + " bytes=" + json.Length);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "write counter failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 只读自检 .counter 的结构：根节点必须是「收纳袋」（save_bag），
        /// 否则就是 1.4 存的旧格式（把格子当根），解码必崩，直接跳过并提示重存。
        /// 会把前几个物品 identifier 打到日志里，出问题时一眼能看出"存了什么、少了什么"。
        /// </summary>
        private void InspectCounterJson()
        {
            try
            {
                SaveState st = JsonUtility.FromJson<SaveState>(pendingCounterJson);
                int n = (st != null && st.saveItems != null) ? st.saveItems.Count : 0;
                if (n == 0)
                {
                    pendingCounterFound = false;
                    Debug.LogWarning(LogTag + "counter json empty, skip restore (re-save this slot)");
                    return;
                }

                string root = st.saveItems[0] != null ? st.saveItems[0].identifier : "?";
                string head = "";
                int show = n < 6 ? n : 6;
                for (int i = 0; i < show; i++)
                {
                    SaveItemNode node = st.saveItems[i];
                    if (node == null) continue;
                    if (head.Length > 0) head += ",";
                    head += node.identifier + "x" + node.unitCount;
                }
                Debug.Log(LogTag + "counter json: root=" + root + " nodes=" + n + " head=" + head);

                if (root != "save_bag")
                {
                    pendingCounterFound = false;
                    pendingCounterJson = "";
                    Debug.LogWarning(LogTag + "counter json is old format (root=" + root +
                                     "), skipped. Re-save this slot with the current version.");
                }
            }
            catch (Exception ex)
            {
                pendingCounterFound = false;
                Debug.LogWarning(LogTag + "inspect counter json failed: " + ex.Message);
            }
        }

        private void ReadSidecar(int slot)
        {
            pendingClientId = "";
            pendingClientSprite = "";
            pendingSidecarFound = false;
            pendingQueue.Clear();
            pendingCounterJson = "";
            pendingCounterFound = false;

            // 柜台货品（游戏自己的 EncodeNodes 产物）
            try
            {
                string counterPath = CounterFile(slot);
                if (System.IO.File.Exists(counterPath))
                {
                    pendingCounterJson = System.IO.File.ReadAllText(counterPath, System.Text.Encoding.UTF8);
                    pendingCounterFound = !string.IsNullOrEmpty(pendingCounterJson);
                    Debug.Log(LogTag + "counter read: bytes=" + pendingCounterJson.Length);
                    InspectCounterJson();
                }
                else
                {
                    Debug.LogWarning(LogTag + "no counter sidecar for slot " + slot);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "read counter failed: " + ex.Message);
            }

            string path = SidecarFile(slot);
            try
            {
                if (!System.IO.File.Exists(path))
                {
                    Debug.LogWarning(LogTag + "no client sidecar for slot " + slot + " (save made by older version?)");
                    return;
                }

                pendingSidecarFound = true;
                foreach (string line in System.IO.File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "client") pendingClientId = v;
                    else if (k == "sprite") pendingClientSprite = v;
                    else if (k == "queue")
                    {
                        foreach (string raw in v.Split(','))
                        {
                            string id = raw.Trim();
                            if (id.Length > 0) pendingQueue.Add(id);
                        }
                    }
                }

                Debug.Log(LogTag + "sidecar read: client=" + pendingClientId + " sprite=" + pendingClientSprite +
                          " queued=" + pendingQueue.Count);
            }
            catch (Exception ex)
            {
                pendingSidecarFound = false;
                Debug.LogWarning(LogTag + "read sidecar failed: " + ex.Message);
            }
        }

        // ---------------- v1.9 槽位管理：导出 / 删除 ----------------

        /// <summary>
        /// 探测一个可写且用户能访问的导出根目录并缓存。
        /// Android/data 下的存档普通文件管理器（含系统相册/文件管理）看不到，
        /// 所以优先导到公共 Download；scoped storage 下写不进去时逐级回退。
        /// </summary>
        private string ExportRoot()
        {
            if (!string.IsNullOrEmpty(exportDir)) return exportDir;

            string persistent = "";
            try { persistent = Application.persistentDataPath; } catch (Exception) { }

            var candidates = new System.Collections.Generic.List<string>();
            candidates.Add("/storage/emulated/0/Download/QuickSave");
            candidates.Add("/sdcard/Download/QuickSave");
            if (!string.IsNullOrEmpty(persistent))
                candidates.Add(System.IO.Path.Combine(persistent, "QuickSaveExport"));  // 兜底：一定可写

            foreach (string dir in candidates)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(dir);
                    string probe = System.IO.Path.Combine(dir, ".qsave_write_probe");
                    System.IO.File.WriteAllText(probe, "ok");
                    System.IO.File.Delete(probe);
                    exportDir = dir;
                    Debug.Log(LogTag + "export root: " + dir);
                    return dir;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(LogTag + "export root not writable: " + dir + " -> " + ex.Message);
                }
            }
            return "";
        }

        /// <summary>
        /// 导出槽位：把该槽位的 4 个文件原样复制到公共目录的一个子文件夹，
        /// 并附一份 README 说明每个文件的用途，方便备份或转移到另一台设备。
        /// 复制失败会清理已建目录，不留半成品。
        /// </summary>
        private void ExportSlot(int slot)
        {
            string src = SlotFile(slot);
            if (!System.IO.File.Exists(src))
            {
                Notice("槽位 " + slot + " 是空的，没有可导出的存档", true);
                return;
            }

            string root = ExportRoot();
            if (string.IsNullOrEmpty(root))
            {
                Notice("找不到可写的导出目录", true);
                return;
            }

            SlotMeta meta = ReadMeta(slot);
            string day = meta.day > 0 ? meta.day.ToString() : "X";
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string name = "slot" + slot + "_第" + day + "天_" + stamp;
            string outDir = System.IO.Path.Combine(root, name);

            string[] files = { src, src + ".meta", SidecarFile(slot), CounterFile(slot) };
            try
            {
                System.IO.Directory.CreateDirectory(outDir);
                int copied = 0;
                for (int i = 0; i < files.Length; i++)
                {
                    if (!System.IO.File.Exists(files[i])) continue;
                    string dst = System.IO.Path.Combine(outDir, System.IO.Path.GetFileName(files[i]));
                    System.IO.File.Copy(files[i], dst, true);
                    copied++;
                }

                string info = "QuickSave 槽位 " + slot + " 导出\n" +
                              "作者 / Author: smilewindyy\n" +
                              "第 " + day + " 天 · " + meta.cash + " 信用点 · " + meta.time + "\n\n" +
                              "slot" + slot + ".qsave       主存档（游戏原生 ES3 数据）\n" +
                              "slot" + slot + ".qsave.meta  槽位摘要（天数/金额/时间）\n" +
                              "slot" + slot + ".qsave.client 当前顾客与队列 identifier\n" +
                              "slot" + slot + ".qsave.counter 柜台货品 JSON\n\n" +
                              "恢复：把这 4 个文件放回 Mods/QuickSave/ 并保持同名即可。\n" +
                              "导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "README.txt"), info);

                Debug.Log(LogTag + "exported slot " + slot + " -> " + outDir + " (" + copied + " files)");
                Notice("已导出槽位 " + slot + "（" + copied + " 个文件）→ " + outDir);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "export slot " + slot + " failed: " + ex);
                try { if (System.IO.Directory.Exists(outDir)) System.IO.Directory.Delete(outDir, true); }
                catch (Exception) { }
                Notice("导出失败: " + ex.Message, true);
            }
        }

        /// <summary>
        /// 删除槽位：二次确认。第一次点进入确认态（按钮变红显示"确认删?"），
        /// 5 秒内再点同一槽位的删除按钮才真正删除 4 个文件。点别的槽位会转移确认目标。
        /// </summary>
        private void DeleteSlot(int slot)
        {
            if (!System.IO.File.Exists(SlotFile(slot)))
            {
                Notice("槽位 " + slot + " 本来就是空的", true);
                pendingDeleteSlot = 0;
                return;
            }

            if (pendingDeleteSlot != slot || Time.realtimeSinceStartup > pendingDeleteUntil)
            {
                pendingDeleteSlot = slot;
                pendingDeleteUntil = Time.realtimeSinceStartup + 5f;
                Notice("再点一次「删除」确认清除槽位 " + slot);
                return;
            }

            string[] files = { SlotFile(slot), SlotFile(slot) + ".meta", SidecarFile(slot), CounterFile(slot) };
            int removed = 0;
            foreach (string f in files)
            {
                try
                {
                    if (System.IO.File.Exists(f)) { System.IO.File.Delete(f); removed++; }
                }
                catch (Exception ex) { Debug.LogWarning(LogTag + "delete " + f + " failed: " + ex.Message); }
            }
            pendingDeleteSlot = 0;
            Debug.Log(LogTag + "deleted slot " + slot + " (" + removed + " files)");
            Notice("已删除槽位 " + slot + "（" + removed + " 个文件）");
        }

        private int LatestSlot()
        {
            int latest = 0;
            DateTime newest = DateTime.MinValue;
            for (int i = 1; i <= MaxSlots; i++)
            {
                string file = SlotFile(i);
                if (!System.IO.File.Exists(file)) continue;
                DateTime t = System.IO.File.GetLastWriteTimeUtc(file);
                if (t > newest) { newest = t; latest = i; }
            }
            return latest;
        }

        private int CountSlots()
        {
            int n = 0;
            for (int i = 1; i <= MaxSlots; i++)
                if (System.IO.File.Exists(SlotFile(i))) n++;
            return n;
        }

        private int NextSlot()
        {
            return LatestSlot() % MaxSlots + 1;
        }

        private SlotMeta ReadMeta(int slot)
        {
            SlotMeta meta = new SlotMeta();
            string p = SlotFile(slot) + ".meta";
            try
            {
                if (!System.IO.File.Exists(p)) return meta;
                foreach (string line in System.IO.File.ReadAllLines(p))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k == "day") int.TryParse(v, out meta.day);
                    else if (k == "cash") int.TryParse(v, out meta.cash);
                    else if (k == "time") meta.time = v;
                    else if (k == "client") meta.client = v;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "read meta failed: " + ex.Message);
            }
            return meta;
        }

        private void WriteMeta(int slot)
        {
            try
            {
                int day = 0, cash = 0;
                string client = "";
                try { day = StoreStation.Instance.dayCounter; } catch (Exception) { }
                try { cash = PlayerStore.Instance.playerCash; } catch (Exception) { }
                try
                {
                    if (PlayerStore.Instance.currentClientInstance != null)
                    {
                        StoreClient bp = PlayerStore.Instance.currentClientInstance.GetClientBlueprint();
                        if (bp != null) client = Clean(bp.displayName);
                    }
                }
                catch (Exception) { }

                string text =
                    "slot=" + slot + "\n" +
                    "day=" + day + "\n" +
                    "cash=" + cash + "\n" +
                    "client=" + client + "\n" +
                    "time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n";
                System.IO.File.WriteAllText(SlotFile(slot) + ".meta", text);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "write meta failed: " + ex.Message);
            }
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        public void SaveCurrent()
        {
            if (busy) { Notice("正在处理上一次操作，请稍候", true); return; }
            if (!EnsureFolder()) return;

            try
            {
                if (!PlayerStore.IsInstanceExist())
                {
                    Notice("请先进入游戏后再保存", true);
                    return;
                }

                PlayerStore player = PlayerStore.Instance;
                int realSlot = player.saveSlotId;

                // 1) 临时指向内部暂存槽，让游戏原生序列化当前状态
                bool saved = false;
                try
                {
                    player.saveSlotId = ScratchSlot;
                    player.SaveGame();
                    saved = true;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(LogTag + "SaveGame() failed: " + ex.Message);
                }
                finally
                {
                    try { player.saveSlotId = realSlot; } catch (Exception) { }
                }

                string produced = System.IO.Path.Combine(Application.persistentDataPath, "save_" + ScratchSlot + ".es3");
                if (!saved || !System.IO.File.Exists(produced))
                {
                    Notice("保存失败：游戏未能写出存档", true);
                    CleanupScratch();
                    return;
                }

                int slot = NextSlot();
                string target = SlotFile(slot);
                string temp = target + ".pending";
                System.IO.File.Copy(produced, temp, true);
                if (System.IO.File.Exists(target)) System.IO.File.Delete(target);
                System.IO.File.Move(temp, target);

                WriteSidecar(slot);   // 顾客与当日剩余队列（原生存档不含）
                WriteCounter(slot);   // 柜台货品（原生存档同样不含）
                WriteMeta(slot);
                CleanupScratch();

                SlotMeta m = ReadMeta(slot);
                Notice("已保存 → 槽位 " + slot + "/" + MaxSlots +
                       (m.day > 0 ? "（第" + m.day + "天 " + m.cash + "¢）" : ""));
            }
            catch (Exception ex)
            {
                Notice("保存失败：" + ex.Message, true);
                Debug.LogError(LogTag + "Save failed: " + ex);
            }
        }

        /// <summary>删除内部暂存槽的所有痕迹（文件 / 历史 / 索引 / UI 缓存）。</summary>
        private void CleanupScratch()
        {
            try { SaveFiles.DeleteSlot(ScratchSlot); }
            catch (Exception ex) { Debug.LogWarning(LogTag + "cleanup scratch failed: " + ex.Message); }
        }

        // ---------------- 读档 ----------------
        //
        // v1.2：完全照搬游戏原生读档流程，不再自己重建顾客/队列/金额。
        // 游戏原生 LoadGame() 会把 PlayerStore 整个（含 currentClientInstance 及其货品、
        // futurStoreClientIdQueue、playerCash、StoreStation.dayCounter、所有背包 JSON）
        // 通过 ES3.LoadInto 一次性恢复到「干净实例」。
        // 关键前提：必须先 PlayerStore.ResetData() 把静态单例置空，否则 LoadInto 会把
        // 存档数据叠加到上一次运行残留的对象上（这就是金额叠加、队列混乱的根因）。
        // 读档后只需做纯视觉恢复：开门 + 把已恢复的顾客显示到柜台。绝不碰数据。

        public void LoadSlot(int slot)
        {
            if (busy) { Notice("正在处理上一次操作，请稍候", true); return; }
            if (!EnsureFolder()) return;

            string file = SlotFile(slot);
            if (!System.IO.File.Exists(file))
            {
                Notice("槽位 " + slot + " 是空的", true);
                return;
            }

            try
            {
                NewGameData data = NewGameData.Instance;
                if (data == null)
                {
                    Notice("读档接口不可用", true);
                    return;
                }

                // 记住玩家当前真实存档槽（载入后原生存档仍写回这里）
                int realSlot = -1;
                try { realSlot = PlayerStore.Instance.saveSlotId; } catch (Exception) { }

                // 先把「人」的信息读进内存（场景重载后照样能用）
                ReadSidecar(slot);

                busy = true;
                pendingVisualRestore = true;
                loadCallbackFired = false;
                visualRestoreDeadline = Time.realtimeSinceStartup + 8f;
                Debug.Log(LogTag + "load slot " + slot + " -> saveFile=" + SlotFile(slot) + " realSlot=" + realSlot);

                // 1) 先清空 PlayerStore 单例：让新场景的 LoadGame() 读进全新对象，杜绝数据叠加。
                //    这一步等价于游戏从主菜单读档前 ResetData() 的行为。
                try { PlayerStore.ResetData(); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "ResetData failed: " + ex.Message); }

                // 2) 配置原生读档入口（EmporiumEntry.Start() 会读这些字段并调 LoadGame()）
                data.saveSlot = realSlot >= 0 ? realSlot : 0;
                data.saveFile = "Mods/" + ModFolderName + "/slot" + slot + ".qsave";   // 相对 persistentDataPath
                data.isLoadFromMainMenu = false;
                data.isInMainMenu = false;

                // 3) 订阅原生读档完成回调，仅用于触发「纯视觉」恢复
                try { ModHook.OnGameLoadedLate -= HandleGameLoadedLate; }
                catch (Exception) { }
                try { ModHook.OnGameLoadedLate += HandleGameLoadedLate; }
                catch (Exception ex) { Debug.LogWarning(LogTag + "hook OnGameLoadedLate failed: " + ex.Message); }

                // 4) 重载当前场景 → 原生 EmporiumEntry.Start() → LoadGame() 恢复全部数据
                Scene active = SceneManager.GetActiveScene();
                if (string.IsNullOrEmpty(active.name))
                    SceneManager.LoadScene(active.buildIndex, (LoadSceneMode)0);
                else
                    SceneManager.LoadScene(active.name, (LoadSceneMode)0);

                Notice("正在载入槽位 " + slot + " …");
            }
            catch (Exception ex)
            {
                busy = false;
                Notice("载入失败：" + ex.Message, true);
                Debug.LogError(LogTag + "load failed: " + ex);
            }
        }

        private void HandleGameLoadedLate()
        {
            loadCallbackFired = true;
            Debug.Log(LogTag + "OnGameLoadedLate fired (native data restored)");
            // 真正的视觉恢复放到下一帧协程，确保 EmporiumEntry 的 UI 已构建完成
            if (pendingVisualRestore)
            {
                pendingVisualRestore = false;
                try { StartCoroutine(RestoreVisualOnly()); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "start visual restore failed: " + ex.Message); }
            }
        }

        /// <summary>
        /// 原生 LoadGame() 之后的收尾。数据一个字段都不改，只把游戏「本来就没存档」的人补回来：
        /// 1) 清掉 saveFile 覆盖，避免下次切场景又回到这份 quick save；
        /// 2) 营业中就把卷帘门视觉打开（不触发开门奖励）；
        /// 3) 用游戏自己的工厂重建当日剩余队列 + 当前顾客，再走原生到店流程。
        /// </summary>
        private IEnumerator RestoreVisualOnly()
        {
            yield return null;
            yield return null;

            try
            {
                NewGameData data = NewGameData.Instance;
                if (data != null) data.saveFile = null;
                try { ModHook.OnGameLoadedLate -= HandleGameLoadedLate; } catch (Exception) { }
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "clear saveFile failed: " + ex.Message); }

            PlayerStore player = null;
            try { player = PlayerStore.Instance; } catch (Exception) { }
            if (player == null)
            {
                busy = false;
                Notice("载入后未找到存档数据，请重进游戏", true);
                yield break;
            }

            bool storeOpen = false;
            try { storeOpen = player.storeState == PlayerStore.StoreState.OPEN; } catch (Exception) { }
            Debug.Log(LogTag + "restored: day=" + SafeDay() + " cash=" + SafeCash() + " storeOpen=" + storeOpen);

            if (storeOpen)
            {
                // 卷帘门视觉打开（不触发 OpenShutter 的奖励与顾客生成）
                try
                {
                    StoreShutterButton shutter = StoreShutterButton.Instance;
                    if (shutter != null) OpenShutterVisual(shutter);
                }
                catch (Exception ex) { Debug.LogWarning(LogTag + "open shutter visual failed: " + ex.Message); }

                try { RestoreCustomers(player); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "restore customers failed: " + ex.Message); }
            }

            int queued = 0;
            try { queued = player.storeClientManager.clientStack.Count; } catch (Exception) { }
            Debug.Log(LogTag + "restore done. queued=" + queued +
                      " current=" + (player.currentClientInstance != null ? "yes" : "no"));

            busy = false;
            Notice("已载入槽位（当前顾客与后续队列已恢复）");

            // 只读自检：确认原生「到店」流程真的跑起来了（写日志，不改任何状态）
            yield return new WaitForSeconds(1.5f);
            try
            {
                bool dialog = false;
                try { dialog = DialogUIManager.Instance != null && DialogUIManager.Instance.currentDialog != null; }
                catch (Exception) { }

                int pendingItems = 0;
                try
                {
                    if (EmporiumEntry.Instance != null && EmporiumEntry.Instance.frontInvinvElement != null)
                    {
                        foreach (GameItem it in EmporiumEntry.Instance.frontInvinvElement.childItems)
                            if (!GeneralHelper.IsItemOwned(it)) pendingItems++;
                    }
                }
                catch (Exception) { }

                int left = 0;
                try { left = player.storeClientManager.clientStack.Count; } catch (Exception) { }

                Debug.Log(LogTag + "post-load check: dialogue=" + dialog +
                          " counterClientItems=" + pendingItems + " queue=" + left +
                          " frontWindowVisible=" + SafeFrontWindowVisible() +
                          " counter=[" + DescribeCounter() + "]");
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "post-load check failed: " + ex.Message);
            }

            // v1.8 新增：再等 4 秒（对话通常已推进过挂货那句）复查一次，
            // 若柜台货数量比刚载入时变多，说明对话又补了一批 —— 日志一眼可见。
            yield return new WaitForSeconds(4f);
            try
            {
                Debug.Log(LogTag + "post-load check+4s: counter=[" + DescribeCounter() +
                          "] frontWindowVisible=" + SafeFrontWindowVisible());
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "post-load check+4s failed: " + ex.Message); }
        }

        /// <summary>只读：把柜台当前货物列成 "标识x数量, ..."，用于验证是否重复出两份。</summary>
        private static string DescribeCounter()
        {
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em == null || em.frontInvinvElement == null) return "n/a";
                string s = "";
                int n = 0;
                foreach (GameItem it in em.frontInvinvElement.childItems)
                {
                    if (it == null) continue;
                    n++;
                    if (s.Length > 0) s += ",";
                    s += it.identifier + "x" + it.unitCount;
                }
                return n + ":" + s;
            }
            catch (Exception ex) { return "err:" + ex.Message; }
        }

        /// <summary>
        /// 把「当前顾客 + 当日剩余队列」按游戏自己的方式装回去。
        /// 只用 StoreClientListDict.CreateStoreClient(id)（游戏开门时构造顾客用的同一个工厂）
        /// 和 StoreClientManager.AddClient()（游戏处理未来队列用的同一个入队方法）。
        /// </summary>
        private void RestoreCustomers(PlayerStore player)
        {
            if (!pendingSidecarFound)
            {
                // 旧版本做的存档没有旁挂文件：退化成「按开门流程补一批今日顾客」。
                Debug.LogWarning(LogTag + "no sidecar data, falling back to native GenerateClient()");
                try { player.storeClientManager.GenerateClient(); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "GenerateClient failed: " + ex.Message); }
                try { if (player.currentClientInstance == null) player.GetNextClient(); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "GetNextClient failed: " + ex.Message); }
            }
            else
            {
                RestoreQueue(player);
            }

            ShowRestoredClient(player);
        }

        private void RestoreQueue(PlayerStore player)
        {
            int added = 0;
            int skipped = 0;

            if (player.storeClientManager == null)
            {
                Debug.LogWarning(LogTag + "storeClientManager is null, skip queue restore");
                return;
            }
            // 反序列化出来的 StoreClientManager 未必走过构造函数，队列兜底建一次
            if (player.storeClientManager.clientStack == null)
                player.storeClientManager.clientStack = new List<StoreClient>();

            foreach (string id in pendingQueue)
            {
                try
                {
                    // 不在工厂字典里的（mob/sec/lou 这类早晨特殊客）没有可复用的构造入口，
                    // 直接跳过，避免 CreateStoreClient 回落到一个不相干的普通顾客。
                    if (!StoreClientListDict.storeClientDict.ContainsKey(id))
                    {
                        skipped++;
                        Debug.LogWarning(LogTag + "queue skip (no factory): " + id);
                        continue;
                    }

                    StoreClient client = StoreClientListDict.CreateStoreClient(id);
                    if (client == null) { skipped++; continue; }

                    player.storeClientManager.AddClient(client);   // 原生入队（含 TrackClient 冷却）
                    added++;
                }
                catch (Exception ex)
                {
                    skipped++;
                    Debug.LogWarning(LogTag + "queue restore failed for " + id + ": " + ex.Message);
                }
            }

            pendingQueue.Clear();
            Debug.Log(LogTag + "queue restored: added=" + added + " skipped=" + skipped);
        }

        /// <summary>
        /// 重建并「送到柜台」：
        /// 1) currentClientInstance 是 [ES3NonSerializable]，读档后必为 null，按保存的 id 用工厂重建；
        /// 2) 头像走 GetNextClient() 的同一条路径（SpriteDict.ShowClientSprite）；
        /// 3) SetImmediatlyArrive() 是游戏 SetupWaitingClient 用的原地到店方法；
        /// 4) 最后调 StoreUIManager.OnNextClientArrived()，这才是「顾客真正到店」的原生逻辑：
        ///    OnArrival + RefreshCounterItem + 启动主对话，顾客的货由对话 EndAction 摆上柜台。
        ///    面向该顾客的议价/验货自然全部重置，符合「只重置当前顾客操作」的要求。
        /// </summary>
        private void ShowRestoredClient(PlayerStore player)
        {
            StoreUIManager ui = StoreUIManager.Instance;
            if (ui == null) { Debug.LogWarning(LogTag + "StoreUIManager missing"); return; }
            if (player.storeClientManager == null)
            {
                Debug.LogWarning(LogTag + "storeClientManager is null");
                return;
            }
            if (player.storeClientManager.clientStack == null)
                player.storeClientManager.clientStack = new List<StoreClient>();

            if (player.currentClientInstance == null)
            {
                if (!string.IsNullOrEmpty(pendingClientId))
                {
                    if (StoreClientListDict.storeClientDict.ContainsKey(pendingClientId))
                    {
                        StoreClient blueprint = StoreClientListDict.CreateStoreClient(pendingClientId);
                        if (blueprint != null)
                        {
                            if (!string.IsNullOrEmpty(pendingClientSprite))
                                blueprint.spriteName = pendingClientSprite;   // 保持同一张脸
                            player.currentClientInstance = StoreClientInstance.CreateClientInstance(blueprint);
                            Debug.Log(LogTag + "rebuilt current client: " + blueprint.identifier);
                        }
                    }
                    else
                    {
                        Debug.LogWarning(LogTag + "current client has no factory: " + pendingClientId);
                    }
                }
                else if (player.storeClientManager.clientStack.Count > 0)
                {
                    // 没记到当前顾客（例如旧存档）：按原生流程把队首叫进来
                    player.GetNextClient();
                }
            }

            StoreClientInstance instance = player.currentClientInstance;
            if (instance == null)
            {
                Debug.Log(LogTag + "no current client to restore (queue=" +
                          player.storeClientManager.clientStack.Count + ")");
                // 顾客不在了（例如保存时客人刚走），柜台上的货仍然要还回去
                RestoreCounterGoods(player, null);
                return;
            }

            StoreClient bp = instance.GetClientBlueprint();

            try
            {
                string sprite = bp.GetSprite();
                if (!string.IsNullOrEmpty(sprite) && ui.clientGameObject != null && ui.clientGameObject.image != null)
                    ui.clientGameObject.image.sprite = SpriteDict.Instance.ShowClientSprite(sprite);
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "set client sprite failed: " + ex.Message); }

            try { ui.clientGameObject.SetImmediatlyArrive(); }
            catch (Exception ex) { Debug.LogWarning(LogTag + "client arrive visual failed: " + ex.Message); }

            // 柜台货品：原生存档没有这一份，先把存档里的货摆回去，再走原生到店流程
            RestoreCounterGoods(player, bp);

            try
            {
                player.isClientArrived = true;
                ui.OnNextClientArrived();
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "OnNextClientArrived failed: " + ex.Message); }

            Debug.Log(LogTag + "restored client: " + bp.identifier + " (" + bp.clientIntent + ")");
        }

        /// <summary>
        /// 把柜台上的货还原成保存时那一份。
        ///
        /// 为什么需要这一步：柜台（EmporiumEntry.frontInvinvElement）既不在 ES3 存档里
        /// （LoadGame 只解码 mainInv / backInv / hidden / showcase / sold 等），
        /// 又会在过夜时被 ClearFrontInv() 清空。玩家的货是「顾客主对话的 EndAction」现场生成的，
        /// 所以原生读档 + 重建顾客只能重新随机一批货——这就是"载入后货品消失/对不上"的根因。
        ///
        /// 做法（全部用游戏自己的函数，不自己造数据结构）：
        /// 1) ClearFrontInv()：先把柜台上任何残留（不管自有还是客人的）全部清干净；
        /// 2) MarkDialogueEndActions()：把顾客主对话「整条链」的 EndAction 标记为已执行。
        ///    关键：摆货的 EndAction 通常挂在第 2 句（mainDialogue.nextDialogue），
        ///    只标首句等于没标，对话一推进就又摆一份 —— 这就是「两份货」的根因；
        /// 3) DecodeSaveItem()：用游戏解码器还原存档里那份货，标识/数量/形状/价格全部一致。
        /// v1.8 顺序：先清残留 → 再封住对话补货 → 最后才摆存档货，确保画面上只有一份。
        /// </summary>
        private void RestoreCounterGoods(PlayerStore player, StoreClient bp)
        {
            if (!pendingCounterFound || string.IsNullOrEmpty(pendingCounterJson))
            {
                Debug.Log(LogTag + "no counter sidecar, goods will be generated by dialogue end action");
                return;
            }

            // 1) 先把柜台全部清空（含上一场景残留的自有货 / 客人货），再放存档货
            int cleared = 0;
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em != null && em.frontInvinvElement != null)
                {
                    foreach (GameItem it in em.frontInvinvElement.childItems) cleared++;
                    em.ClearFrontInv();
                }
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "clear front inv failed: " + ex.Message); }

            // 2) 标记整条主对话链的 EndAction 已执行，阻止对话推进时再摆一份随机货
            try { MarkDialogueEndActions(bp); }
            catch (Exception ex) { Debug.LogWarning(LogTag + "mark dialogue end actions failed: " + ex.Message); }

            int restored = 0;
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em != null && em.frontInvinvElement != null)
                {
                    bool canTake = false;
                    try { canTake = em.frontInvinvElement.CanTakeAnything(); } catch (Exception) { }
                    int before = 0;
                    foreach (GameItem it0 in em.frontInvinvElement.childItems) before++;
                    Debug.Log(LogTag + "counter decode begin: canTake=" + canTake + " itemsBefore=" + before);

                    player.DecodeSaveItem(pendingCounterJson, em.frontInvinvElement);

                    foreach (GameItem it in em.frontInvinvElement.childItems)
                    {
                        restored++;
                        if (restored <= 12)
                            Debug.Log(LogTag + "  counter item " + restored + ": " + it.identifier + " x" + it.unitCount +
                                      " value=" + it.unitValue);
                    }

                    // DecodeSaveItem 全程只走 GameInventory.UncheckedAccept()：数据进了格子，
                    // 但没有经过 SlotMarker.TryAcceptOnce()，物品的渲染节点从未挂到窗口上
                    // （PixelElement.SetRenderingParent 只处理元素自身、不递归子物品）。
                    // 表现就是"数据里有 7 件、画面上一件都看不到"。
                    // 解法：把货先摘下来，再用游戏往柜台摆货的同一个函数 TryAcceptAllOrDestroy
                    // （对话 EndAction 摆货走的就是它 → TryAccept → TryAcceptOnce）重新落位，显示对象随之建立。
                    restored = ReplaceCounterItems(em.frontInvinvElement);
                }
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "decode counter goods failed: " + ex.GetType().Name + " " + ex.Message + "\n" + ex.StackTrace); }

            Debug.Log(LogTag + "counter restored: clearedRandom=" + cleared + " now=" + restored);
            pendingCounterJson = "";
        }

        /// <summary>
        /// 把顾客主对话整条链（mainDialogue → nextDialogue → …）的 EndAction 标成「已执行」，
        /// 但不真的调用它。这样：
        ///   · 游戏原生 OnNextClientArrived() 启动对话后，玩家照常点对话；
        ///   · 对话推进到挂货的那句时，ExecuteEndAction() 看到 isEndActionExecuted=true 直接跳过，
        ///     不会再 AddDirectSellingItemToTable() 摆出第二批货。
        /// 为什么必须遍历整条链：Dialogue.NextDialogue() 每次 new 一个新 Dialogue，
        /// 「food_scav_story」这类教学客人的摆货 EndAction 挂在第 2 句，不在首句 mainDialogue 上。
        /// 老版本只标首句（endAction 为空），所以对话一推进就重复摆货。
        /// 只改 isEndActionExecuted 这一个标记，不碰 startAction / OnArrival / 对话文本，
        /// 顾客台词和交互行为保持原生。
        /// </summary>
        private void MarkDialogueEndActions(StoreClient bp)
        {
            if (bp == null || bp.mainDialogue == null)
            {
                Debug.LogWarning(LogTag + "mark dialogue: no main dialogue");
                return;
            }

            int total = 0, marked = 0;
            Dialogue d = bp.mainDialogue;
            // 上限保护：防止异常对话链成环导致死循环
            while (d != null && total < 100)
            {
                total++;
                if (d.endAction != null && !d.isEndActionExecuted)
                {
                    d.isEndActionExecuted = true;
                    marked++;
                }
                d = d.nextDialogue;
            }
            Debug.Log(LogTag + "dialogue end actions marked: " + marked + "/" + total);
        }

        /// <summary>
        /// 把已经解码进柜台的货，用游戏自己的摆放流程重新落位，让显示对象被真正创建。
        ///
        /// 为什么必须这么做：
        ///   PlayerStore.DecodeSaveItem() → SaveManager.DecodeNodesInternal() → GameInventory.UncheckedAccept()。
        ///   UncheckedAccept 只挂数据（children / 形状 / 坐标），不经过 SlotMarker.TryAcceptOnce()，
        ///   所以物品的 TreeNodeRender 没有 SetParent 到窗口，画面上一片空白——但 childItems 计数是对的。
        ///   （正常读档没事，是因为 EmporiumEntry.Start() 先建窗口再挂元素，根本没走这条运行时路径。）
        ///
        /// 用 GraphUtils.TryAcceptAllOrDestroy：对话 EndAction 往柜台摆货用的就是它，
        /// 内部 TryAccept → TryFindOneValidInventorySlot → TryAcceptOnce，摆放 + 显示一步到位。
        /// 物品对象本身不重建，unitValue / uniqueId / 归属标记全部保留。
        /// </summary>
        private int ReplaceCounterItems(GameInventory counter)
        {
            int replaced = 0;
            int failed = 0;

            try
            {
                List<GameItem> items = new List<GameItem>(counter.childItems);
                if (items.Count == 0) return 0;

                // 先全部摘下来，否则 TryFindOneValidInventorySlot 会把这些格子当成已占用
                foreach (GameItem it in items)
                {
                    try { counter.Expel(it); }
                    catch (Exception ex) { Debug.LogWarning(LogTag + "  expel failed: " + ex.Message); }
                }

                foreach (GameItem it in items)
                {
                    try
                    {
                        // 先确认放得下：TryAcceptAllOrDestroy 放不下会把物品销毁，宁可留着不可见也不能删
                        if (!GraphUtils.CanAccept(counter, it))
                        {
                            counter.UncheckedAccept(it);   // 放回原处，至少数据不丢
                            failed++;
                            Debug.LogWarning(LogTag + "  no room for " + it.identifier + ", kept in data only");
                            continue;
                        }
                        if (GraphUtils.TryAcceptAllOrDestroy(counter, it, "quicksave counter restore"))
                            replaced++;
                        else
                            failed++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Debug.LogWarning(LogTag + "  replace " + it.identifier + " failed: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "replace counter items failed: " + ex.Message);
            }

            int now = 0;
            try { foreach (GameItem it in counter.childItems) now++; } catch (Exception) { }
            Debug.Log(LogTag + "counter re-placed: ok=" + replaced + " failed=" + failed + " now=" + now);
            return now;
        }

        private static int SafeDay()
        {
            try { return StoreStation.Instance.dayCounter; } catch (Exception) { return -1; }
        }

        private static int SafeCash()
        {
            try { return PlayerStore.Instance.playerCash; } catch (Exception) { return -1; }
        }

        /// <summary>只读：客人出货区窗口当前是否可见（用于日志自检）。</summary>
        private static string SafeFrontWindowVisible()
        {
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em == null || em.frontInvWindow == null) return "n/a";
                return em.frontInvWindow.IsVisible() ? "yes" : "no";
            }
            catch (Exception) { return "err"; }
        }

        /// <summary>
        /// 直接拨动卷帘门：只调视觉动画与输入遮罩，不调用 StoreShutterButton.OpenShutter()。
        /// 原生 OpenShutter() 会发放晨间奖励（报纸/教程/分红等），读档时重复调用会刷资源。
        /// </summary>
        private void OpenShutterVisual(StoreShutterButton shutter)
        {
            GameObject door = shutter.shutterGameObject;
            if (door == null)
            {
                Debug.LogWarning(LogTag + "shutter door is null");
                return;
            }

            bool closed = Vector3.Distance(door.transform.position, shutter.startPosition) < 0.05f;
            Debug.Log(LogTag + "shutter closed=" + closed);
            if (closed)
            {
                try { shutter.ToggleShutterDoor(); }
                catch (Exception ex) { Debug.LogWarning(LogTag + "toggle door failed: " + ex.Message); }
            }

            // ToggleShutterDoor 只做动画，不会关掉输入遮罩；遮罩留着会挡住与顾客交互
            HideShutterMask(shutter);

            // 关键：EmporiumEntry.Start() 结尾有一句 frontInvWindow.Hide()，
            // 客人出货区那个窗口在场景初始化后是隐藏的，只有 StoreShutterButton.OpenShutter()
            // 里的 EmporiumEntry.Instance.ShowFrontArea() 才会把它显示出来（还会给窗口定位到议价区上方）。
            // 我们之前只做了卷帘门的视觉动画，没调这一句，所以柜台数据再怎么还原都画不出来，
            // 而且后续客人摆上来的货同样看不见——都画在那个隐藏的窗口里。
            try
            {
                EmporiumEntry em = EmporiumEntry.Instance;
                if (em != null)
                {
                    em.ShowFrontArea();
                    em.Validate();

                    // 兜底：Show() 内部只是 handler.gameObject.SetActive(true)，
                    // 若窗口被别的流程（例如 TabletUI / 大仓库 这类模组）中途 Hide 过，
                    // 这里再强开一次，保证客人出货区一定处于可见状态。
                    bool vis = false;
                    try { vis = em.frontInvWindow != null && em.frontInvWindow.IsVisible(); } catch (Exception) { }
                    if (!vis)
                    {
                        try
                        {
                            if (em.frontInvWindow != null) em.frontInvWindow.Show();
                            try { em.frontInvWindow.Validate(); } catch (Exception) { }
                            vis = em.frontInvWindow != null && em.frontInvWindow.IsVisible();
                        }
                        catch (Exception ex) { Debug.LogWarning(LogTag + "force show front window failed: " + ex.Message); }
                    }
                    Debug.Log(LogTag + "front window shown: visible=" + vis);
                }
            }
            catch (Exception ex) { Debug.LogWarning(LogTag + "show front area failed: " + ex.Message); }
        }

        private void HideShutterMask(StoreShutterButton shutter)
        {
            try
            {
                FieldInfo f = typeof(StoreShutterButton).GetField("blockerMaskObject", BindingFlags.Public | BindingFlags.Instance);
                object image = f != null ? f.GetValue(shutter) : null;
                if (image == null) return;
                PropertyInfo goProp = image.GetType().GetProperty("gameObject");
                GameObject go = goProp != null ? goProp.GetValue(image) as GameObject : null;
                if (go != null) go.SetActive(false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning(LogTag + "hide shutter mask failed: " + ex.Message);
            }
        }

        private void OnDestroy()
        {
            if (whiteTex != null)
            {
                UnityEngine.Object.Destroy(whiteTex);
                whiteTex = null;
            }
        }

        // ---------------- 绘制 ----------------

        private void OnGUI()
        {
            try
            {
                if (!loggedFirstGui)
                {
                    loggedFirstGui = true;
                    Debug.Log(LogTag + "OnGUI first frame. screen=" + Screen.width + "x" + Screen.height);
                }

                Matrix4x4 oldMatrix = GUI.matrix;
                int oldDepth = GUI.depth;
                Color oldColor = GUI.color;
                try
                {
                    GUI.matrix = Matrix4x4.identity;
                    GUI.depth = 31000;

                    float scale = CurrentScale;
                    EnsureStyles(scale);

                    targets.Clear();

                    if (windowOpen) DrawSlotWindow(scale);
                    DrawToolbar(scale);
                    DrawToast(scale);
                }
                finally
                {
                    GUI.color = oldColor;
                    GUI.depth = oldDepth;
                    GUI.matrix = oldMatrix;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError(LogTag + "OnGUI error: " + ex);
            }
        }

        private void DrawToolbar(float scale)
        {
            // 1.0.0：恢复原始 68*scale 按钮与 10*scale 命中热区（手指易触碰）；
            //        保留「去掉 ×10 标签」与半透明配色。
            float btn = 68f * scale;
            float gap = 10f * scale;
            float x = 96f * scale;
            float y = SafeTop + 18f * scale;

            float barW = btn * 2f + gap * 3f;
            float barH = btn + 16f * scale;

            rectBar = new Rect(x, y, barW, barH);
            rectS = new Rect(x + gap, y + 8f * scale, btn, btn);
            rectL = new Rect(x + gap * 2f + btn, y + 8f * scale, btn, btn);
            hasRects = true;

            Fill(rectBar, new Color(0.06f, 0.07f, 0.10f, 0.42f));

            bool sOn = Time.realtimeSinceStartup < flashS;
            bool lOn = Time.realtimeSinceStartup < flashL;

            Fill(rectS, sOn ? new Color(0.35f, 0.95f, 0.55f, 0.72f) : new Color(0.18f, 0.62f, 0.34f, 0.42f));
            GUI.Label(rectS, "S", buttonStyle);
            targets.Add(new ClickTarget { rect = Pad(rectS, 10f * scale), kind = 1 });

            Fill(rectL, lOn ? new Color(0.45f, 0.75f, 1f, 0.72f) : new Color(0.20f, 0.45f, 0.78f, 0.42f));
            GUI.Label(rectL, "L", buttonStyle);
            targets.Add(new ClickTarget { rect = Pad(rectL, 10f * scale), kind = 2 });
        }

        private static Rect Pad(Rect r, float pad)
        {
            return new Rect(r.x - pad, r.y - pad, r.width + pad * 2f, r.height + pad * 2f);
        }

        private void DrawToast(float scale)
        {
            if (Time.realtimeSinceStartup >= messageUntil || string.IsNullOrEmpty(message)) return;

            float x = 96f * scale;
            float w = Mathf.Min(680f * scale, Screen.width - x * 2f);
            Rect note = new Rect(x, rectBar.yMax + 8f * scale, w, 46f * scale);
            Fill(note, messageError ? new Color(0.62f, 0.14f, 0.14f, 0.92f) : new Color(0.12f, 0.36f, 0.20f, 0.92f));
            GUI.Label(note, message, noteStyle);
        }

        private void DrawSlotWindow(float scale)
        {
            float rowH = 74f * scale;
            float headerH = 92f * scale;
            float footerH = 50f * scale;
            float w = Mathf.Min(900f * scale, Screen.width - 48f * scale);
            float h = headerH + rowH * MaxSlots + footerH;
            float maxH = Screen.height - SafeTop - 40f * scale;
            if (h > maxH) h = maxH;

            float x = (Screen.width - w) * 0.5f;
            float y = SafeTop + 40f * scale;
            rectWindow = new Rect(x, y, w, h);

            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0f, 0f, 0f, 0.55f));
            Fill(rectWindow, new Color(0.07f, 0.10f, 0.14f, 0.97f));
            Fill(new Rect(x, y, w, 4f * scale), new Color(0.30f, 0.72f, 0.60f, 1f));

            GUI.Label(new Rect(x + 24f * scale, y + 16f * scale, w - 170f * scale, 46f * scale),
                      "QuickSave · 选择要载入的存档", titleStyle);

            Rect close = new Rect(x + w - 96f * scale, y + 16f * scale, 72f * scale, 48f * scale);
            Fill(close, new Color(0.55f, 0.16f, 0.16f, 0.95f));
            GUI.Label(close, "X", labelStyle);
            targets.Add(new ClickTarget { rect = close, kind = 3 });

            GUI.Label(new Rect(x + 24f * scale, y + 54f * scale, w - 44f * scale, 28f * scale),
                      "已用 " + CountSlots() + "/" + MaxSlots + " 个槽位    ·    S = 保存    ·    导出 = 备份到下载目录    ·    删除需点两次", subStyle);

            for (int i = 1; i <= MaxSlots; i++)
            {
                float ry = y + headerH + rowH * (i - 1);
                if (ry + rowH > y + h - footerH) break;

                Rect row = new Rect(x + 16f * scale, ry + 4f * scale, w - 32f * scale, rowH - 8f * scale);

                if (System.IO.File.Exists(SlotFile(i)))
                {
                    SlotMeta meta = ReadMeta(i);
                    Fill(row, new Color(0.13f, 0.18f, 0.24f, 0.95f));

                    string line1 = "槽位 " + i + "   ·   第" + (meta.day > 0 ? meta.day.ToString() : "?") + "天   ·   " +
                                   (meta.cash > 0 ? meta.cash.ToString() : "?") + " 信用点";
                    string line2 = meta.time;
                    if (!string.IsNullOrEmpty(meta.client)) line2 += "   ·   顾客：" + meta.client;

                    // v1.9：右侧三个按钮（导出/删除/载入），文字区相应收窄
                    float btnW = 92f * scale;
                    float btnH = 48f * scale;
                    float btnY = row.y + (row.height - btnH) * 0.5f;
                    float textW = row.width - 340f * scale;

                    GUI.Label(new Rect(row.x + 18f * scale, row.y + 6f * scale, textW, 32f * scale), line1, titleStyle);
                    if (!string.IsNullOrEmpty(line2))
                        GUI.Label(new Rect(row.x + 18f * scale, row.y + 38f * scale, textW, 24f * scale), line2, subStyle);

                    Rect load = new Rect(row.xMax - 16f * scale - btnW, btnY, btnW, btnH);
                    Fill(load, new Color(0.20f, 0.48f, 0.80f, 0.95f));
                    GUI.Label(load, "载入", labelStyle);
                    targets.Add(new ClickTarget { rect = load, kind = 4, slot = i });

                    bool confirming = (pendingDeleteSlot == i && Time.realtimeSinceStartup <= pendingDeleteUntil);
                    Rect del = new Rect(load.x - 8f * scale - btnW, btnY, btnW, btnH);
                    Fill(del, confirming ? new Color(0.80f, 0.16f, 0.16f, 1f) : new Color(0.48f, 0.20f, 0.20f, 0.92f));
                    GUI.Label(del, confirming ? "确认删?" : "删除", labelStyle);
                    targets.Add(new ClickTarget { rect = del, kind = 7, slot = i });

                    Rect exp = new Rect(del.x - 8f * scale - btnW, btnY, btnW, btnH);
                    Fill(exp, new Color(0.16f, 0.44f, 0.42f, 0.94f));
                    GUI.Label(exp, "导出", labelStyle);
                    targets.Add(new ClickTarget { rect = exp, kind = 6, slot = i });
                }
                else
                {
                    Fill(row, new Color(0.10f, 0.12f, 0.16f, 0.85f));
                    GUI.Label(new Rect(row.x + 18f * scale, row.y, row.width - 40f * scale, row.height),
                              "槽位 " + i + "   ·   空", subStyle);
                }
            }

            GUI.Label(new Rect(x + 24f * scale, y + h - footerH + 10f * scale, w - 260f * scale, 30f * scale),
                      "点窗口外侧或右上角 X 关闭", subStyle);
            GUI.Label(new Rect(x + w - 230f * scale, y + h - footerH + 10f * scale, 210f * scale, 30f * scale),
                      "by smilewindyy · v1.0.0", subStyle);

            // 窗口外点击关闭：最底层，最后注册（倒序命中时优先级最低）
            targets.Insert(0, new ClickTarget { rect = new Rect(0, 0, Screen.width, Screen.height), kind = 5 });
        }
    }
}
