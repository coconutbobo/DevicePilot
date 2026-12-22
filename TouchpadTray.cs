// Dell G15 5530 触控板快捷开关工具 —— 托盘 exe 版 v2
// 单文件 C# 程序，用 Windows 自带的 csc.exe 编译（见 Install-Exe.cmd），
// 不依赖 PowerShell，不依赖 Dell 专属驱动，兼容 Windows 10/11。
//
// 功能：托盘图标（中键切换）、全局快捷键（默认 Ctrl+Alt+T，可自定义）、
// 设备自动识别（Hardware ID 匹配 + 手动选择）、状态检测与验证、
// 开机自启、状态通知、异常恢复入口、命令行控制、外接鼠标自动禁用（可选）、
// 电源场景自动化（插电/用电池时触控板保持不变/自动开启/自动关闭，可选）、
// 最近操作记录（TouchpadTray.history）、快捷键录制实时冲突提示。
//
// 权限：程序默认普通权限运行。设备操作需要管理员权限时，
// 默认走安装时一次性授权的计划任务（免每次 UAC）；
// 也可在设置里切换为严格模式，每次操作都弹 UAC，用户拒绝则取消操作。
//
// 用法：
//   TouchpadTray.exe              启动托盘并打开设置窗口
//   TouchpadTray.exe --settings   打开设置窗口
//   TouchpadTray.exe --silent     后台静默启动托盘（开机自启使用）
//   TouchpadTray.exe --toggle     切换触控板
//   TouchpadTray.exe --enable     开启触控板（也是恢复入口，--recover 同义）
//   TouchpadTray.exe --disable    关闭触控板
//   TouchpadTray.exe --restore-all 恢复全部被禁用的可开关设备
//   TouchpadTray.exe --status     查看状态（退出码 0=开启 22=关闭 2=未识别）
//   TouchpadTray.exe --scan       列出候选触控板设备（含类别与受保护标记）
//   TouchpadTray.exe --history [n] 最近 n 条操作记录（默认 8，最多 200）
//   TouchpadTray.exe --install    安装（开机自启 + 计划任务）
//   TouchpadTray.exe --uninstall  卸载
//   TouchpadTray.exe --version    显示版本
//   TouchpadTray.exe --help       显示帮助（-h、/? 同义）
// 退出码：0=成功（--status 时为已开启），1=操作失败/部分失败/状态异常，
// 2=参数错误或设备未识别/无候选，3=权限被拒绝，22=仅 --status 表示已关闭。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("DevicePilot")]
[assembly: AssemblyDescription("Windows device and audio endpoint control")]
[assembly: AssemblyVersion("1.1.0.0")]

// ---------- 多语言（界面文案以简体中文为键，内部类别键保持中文不变） ----------
internal static class I18n
{
    // 性能：Current 以前每次 T() 都重算（读配置+CultureInfo+建前缀数组），
    // 界面构建时成百上千次调用纯属浪费。现按配置语言串缓存解析结果与词表，
    // 配置语言变化（设置里切换）时自动重算；system 跟随系统语言在进程
    // 生命周期内不变，重启后重新解析。锁保证后台线程与 UI 线程并发
    // 首次构建词典时只建一份、且语言与词表不会错配。
    private static readonly object syncRoot = new object();
    private static string cachedConfigCode;
    private static string cachedCurrent;
    private static Dictionary<string,string> cachedTable;

    // 当前界面语言：配置为 system 时跟随系统界面语言解析
    public static string Current
    {
        get
        {
            string code = Program.Config == null ? "system" : Program.Config.Language;
            lock (syncRoot)
            {
                if (cachedCurrent != null && code == cachedConfigCode)
                    return cachedCurrent;
                string name = String.IsNullOrEmpty(code) || code == "system"
                    ? CultureInfo.CurrentUICulture.Name : code;
                string lower = name.ToLowerInvariant();
                string resolved = "en";
                if (lower.StartsWith("zh-tw") || lower.StartsWith("zh-hk")
                    || lower.StartsWith("zh-mo")) resolved = "zh-TW";
                else if (lower.StartsWith("zh")) resolved = "zh-CN";
                else foreach (string prefix in new string[] { "en", "ja", "ko", "es", "fr", "de" })
                    if (lower.StartsWith(prefix)) { resolved = prefix; break; }
                cachedConfigCode = code;
                cachedCurrent = resolved;
                cachedTable = Table(resolved);
                return resolved;
            }
        }
    }

    // 翻译界面文案；简体中文或词典缺失时回退到中文源串。
    // 简体中文 cachedTable 为 null，一本词典都不构建。
    public static string T(string zh)
    {
        if (zh == null) return null;
        // 先取 Current 保证缓存与配置语言一致，再读同锁下写入的词表
        string current = Current;
        Dictionary<string,string> table;
        lock (syncRoot)
            table = current == cachedCurrent ? cachedTable : Table(current);
        string value;
        return table != null && table.TryGetValue(zh, out value) ? value : zh;
    }

    private static Dictionary<string,string> Table(string lang)
    {
        switch (lang)
        {
            case "zh-TW": return ZhTw;
            case "en": return En;
            case "ja": return Ja;
            case "ko": return Ko;
            case "es": return Es;
            case "fr": return Fr;
            case "de": return De;
            default: return null;
        }
    }

    // 以下 7 本词典全部懒构建（见上）：只建当前语言一本
    private static Dictionary<string,string> zhTw;
    private static Dictionary<string,string> ZhTw
    { get { if (zhTw == null) zhTw = new Dictionary<string,string> {
            { "触控板", "觸控板" },
            { "鼠标", "滑鼠" },
            { "麦克风", "麥克風" },
            { "扬声器", "揚聲器" },
            { "摄像头", "相機" },
            { "音频设备", "音訊裝置" },
            { "键盘（受保护）", "鍵盤（受保護）" },
            { "系统/存储（受保护）", "系統/儲存（受保護）" },
            { "其他设备", "其他裝置" },
            { "全部设备", "全部裝置" },
            { "系统设备", "系統裝置" },
            { "键盘", "鍵盤" },
            { "已开启", "已開啟" },
            { "已关闭", "已關閉" },
            { "状态未知", "狀態未知" },
            { "未发现设备", "未發現裝置" },
            { "部分开启（{0}/{1} 台）", "部分開啟（{0}/{1} 台）" },
            { "已启用", "已啟用" },
            { "已禁用", "已停用" },
            { "受保护", "受保護" },
            { "可开关", "可開關" },
            { "未知（ProblemCode={0}）", "未知（ProblemCode={0}）" },
            { "设备无法启动（ProblemCode={0}）", "裝置無法啟動（ProblemCode={0}）" },
            { "设备正在移除（ProblemCode={0}）", "裝置正在移除（ProblemCode={0}）" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "裝置不存在或驅動程式未就緒（ProblemCode={0}）" },
            { "驱动未安装（ProblemCode={0}）", "驅動程式未安裝（ProblemCode={0}）" },
            { "设备无法正常工作（ProblemCode={0}）", "裝置無法正常運作（ProblemCode={0}）" },
            { "驱动损坏或缺失（ProblemCode={0}）", "驅動程式損壞或遺失（ProblemCode={0}）" },
            { "设备已被系统停止（ProblemCode={0}）", "裝置已被系統停止（ProblemCode={0}）" },
            { "设备未连接（ProblemCode={0}）", "裝置未連接（ProblemCode={0}）" },
            { "状态读不到（ProblemCode={0}）", "狀態讀不到（ProblemCode={0}）" },
            { "状态 {0}", "狀態 {0}" },
            { "未知设备", "未知裝置" },
            { "未命名设备", "未命名裝置" },
            { "常规", "一般" },
            { "设备", "裝置" },
            { "外观与语言", "外觀與語言" },
            { "托盘与快捷键", "系統匣與快速鍵" },
            { "关于", "關於" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "本機硬體清單 · 受保護裝置只能檢視，無法開關" },
            { "刷新设备", "重新整理裝置" },
            { "雷达", "雷達" },
            { "列表", "清單" },
            { "启用设备", "啟用裝置" },
            { "禁用设备", "停用裝置" },
            { "开机默认状态", "開機預設狀態" },
            { "保持原状态", "保持原狀態" },
            { "默认开启", "預設開啟" },
            { "默认关闭", "預設關閉" },
            { "计划任务（免 UAC）", "排程工作（免 UAC）" },
            { "每次操作都确认（UAC）", "每次操作都確認（UAC）" },
            { "点击托盘图标切换", "系統匣點擊切換" },
            { "鼠标中键", "滑鼠中鍵" },
            { "鼠标左键", "滑鼠左鍵" },
            { "明暗模式", "明暗模式" },
            { "跟随系统", "跟隨系統" },
            { "浅色", "淺色" },
            { "深色", "深色" },
            { "主题色", "主題色" },
            { "自定义颜色", "自訂顏色" },
            { "选择颜色", "選擇顏色" },
            { "界面语言", "介面語言" },
            { "托盘图标", "系統匣圖示" },
            { "快捷键", "快速鍵" },
            { "快捷键总开关", "快速鍵總開關" },
            { "为设备单独设置快捷键", "各裝置快速鍵" },
            { "设置快捷键", "設定快速鍵" },
            { "清空", "清除" },
            { "启用此设备快捷键", "啟用此快速鍵" },
            { "全局生效", "全域生效" },
            { "请先选择可以开关的设备。", "請先選擇可切換的裝置。" },
            { "按下组合键（Esc 取消）", "按下組合鍵（Esc 取消）" },
            { "版本 {0}", "版本 {0}" },
            { "设备开关与快捷键管理", "裝置開關與快速鍵管理" },
            { "支持与维护", "支援與維護" },
            { "设备管理器", "裝置管理員" },
            { "查看日志", "檢視記錄" },
            { "设备名称", "裝置名稱" },
            { "类别", "類別" },
            { "状态", "狀態" },
            { "保护", "保護" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "此類別下沒有裝置。切換到「全部裝置」可查看全部。" },
            { "{0}\r\n{1} 台", "{0}\r\n{1} 台" },
            { "本机设备", "本機裝置" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "觸控板狀態：偵測中" },
            { "开启触控板", "開啟觸控板" },
            { "关闭触控板", "關閉觸控板" },
            { "设置…", "設定…" },
            { "重新扫描设备", "重新掃描裝置" },
            { "打开设备管理器", "開啟裝置管理員" },
            { "隐藏托盘图标", "隱藏系統匣圖示" },
            { "退出", "結束" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "已偵測到裝置：{0}" },
            { "设备扫描已完成。", "裝置掃描已完成。" },
            { "{0}状态：{1}", "{0}狀態：{1}" },
            { "开启{0}", "開啟{0}" },
            { "关闭{0}", "關閉{0}" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "裝置操作失敗或已取消。建議：查看記錄，或在裝置管理員中確認狀態。" },
            { "触控板状态：正在操作…", "觸控板狀態：正在操作…" },
            { "触控板：正在操作…", "觸控板：正在操作…" },
            { "触控板：未识别", "觸控板：未偵測到" },
            { "触控板：{0}（中键单击切换）", "觸控板：{0}（中鍵點按切換）" },
            { "触控板状态：未识别", "觸控板狀態：未偵測到" },
            { "触控板状态：{0}", "觸控板狀態：{0}" },
            { "触控板{0}", "觸控板{0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "觸控板目前已關閉。中鍵點按圖示或按 {0} 即可開啟。" },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "觸控板目前已開啟。中鍵點按圖示或按 {0} 可以關閉，右鍵圖示可還原所有裝置。" },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "已設定開機時預設開啟觸控板，但目前是「每次操作都確認（UAC）」模式，因此未自動執行。請中鍵點按圖示。" },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "已設定開機時預設關閉觸控板，但目前是「每次操作都確認（UAC）」模式，因此未自動執行。請中鍵點按圖示。" },
            { "出错：{0}。建议：查看日志后重试。", "發生錯誤：{0}。建議：檢視記錄後重試。" },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}：目前狀態未知。建議：右鍵點按圖示重新掃描裝置，或在設定中手動選擇。" },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "觸控板狀態未知（ProblemCode={0}），已取消操作。建議：右鍵圖示重新掃描裝置，或在裝置管理員中檢查驅動程式。" },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "權限不足，操作已取消。目前狀態：{0}。建議：重新執行 Install-Exe.cmd，或在設定裡切換權限模式。" },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "操作失敗，詳細資訊請見記錄。目前狀態：{0}。建議：右鍵點按圖示檢視記錄，或用裝置管理員手動還原。" },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "操作期間裝置消失或驅動程式重新載入，目前狀態未知。建議：右鍵圖示重新掃描裝置，或在裝置管理員中檢查。" },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "尚未確認操作結果，可能仍在處理中。目前實際狀態：{0}。建議：稍等片刻查看圖示狀態，或檢視記錄。" },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "找不到觸控板。可能是驅動程式還沒載入，或裝置已被系統移除。建議：右鍵圖示重新掃描，在設定的「裝置」頁手動選擇目標觸控板，或在裝置管理員中檢查驅動程式。" },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "偵測到多個可能的觸控板，無法確定要操作哪一個，已取消操作。請在設定中手動選擇。" },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "手動指定的觸控板目前不可見，已保留原選擇，未自動改選。請重新連接該裝置，或在設定中重新選擇目標觸控板。" },
            { "安装成功", "安裝完成" },
            { "卸载成功", "解除安裝完成" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "開機自動啟動未寫入，重新啟動後系統匣圖示不會自動啟動。\r\n請檢查登錄機碼權限後重新執行安裝，或在設定中手動開啟開機自動啟動。" },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "安裝已完成，但系統匣程式未能啟動。\r\n請手動按兩下 DevicePilot.exe 啟動。" },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "系統匣圖示選擇未儲存，重新啟動後會恢復原來的圖示顯示。\r\n請檢查程式所在資料夾的寫入權限後重新執行安裝，或在設定中調整。" },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "開機自動啟動未刪除，重新啟動後系統匣圖示仍會自動啟動。\r\n請在設定中關閉開機自動啟動，或在工作管理員的「啟動」頁停用 TouchpadTray。" },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "排程工作未刪除（UAC 被取消了嗎？）。\r\n可以在「工作排程器」中手動刪除 Dell-G15-Touchpad-* 三個工作。" },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "裝置掃描失敗或逾時，清單未更新。建議：點「重新整理裝置」重試，多次失敗請檢視記錄。" },
            { "设备扫描", "裝置掃描" },
            { "请先选择设备。", "請先選擇裝置。" },
            { "设备管理", "裝置管理" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "此裝置屬於鍵盤、磁碟或系統關鍵裝置，DevicePilot 只能檢視，無法停用。" },
            { "设备保护", "裝置保護" },
            { "设备已经处于启用状态。", "裝置已啟用。" },
            { "设备已经处于禁用状态。", "裝置已停用。" },
            { "确定要启用此设备吗？\r\n{0}", "確定要啟用此裝置嗎？\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "確定要停用此裝置嗎？\r\n{0}\r\n停用後可隨時重新啟用。" },
            { "确认设备操作", "確認裝置操作" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "操作失敗或已取消。請確認你有管理員權限，且該裝置支援開關。" },
            { "开机自启", "開機時自動啟動" },
            { "外接鼠标时自动禁用触控板", "外接滑鼠連接時停用觸控板" },
            { "操作进行中，请稍候。", "操作進行中，請稍候。" },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "裝置狀態未知（ProblemCode={0}），已取消操作。請在裝置管理員中檢查驅動程式。" },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "開機自動啟動設定失敗，未做更改。請檢查登錄機碼權限後重試。" },
            { "操作进行中，请稍候再退出。", "操作進行中，請稍候再結束。" },
            { "操作已完成，设备状态已确认。", "操作已完成，裝置狀態已確認。" },
            { "设备已启用：{0}", "裝置已啟用：{0}" },
            { "设备已禁用：{0}", "裝置已停用：{0}" },
            { "触控板：{0}（左键单击切换）", "觸控板：{0}（左鍵點按切換）" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "觸控板目前已關閉。左鍵點按圖示或按 {0} 即可開啟。" },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "觸控板目前已關閉。開啟設定或使用「還原所有裝置」即可開啟。" },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "觸控板目前已開啟。左鍵點按圖示或按 {0} 可以關閉，右鍵圖示可還原所有裝置。" },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "排程工作未註冊成功（UAC 被取消了嗎？）。\r\n在排程工作模式下切換會失敗；請重新執行安裝程式並在 UAC 點選「是」，或在設定中改為「每次操作都確認（UAC）」模式。" },
            { "设为目标触控板", "設為目標觸控板" },
            { "已设为目标触控板。", "已設為目標觸控板。" },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "快速鍵註冊失敗，可能已被其他程式佔用。建議：換一個組合鍵再試。" },
            { "权限模式（仅触控板）", "權限模式（僅觸控板）" },
            { "选择托盘图标", "選擇系統匣圖示" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "勾選要顯示在系統匣的裝置圖示（可複選，之後也能在設定中調整）：" },
            { "确定并安装", "安裝" },
            { "保持当前配置", "保留目前設定" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "DevicePilot 設定 (*.ini)|*.ini|所有檔案 (*.*)|*.*" },
            { "仅设置窗口内", "僅在設定視窗內" },
            { "全局", "全域" },
            { "共 {0} 行 · 日志文件 {1} KB", "共 {0} 行 · 記錄檔 {1} KB" },
            { "发现新版本 {0}", "有新版本 {0}" },
            { "导入失败，现有配置未更改：{0}", "匯入失敗，目前設定未變更：{0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "匯入會覆寫目前設定（會先自動備份，之後可重新匯入備份檔案還原）。匯入的自動化規則與快速鍵將立即生效。要繼續嗎？" },
            { "导入配置", "匯入設定" },
            { "导出失败：{0}", "匯出失敗：{0}" },
            { "导出配置", "匯出設定" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "尚未設定任何快速鍵。在上方選擇裝置並設定後，會顯示在這裡。" },
            { "已停用", "已停用" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "已複製到剪貼簿（裝置 ID 與使用者路徑已遮罩）" },
            { "已是最新版本（{0}）。", "已是最新版本（{0}）。" },
            { "已设置的快捷键", "已設定的快速鍵" },
            { "当前版本 {0}", "目前版本 {0}" },
            { "恢复全部设备", "還原所有裝置" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "還原完成：成功 {0} 個，失敗 {1} 個。" },
            { "打开下载页", "開啟下載頁" },
            { "搜索设备…", "搜尋裝置…" },
            { "检查更新", "檢查更新" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "檢查更新失敗。可能是網路連不上 GitHub，稍後再試，或手動開啟專案主頁查看。" },
            { "正在检查…", "正在檢查…" },
            { "没有被禁用的设备，无需恢复。", "沒有停用的裝置，不需還原。" },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "要清空所有記錄嗎？清空後無法復原，但不影響裝置狀態與設定。" },
            { "稍后再说", "稍後再說" },
            { "运行日志", "記錄" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "這個檔案不是 DevicePilot 設定檔，未做任何變更。" },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "無法讀取這個檔案，未做任何變更。請檢查檔案是否被佔用或沒有讀取權限。" },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "設定檔損壞或無法辨識，已使用預設設定，原檔案已備份為 {0}。" },
            { "配置已导入并生效。", "設定已匯入並套用。" },
            { "配置已导入并生效。原配置已备份为 {0}。", "設定已匯入並套用。先前的設定已備份為 {0}。" },
            { "配置已导出。", "設定已匯出。" },
            { "（无发行说明）", "（無版本說明）" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "尚無記錄。執行與裝置操作記錄會顯示在這裡。" },
            { "刷新", "重新整理" },
            { "复制全部", "複製全部" },
            { "清空日志", "清空記錄" },
            { "打开日志文件夹", "開啟記錄資料夾" },
            { "没有匹配的设备，换个关键词试试", "沒有符合的裝置，換個關鍵字試試" },
            { "正在刷新…", "正在重新整理…" },
            { "与其他设备冲突", "與其他裝置衝突" },
            { "共 {0} 台 · 显示 {1} 台", "共 {0} 台 · 顯示 {1} 台" },
            { "切换触控板", "切換觸控板" },
            { "打开项目主页", "開啟專案主頁" },
            { "未识别到触控板", "未偵測到觸控板" },
            { "在日志中查找…", "在記錄中搜尋…" },
            { "查找", "搜尋" },
            { "显示", "顯示" },
            { "扫描失败，请重试", "掃描失敗，請再試一次" },
            { "未找到匹配内容，换个关键词试试", "找不到符合的內容，換個關鍵字試試" },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "第 {0}/{1} 處符合 · 第 {2} 行" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "末尾 512 KB 內共 {0} 行 · 記錄檔 {1} KB · 更早的記錄未顯示" },
            { "复制失败，请重试", "複製失敗，請重試" },
            { "清空日志失败，请稍后重试", "清空記錄失敗，請稍後重試" },
            { "打开日志文件夹失败，请稍后重试", "開啟記錄資料夾失敗，請稍後重試" },
            { "…（本行过长，显示时已截断）", "…（本行過長，顯示時已截斷）" },
            { "日志读取失败，请稍后重试", "記錄讀取失敗，請稍後重試" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "設定儲存失敗，變更可能未生效。建議：檢查程式所在資料夾的寫入權限。" },
            { "最近操作", "最近操作" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "尚無操作記錄。啟用或停用裝置後會顯示在這裡。" },
            { "启用", "啟用" },
            { "禁用", "停用" },
            { "成功", "成功" },
            { "失败", "失敗" },
            { "托盘", "系統匣" },
            { "设置页", "設定頁" },
            { "恢复全部", "還原全部" },
            { "外接鼠标", "外接滑鼠" },
            { "开机默认", "開機預設" },
            { "等待主键…（Esc 取消）", "等待主鍵…（Esc 取消）" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "請同時按住 Ctrl、Alt、Shift 或 Win，再按主鍵" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} 可用，按 Enter 確認（Esc 取消）" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ 與 {0} 的快速鍵衝突，請換一個組合鍵" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} 為系統保留組合鍵，無法註冊" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} 已被其他程式佔用，請換一個組合鍵" },
            { "确定", "確定" },
            { "取消", "取消" },
            { "触控板：{0}（中键或 {1} 切换）", "觸控板：{0}（中鍵或 {1} 切換）" },
            { "触控板：{0}（左键或 {1} 切换）", "觸控板：{0}（左鍵或 {1} 切換）" },
            { "触控板状态：{0} · {1}", "觸控板狀態：{0} · {1}" },
            { "{0}：{1}", "{0}：{1}" },
            { "搜索设置", "搜尋設定" },
            { "没有匹配的设置，换个关键词试试", "沒有符合的設定，換個關鍵字試試" },
            { "当前页面", "目前頁面" },
            { "当前视图", "目前檢視" },
            { "托盘图标：{0}", "系統匣圖示：{0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "輸入關鍵字搜尋設定，上下鍵選擇，Enter 開啟" },
            { "输入关键词筛选设备", "輸入關鍵字篩選裝置" },
            { "设备列表", "裝置清單" },
            { "设备类别雷达", "裝置類別雷達" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "上下鍵選擇裝置，Enter 啟用或停用所選裝置" },
            { "左右键选择类别，Enter 打开该类别", "左右鍵選擇類別，Enter 開啟該類別" },
            { "清空搜索", "清除搜尋" },
            { "选择设备", "選擇裝置" },
            { "搜索结果", "搜尋結果" },
            { "按 Ctrl+{0} 切换到此页", "按 Ctrl+{0} 切換到此頁" },
            { "电源", "電源" },
            { "插电时触控板", "接上電源時觸控板" },
            { "用电池时触控板", "使用電池時觸控板" },
            { "保持不变", "保持不變" },
            { "自动开启", "自動開啟" },
            { "自动关闭", "自動關閉" },
            { "未检测到电池，此项不可用。", "未偵測到電池，此項目無法使用。" },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "電源狀態已變更，但目前是「每次操作都確認（UAC）」模式，因此未自動操作觸控板。" },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "外接滑鼠狀態已變更，但目前是「每次操作都確認（UAC）」模式，因此未自動操作觸控板。" },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "權限被拒絕，排隊的操作已取消，不會再次顯示 UAC。" },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "另一個 DevicePilot 程式正在操作裝置，請稍後再試。" },
            { "需先启动托盘程序，才能调整类别图标。", "需啟動系統匣後才能調整類別圖示。" },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "快速鍵已儲存。目前沒有系統匣程序，啟動系統匣後將自動註冊生效。" },
            { "命令行", "命令列" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ 匯入的設定中有重複的快速鍵組合：{0}。請在「系統匣與快速鍵」中修改，否則可能無法同時生效。" },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ 快速鍵綁定已達上限（64 個），請先清空一個裝置的快速鍵再設定。" },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "快速鍵已儲存，但快速鍵總開關已關閉，開啟總開關後生效。" },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ 這個按鍵不能用作快速鍵主鍵，請換一個組合鍵" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ 設定中有重複的快速鍵組合：{0}。請在「系統匣與快速鍵」中修改，否則可能無法同時生效。" },
            { "注册失败", "註冊失敗" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "觸控板目前狀態未知。建議：右鍵圖示重新掃描裝置，或在裝置管理員中檢查驅動程式。" },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "也可以用{0}點按系統匣圖示開關觸控板；右鍵圖示可還原所有裝置。" },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "可在「裝置」頁選取裝置後點「設為目標觸控板」，或在裝置管理員中檢查驅動程式。" },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "狀態未知時，可右鍵系統匣圖示重新掃描，或在裝置管理員中檢查驅動程式。" },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "未掃描到任何裝置。點「重新整理裝置」重試，或在裝置管理員中檢查。" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "還原完成：成功 {0} 個，失敗 {1} 個。建議：檢視記錄，或在裝置管理員中手動啟用失敗的裝置。" },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "觸控板目前已開啟。按 {0} 可以關閉，右鍵圖示可還原所有裝置。" },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "系統匣圖示已隱藏，可在「系統匣與快速鍵」頁重新顯示。" },
        }; return zhTw; } }
    private static Dictionary<string,string> en;
    private static Dictionary<string,string> En
    { get { if (en == null) en = new Dictionary<string,string> {
            { "触控板", "Touchpad" },
            { "鼠标", "Mouse" },
            { "麦克风", "Microphone" },
            { "扬声器", "Speaker" },
            { "摄像头", "Camera" },
            { "音频设备", "Audio devices" },
            { "键盘（受保护）", "Keyboard (protected)" },
            { "系统/存储（受保护）", "System/Storage (protected)" },
            { "其他设备", "Other devices" },
            { "全部设备", "All devices" },
            { "系统设备", "System" },
            { "键盘", "Keyboard" },
            { "已开启", "On" },
            { "已关闭", "Off" },
            { "状态未知", "Unknown" },
            { "未发现设备", "No devices found" },
            { "部分开启（{0}/{1} 台）", "Partly on ({0} of {1})" },
            { "已启用", "Enabled" },
            { "已禁用", "Disabled" },
            { "受保护", "Protected" },
            { "可开关", "Switchable" },
            { "未知（ProblemCode={0}）", "Unknown (ProblemCode={0})" },
            { "设备无法启动（ProblemCode={0}）", "Cannot start (ProblemCode={0})" },
            { "设备正在移除（ProblemCode={0}）", "Being removed (ProblemCode={0})" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "Not present or driver not ready (ProblemCode={0})" },
            { "驱动未安装（ProblemCode={0}）", "Driver not installed (ProblemCode={0})" },
            { "设备无法正常工作（ProblemCode={0}）", "Not working properly (ProblemCode={0})" },
            { "驱动损坏或缺失（ProblemCode={0}）", "Driver corrupted or missing (ProblemCode={0})" },
            { "设备已被系统停止（ProblemCode={0}）", "Stopped by Windows (ProblemCode={0})" },
            { "设备未连接（ProblemCode={0}）", "Not connected (ProblemCode={0})" },
            { "状态读不到（ProblemCode={0}）", "State unreadable (ProblemCode={0})" },
            { "状态 {0}", "State {0}" },
            { "未知设备", "Unknown device" },
            { "未命名设备", "Unnamed device" },
            { "常规", "General" },
            { "设备", "Devices" },
            { "外观与语言", "Appearance & Language" },
            { "托盘与快捷键", "Tray & Hotkeys" },
            { "关于", "About" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "Hardware on this PC · Protected devices are view-only" },
            { "刷新设备", "Refresh devices" },
            { "雷达", "Radar" },
            { "列表", "List" },
            { "启用设备", "Enable device" },
            { "禁用设备", "Disable device" },
            { "开机默认状态", "State at startup" },
            { "保持原状态", "Keep as is" },
            { "默认开启", "On by default" },
            { "默认关闭", "Off by default" },
            { "计划任务（免 UAC）", "Scheduled task (no UAC)" },
            { "每次操作都确认（UAC）", "Prompt every time (UAC)" },
            { "点击托盘图标切换", "Tray click to toggle" },
            { "鼠标中键", "Middle mouse button" },
            { "鼠标左键", "Left mouse button" },
            { "明暗模式", "Appearance" },
            { "跟随系统", "System" },
            { "浅色", "Light" },
            { "深色", "Dark" },
            { "主题色", "Accent color" },
            { "自定义颜色", "Custom color" },
            { "选择颜色", "Choose color" },
            { "界面语言", "Interface language" },
            { "托盘图标", "Tray icons" },
            { "快捷键", "Hotkeys" },
            { "快捷键总开关", "Enable hotkeys" },
            { "为设备单独设置快捷键", "Per-device hotkey" },
            { "设置快捷键", "Set hotkey" },
            { "清空", "Clear" },
            { "启用此设备快捷键", "Enable hotkey for this device" },
            { "全局生效", "Global" },
            { "请先选择可以开关的设备。", "Select a device you can toggle first." },
            { "按下组合键（Esc 取消）", "Press a key combination (Esc to cancel)" },
            { "版本 {0}", "Version {0}" },
            { "设备开关与快捷键管理", "Device switches & hotkey manager" },
            { "支持与维护", "Support & maintenance" },
            { "设备管理器", "Device Manager" },
            { "查看日志", "View log" },
            { "设备名称", "Device name" },
            { "类别", "Category" },
            { "状态", "State" },
            { "保护", "Protection" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "No devices in this category. Switch to “All devices” to see everything." },
            { "{0}\r\n{1} 台", "{0}\r\n{1}" },
            { "本机设备", "This PC" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "Touchpad: detecting…" },
            { "开启触控板", "Turn touchpad on" },
            { "关闭触控板", "Turn touchpad off" },
            { "设置…", "Settings…" },
            { "重新扫描设备", "Rescan devices" },
            { "打开设备管理器", "Open Device Manager" },
            { "隐藏托盘图标", "Hide tray icon" },
            { "退出", "Exit" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "Detected device: {0}" },
            { "设备扫描已完成。", "Device scan complete." },
            { "{0}状态：{1}", "{0}: {1}" },
            { "开启{0}", "Turn {0} on" },
            { "关闭{0}", "Turn {0} off" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "Device operation failed or was cancelled. Check the log, or verify the state in Device Manager." },
            { "触控板状态：正在操作…", "Touchpad: working…" },
            { "触控板：正在操作…", "Touchpad: working…" },
            { "触控板：未识别", "Touchpad: not detected" },
            { "触控板：{0}（中键单击切换）", "Touchpad: {0} (middle-click to toggle)" },
            { "触控板状态：未识别", "Touchpad: not detected" },
            { "触控板状态：{0}", "Touchpad: {0}" },
            { "触控板{0}", "Touchpad {0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "The touchpad is off. Middle-click the icon or press {0} to turn it on." },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "The touchpad is on. Middle-click the icon or press {0} to turn it off; right-click to restore all devices." },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "The touchpad is set to turn on at startup, but “Prompt every time (UAC)” mode kept it from changing automatically. Middle-click the icon to do it now." },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "The touchpad is set to turn off at startup, but “Prompt every time (UAC)” mode kept it from changing automatically. Middle-click the icon to do it now." },
            { "出错：{0}。建议：查看日志后重试。", "Error: {0}. Check the log and try again." },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}: current state unknown. Right-click the icon to rescan, or choose the device in Settings." },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "Touchpad state unknown (ProblemCode={0}); operation cancelled. Right-click to rescan, or check the driver in Device Manager." },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "Permission denied; operation cancelled. Current state: {0}. Run Install-Exe.cmd again, or change the permission mode in Settings." },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "Operation failed; see the log for details. Current state: {0}. Right-click to view the log, or recover manually in Device Manager." },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "The device disappeared or its driver reloaded during the operation; current state unknown. Right-click to rescan, or check Device Manager." },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "Couldn't confirm the result; it may still be in progress. Actual state: {0}. Wait a moment and check the icon, or view the log." },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "Touchpad not found. The driver may not be loaded yet, or the device was removed by the system. Right-click the icon to rescan, select the touchpad manually on the “Devices” page in Settings, or check the driver in Device Manager." },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "More than one possible touchpad was found, so nothing was changed. Choose the touchpad in Settings." },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "The touchpad you chose manually isn't visible right now. Your choice was kept and nothing was switched automatically. Reconnect it, or choose the touchpad again in Settings." },
            { "安装成功", "Installed" },
            { "卸载成功", "Uninstalled" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "Start-at-sign-in couldn't be written, so the tray icon won't start automatically after a restart.\r\nCheck registry permissions and run the installer again, or turn on start-at-sign-in in Settings." },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "Installation finished, but the tray program couldn't start.\r\nDouble-click DevicePilot.exe to start it manually." },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "The tray icon selection could not be saved, so the previous icons will return after a restart.\r\nCheck write permission for the program folder, then run the installer again or adjust it in Settings." },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "Start-at-sign-in couldn't be removed, so the tray icon will still start after a restart.\r\nTurn it off in Settings, or disable TouchpadTray on Task Manager's Startup page." },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "The scheduled tasks weren't deleted (was UAC cancelled?).\r\nDelete the three Dell-G15-Touchpad-* tasks in Task Scheduler." },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "The device scan failed or timed out; the list was not updated. Click “Refresh devices” to try again, and check the log if it keeps failing." },
            { "设备扫描", "Device scan" },
            { "请先选择设备。", "Select a device first." },
            { "设备管理", "Device management" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "This is a keyboard, disk, or critical system device, so DevicePilot can only show it — it can't be disabled here." },
            { "设备保护", "Device protection" },
            { "设备已经处于启用状态。", "The device is already enabled." },
            { "设备已经处于禁用状态。", "The device is already disabled." },
            { "确定要启用此设备吗？\r\n{0}", "Enable this device?\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "Disable this device?\r\n{0}\r\nYou can enable it again at any time." },
            { "确认设备操作", "Confirm device action" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "The operation failed or was cancelled. Make sure you have administrator permission and that this device supports it." },
            { "开机自启", "Start at sign-in" },
            { "外接鼠标时自动禁用触控板", "Turn off touchpad when a mouse is connected" },
            { "操作进行中，请稍候。", "Working… please wait." },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "Device state is unknown (ProblemCode={0}); operation cancelled. Check the driver in Device Manager." },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "Could not change the start-at-logon setting; nothing was changed. Check registry permissions and try again." },
            { "操作进行中，请稍候再退出。", "Working… please wait before quitting." },
            { "操作已完成，设备状态已确认。", "Done. Device state confirmed." },
            { "设备已启用：{0}", "Device enabled: {0}" },
            { "设备已禁用：{0}", "Device disabled: {0}" },
            { "触控板：{0}（左键单击切换）", "Touchpad: {0} (left-click to toggle)" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "Touchpad is off. Left-click the icon or press {0} to turn it on." },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "The touchpad is currently disabled. Open Settings or use “Restore all devices” to enable it." },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "The touchpad is on. Left-click the icon or press {0} to turn it off; right-click to restore all devices." },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "The scheduled tasks weren't registered (was UAC cancelled?).\r\nToggling will fail in scheduled-task mode. Run the installer again and click Yes, or switch to “Prompt every time (UAC)” in Settings." },
            { "设为目标触控板", "Use as touchpad" },
            { "已设为目标触控板。", "Now using this as the touchpad." },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "Hotkey registration failed; another app may already use it. Choose a different combination and try again." },
            { "权限模式（仅触控板）", "Permission mode (touchpad only)" },
            { "选择托盘图标", "Choose Tray Icons" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "Choose which device icons appear in the system tray (you can change this later in Settings):" },
            { "确定并安装", "Install" },
            { "保持当前配置", "Keep current settings" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "DevicePilot config (*.ini)|*.ini|All files (*.*)|*.*" },
            { "仅设置窗口内", "Settings window only" },
            { "全局", "Global" },
            { "共 {0} 行 · 日志文件 {1} KB", "{0} lines · log file {1} KB" },
            { "发现新版本 {0}", "Version {0} available" },
            { "导入失败，现有配置未更改：{0}", "Import failed, current settings unchanged: {0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "Importing replaces your current settings (they're backed up first, and you can restore them later by importing the backup). Imported automation rules and hotkeys take effect immediately. Continue?" },
            { "导入配置", "Import settings" },
            { "导出失败：{0}", "Export failed: {0}" },
            { "导出配置", "Export settings" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "No hotkeys set. Choose a device above and set one; it will appear here." },
            { "已停用", "Disabled" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "Copied to clipboard (device IDs and user paths masked)" },
            { "已是最新版本（{0}）。", "You are on the latest version ({0})." },
            { "已设置的快捷键", "Assigned hotkeys" },
            { "当前版本 {0}", "Current version {0}" },
            { "恢复全部设备", "Restore all devices" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "Restored {0}, failed {1}." },
            { "打开下载页", "Open download page" },
            { "搜索设备…", "Search devices…" },
            { "检查更新", "Check for updates" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "Couldn't check for updates — GitHub may be unreachable. Try again later, or open the project page." },
            { "正在检查…", "Checking…" },
            { "没有被禁用的设备，无需恢复。", "No devices are disabled. Nothing to restore." },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "Clear the whole log? This can't be undone, but device states and settings are not affected." },
            { "稍后再说", "Later" },
            { "运行日志", "Log" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "This isn't a DevicePilot settings file. Nothing was changed." },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "Couldn't read this file. Nothing was changed. Check whether it's in use or you don't have permission to read it." },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "The settings file was damaged or unrecognizable, so default settings are in use. The original file was backed up as {0}." },
            { "配置已导入并生效。", "Settings imported and applied." },
            { "配置已导入并生效。原配置已备份为 {0}。", "Settings imported and applied. Previous settings backed up as {0}." },
            { "配置已导出。", "Settings exported." },
            { "（无发行说明）", "(No release notes)" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "The log is empty. Activity and device actions will appear here." },
            { "刷新", "Refresh" },
            { "复制全部", "Copy all" },
            { "清空日志", "Clear log" },
            { "打开日志文件夹", "Open log folder" },
            { "没有匹配的设备，换个关键词试试", "No matching devices. Try a different search." },
            { "正在刷新…", "Refreshing…" },
            { "与其他设备冲突", "Conflicts with another device" },
            { "共 {0} 台 · 显示 {1} 台", "{0} devices · showing {1}" },
            { "切换触控板", "Toggle touchpad" },
            { "打开项目主页", "Open project page" },
            { "未识别到触控板", "Touchpad not detected" },
            { "在日志中查找…", "Find in log…" },
            { "查找", "Find" },
            { "显示", "Display" },
            { "扫描失败，请重试", "Scan failed, please try again" },
            { "未找到匹配内容，换个关键词试试", "No matches found. Try a different search." },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "Match {0} of {1} · line {2}" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "Last 512 KB: {0} lines · log file {1} KB · earlier log not shown" },
            { "复制失败，请重试", "Copy failed; please try again" },
            { "清空日志失败，请稍后重试", "Couldn't clear the log; try again later" },
            { "打开日志文件夹失败，请稍后重试", "Couldn't open the log folder; try again later" },
            { "…（本行过长，显示时已截断）", "… (line too long; truncated for display)" },
            { "日志读取失败，请稍后重试", "Couldn't read the log; try again later" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "Failed to save settings; changes may not take effect. Check write permission for the program folder." },
            { "最近操作", "Recent activity" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "No activity yet. Device on/off actions will appear here." },
            { "启用", "Enable" },
            { "禁用", "Disable" },
            { "成功", "Succeeded" },
            { "失败", "Failed" },
            { "托盘", "Tray" },
            { "设置页", "Settings" },
            { "恢复全部", "Restore all" },
            { "外接鼠标", "External mouse" },
            { "开机默认", "Startup default" },
            { "等待主键…（Esc 取消）", "Waiting for the main key… (Esc to cancel)" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Hold Ctrl, Alt, Shift or Win, then press the main key" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} is available — press Enter to confirm (Esc to cancel)" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ Conflicts with the hotkey for {0}; choose another combination" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} is reserved by Windows and cannot be registered" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} is already used by another app; choose another combination" },
            { "确定", "OK" },
            { "取消", "Cancel" },
            { "触控板：{0}（中键或 {1} 切换）", "Touchpad: {0} (middle-click or {1})" },
            { "触控板：{0}（左键或 {1} 切换）", "Touchpad: {0} (left-click or {1})" },
            { "触控板状态：{0} · {1}", "Touchpad: {0} · {1}" },
            { "{0}：{1}", "{0}: {1}" },
            { "搜索设置", "Search settings" },
            { "没有匹配的设置，换个关键词试试", "No matching settings. Try a different search." },
            { "当前页面", "Current page" },
            { "当前视图", "Current view" },
            { "托盘图标：{0}", "Tray icon: {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "Type to search settings. Use Up and Down to choose, Enter to open." },
            { "输入关键词筛选设备", "Type to filter devices" },
            { "设备列表", "Device list" },
            { "设备类别雷达", "Device category radar" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "Use Up and Down to choose a device. Press Enter to enable or disable it." },
            { "左右键选择类别，Enter 打开该类别", "Use Left and Right to choose a category. Press Enter to open it." },
            { "清空搜索", "Clear search" },
            { "选择设备", "Choose a device" },
            { "搜索结果", "Search results" },
            { "按 Ctrl+{0} 切换到此页", "Press Ctrl+{0} to switch to this page" },
            { "电源", "Power" },
            { "插电时触控板", "Touchpad when plugged in" },
            { "用电池时触控板", "Touchpad on battery" },
            { "保持不变", "Keep as is" },
            { "自动开启", "Turn on automatically" },
            { "自动关闭", "Turn off automatically" },
            { "未检测到电池，此项不可用。", "No battery detected, so this option is unavailable." },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "Power source changed, but “Prompt every time (UAC)” mode kept the touchpad from changing automatically." },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "External mouse state changed, but “Prompt every time (UAC)” mode kept the touchpad from changing automatically." },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "Permission was denied, so the queued operation was cancelled and UAC will not be shown again." },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "Another DevicePilot process is operating a device. Please try again shortly." },
            { "需先启动托盘程序，才能调整类别图标。", "Start the tray app before changing category icons." },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "Hotkey saved. No tray process is running; it will be registered when the tray starts." },
            { "命令行", "Command line" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ The imported settings contain duplicate hotkey combinations: {0}. Change them under “Tray & Hotkeys”, or they may not all work." },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ The hotkey limit (64) has been reached. Clear one device's hotkey before setting another." },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "Hotkey saved, but the master hotkey switch is off. Turn it on for the hotkey to take effect." },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ This key cannot be used as the main hotkey key; choose another combination" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ The settings contain duplicate hotkey combinations: {0}. Change them under “Tray & Hotkeys”, or they may not all work." },
            { "注册失败", "Registration failed" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "The touchpad state is unknown. Right-click the icon to rescan devices, or check the driver in Device Manager." },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "You can also toggle the touchpad by clicking the tray icon with the {0}; right-click the icon to restore all devices." },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "Select a device on the “Devices” page and click “Use as touchpad”, or check the driver in Device Manager." },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "When the state is unknown, right-click the tray icon to rescan, or check the driver in Device Manager." },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "No devices were found. Click “Refresh devices” to try again, or check Device Manager." },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "Restored {0}, failed {1}. Check the log, or enable the failed devices manually in Device Manager." },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "The touchpad is on. Press {0} to turn it off; right-click the icon to restore all devices." },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "The tray icon is hidden. You can show it again on the “Tray & Hotkeys” page." },
        }; return en; } }
    private static Dictionary<string,string> ja;
    private static Dictionary<string,string> Ja
    { get { if (ja == null) ja = new Dictionary<string,string> {
            { "触控板", "タッチパッド" },
            { "鼠标", "マウス" },
            { "麦克风", "マイク" },
            { "扬声器", "スピーカー" },
            { "摄像头", "カメラ" },
            { "音频设备", "オーディオデバイス" },
            { "键盘（受保护）", "キーボード（保護対象）" },
            { "系统/存储（受保护）", "システム/ストレージ（保護対象）" },
            { "其他设备", "その他のデバイス" },
            { "全部设备", "すべてのデバイス" },
            { "系统设备", "システム" },
            { "键盘", "キーボード" },
            { "已开启", "オン" },
            { "已关闭", "オフ" },
            { "状态未知", "状態不明" },
            { "未发现设备", "デバイスが見つかりません" },
            { "部分开启（{0}/{1} 台）", "一部オン（{0}/{1} 台）" },
            { "已启用", "有効" },
            { "已禁用", "無効" },
            { "受保护", "保護対象" },
            { "可开关", "切替可能" },
            { "未知（ProblemCode={0}）", "不明（ProblemCode={0}）" },
            { "设备无法启动（ProblemCode={0}）", "起動できません（ProblemCode={0}）" },
            { "设备正在移除（ProblemCode={0}）", "取り外し中（ProblemCode={0}）" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "存在しないかドライバー未準備（ProblemCode={0}）" },
            { "驱动未安装（ProblemCode={0}）", "ドライバー未インストール（ProblemCode={0}）" },
            { "设备无法正常工作（ProblemCode={0}）", "正常に動作していません（ProblemCode={0}）" },
            { "驱动损坏或缺失（ProblemCode={0}）", "ドライバー破損または不足（ProblemCode={0}）" },
            { "设备已被系统停止（ProblemCode={0}）", "Windows により停止（ProblemCode={0}）" },
            { "设备未连接（ProblemCode={0}）", "未接続（ProblemCode={0}）" },
            { "状态读不到（ProblemCode={0}）", "状態を読み取れません（ProblemCode={0}）" },
            { "状态 {0}", "状態 {0}" },
            { "未知设备", "不明なデバイス" },
            { "未命名设备", "名前のないデバイス" },
            { "常规", "一般" },
            { "设备", "デバイス" },
            { "外观与语言", "外観と言語" },
            { "托盘与快捷键", "トレイとホットキー" },
            { "关于", "アプリ情報" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "この PC のハードウェア一覧 · 保護対象のデバイスは表示のみ" },
            { "刷新设备", "デバイスを更新" },
            { "雷达", "レーダー" },
            { "列表", "リスト" },
            { "启用设备", "デバイスを有効化" },
            { "禁用设备", "デバイスを無効化" },
            { "开机默认状态", "起動時の状態" },
            { "保持原状态", "現在の状態を維持" },
            { "默认开启", "既定でオン" },
            { "默认关闭", "既定でオフ" },
            { "计划任务（免 UAC）", "タスク スケジューラ（UAC なし）" },
            { "每次操作都确认（UAC）", "毎回確認する（UAC）" },
            { "点击托盘图标切换", "トレイクリックで切替" },
            { "鼠标中键", "マウス中ボタン" },
            { "鼠标左键", "マウス左ボタン" },
            { "明暗模式", "外観モード" },
            { "跟随系统", "システムに従う" },
            { "浅色", "ライト" },
            { "深色", "ダーク" },
            { "主题色", "アクセントカラー" },
            { "自定义颜色", "カスタムカラー" },
            { "选择颜色", "色を選択" },
            { "界面语言", "表示言語" },
            { "托盘图标", "トレイアイコン" },
            { "快捷键", "ホットキー" },
            { "快捷键总开关", "ホットキーを有効化" },
            { "为设备单独设置快捷键", "デバイスごとのホットキー" },
            { "设置快捷键", "ホットキーを設定" },
            { "清空", "クリア" },
            { "启用此设备快捷键", "このホットキーを有効化" },
            { "全局生效", "グローバル" },
            { "请先选择可以开关的设备。", "切替可能なデバイスを先に選択してください。" },
            { "按下组合键（Esc 取消）", "キーの組み合わせを押してください（Esc でキャンセル）" },
            { "版本 {0}", "バージョン {0}" },
            { "设备开关与快捷键管理", "デバイス切替とホットキー管理" },
            { "支持与维护", "サポートとメンテナンス" },
            { "设备管理器", "デバイス マネージャー" },
            { "查看日志", "ログを表示" },
            { "设备名称", "デバイス名" },
            { "类别", "カテゴリ" },
            { "状态", "状態" },
            { "保护", "保護" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "このカテゴリにデバイスはありません。「すべてのデバイス」で全体を表示できます。" },
            { "{0}\r\n{1} 台", "{0}\r\n{1} 台" },
            { "本机设备", "この PC" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "タッチパッド：検出中…" },
            { "开启触控板", "タッチパッドをオンにする" },
            { "关闭触控板", "タッチパッドをオフにする" },
            { "设置…", "設定…" },
            { "重新扫描设备", "デバイスを再スキャン" },
            { "打开设备管理器", "デバイス マネージャーを開く" },
            { "隐藏托盘图标", "トレイアイコンを非表示" },
            { "退出", "終了" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "検出されたデバイス：{0}" },
            { "设备扫描已完成。", "デバイススキャンが完了しました。" },
            { "{0}状态：{1}", "{0}：{1}" },
            { "开启{0}", "{0}をオンにする" },
            { "关闭{0}", "{0}をオフにする" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "デバイス操作に失敗したか、キャンセルされました。ログを確認するか、デバイス マネージャーで状態を確認してください。" },
            { "触控板状态：正在操作…", "タッチパッド：操作中…" },
            { "触控板：正在操作…", "タッチパッド：操作中…" },
            { "触控板：未识别", "タッチパッド：未検出" },
            { "触控板：{0}（中键单击切换）", "タッチパッド：{0}（中クリックで切替）" },
            { "触控板状态：未识别", "タッチパッド：未検出" },
            { "触控板状态：{0}", "タッチパッド：{0}" },
            { "触控板{0}", "タッチパッド{0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "タッチパッドは現在オフです。アイコンを中クリックするか {0} を押すとオンになります。" },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "タッチパッドは現在オンです。中クリックまたは {0} でオフにでき、右クリックで全デバイスを復元できます。" },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "起動時にタッチパッドをオンにする設定ですが、「毎回確認する（UAC）」モードのため自動実行されませんでした。アイコンを中クリックしてください。" },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "起動時にタッチパッドをオフにする設定ですが、「毎回確認する（UAC）」モードのため自動実行されませんでした。アイコンを中クリックしてください。" },
            { "出错：{0}。建议：查看日志后重试。", "エラー：{0}。ログを確認して再試行してください。" },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}：現在の状態は不明です。アイコンを右クリックして再スキャンするか、設定で手動選択してください。" },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "タッチパッドの状態が不明です（ProblemCode={0}）。操作をキャンセルしました。右クリックで再スキャンするか、デバイス マネージャーでドライバーを確認してください。" },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "権限が不足しています。操作をキャンセルしました。現在の状態：{0}。Install-Exe.cmd を再実行するか、設定で権限モードを変更してください。" },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "操作に失敗しました。詳細はログを確認してください。現在の状態：{0}。右クリックでログを確認するか、デバイス マネージャーで手動で復元してください。" },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "操作中にデバイスが消えたかドライバーが再読み込みされました。現在の状態は不明です。右クリックで再スキャンするか、デバイス マネージャーを確認してください。" },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "結果を確認できませんでした。処理中の可能性があります。実際の状態：{0}。少し待ってアイコンを確認するか、ログを確認してください。" },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "タッチパッドが見つかりません。ドライバーがまだ読み込まれていないか、デバイスがシステムから削除された可能性があります。アイコンを右クリックして再スキャンするか、設定の「デバイス」ページで手動選択するか、デバイス マネージャーでドライバーを確認してください。" },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "タッチパッドの候補が複数見つかり、対象を特定できないため操作をキャンセルしました。設定で対象デバイスを手動選択してください。" },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "手動で選択したタッチパッドが現在見つかりません。選択は保持され、自動切替は行われていません。再接続するか、設定で対象を選び直してください。" },
            { "安装成功", "インストール完了" },
            { "卸载成功", "アンインストール完了" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "自動起動を書き込めなかったため、再起動後にトレイアイコンが自動で起動しません。\r\nレジストリの権限を確認してインストールを再実行するか、設定で自動起動をオンにしてください。" },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "インストールは完了しましたが、トレイプログラムを起動できませんでした。\r\nDevicePilot.exe をダブルクリックして手動で起動してください。" },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "トレイアイコンの選択を保存できませんでした。再起動後は元のアイコン表示に戻ります。\r\nプログラムフォルダーの書き込み権限を確認して、インストーラーを再実行するか設定で調整してください。" },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "自動起動を削除できなかったため、再起動後もトレイアイコンが自動で起動します。\r\n設定で自動起動をオフにするか、タスク マネージャーの「スタートアップ」で TouchpadTray を無効にしてください。" },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "タスクが削除されませんでした（UAC がキャンセルされた可能性）。\r\nタスク スケジューラで Dell-G15-Touchpad-* の3つのタスクを手動で削除してください。" },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "デバイスのスキャンに失敗したか、タイムアウトしました。リストは更新されていません。「デバイスを更新」で再試行し、繰り返し失敗する場合はログを確認してください。" },
            { "设备扫描", "デバイススキャン" },
            { "请先选择设备。", "デバイスを先に選択してください。" },
            { "设备管理", "デバイス管理" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "これはキーボード、ディスク、または重要なシステムデバイスです。DevicePilot では表示のみで、無効化はできません。" },
            { "设备保护", "デバイス保護" },
            { "设备已经处于启用状态。", "デバイスはすでに有効です。" },
            { "设备已经处于禁用状态。", "デバイスはすでに無効です。" },
            { "确定要启用此设备吗？\r\n{0}", "このデバイスを有効化しますか？\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "このデバイスを無効化しますか？\r\n{0}\r\nいつでも再度有効化できます。" },
            { "确认设备操作", "操作の確認" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "操作に失敗したか、キャンセルされました。管理者権限と、デバイスがこの操作に対応しているか確認してください。" },
            { "开机自启", "サインイン時に起動" },
            { "外接鼠标时自动禁用触控板", "外部マウス接続時にタッチパッドを無効化" },
            { "操作进行中，请稍候。", "操作中です。お待ちください。" },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "デバイスの状態が不明です（ProblemCode={0}）。操作をキャンセルしました。デバイス マネージャーでドライバーを確認してください。" },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "ログオン時の自動起動を設定できませんでした。変更は行われていません。レジストリのアクセス許可を確認して再試行してください。" },
            { "操作进行中，请稍候再退出。", "操作中です。終了する前に少しお待ちください。" },
            { "操作已完成，设备状态已确认。", "完了しました。デバイス状態を確認しました。" },
            { "设备已启用：{0}", "デバイスを有効化しました：{0}" },
            { "设备已禁用：{0}", "デバイスを無効化しました：{0}" },
            { "触控板：{0}（左键单击切换）", "タッチパッド：{0}（左クリックで切替）" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "タッチパッドはオフです。アイコンを左クリックするか {0} を押すとオンになります。" },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "タッチパッドは現在無効になっています。設定を開くか「すべてのデバイスを復元」で有効にできます。" },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "タッチパッドは現在オンです。左クリックまたは {0} でオフにでき、右クリックで全デバイスを復元できます。" },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "タスクが登録されませんでした（UAC キャンセル？）。\r\nタスクモードでは切替に失敗します。インストールを再実行して UAC で「はい」を選ぶか、設定で「毎回確認する（UAC）」モードに切り替えてください。" },
            { "设为目标触控板", "操作対象に設定" },
            { "已设为目标触控板。", "操作対象に設定しました。" },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "ホットキーの登録に失敗しました。他のアプリで使用中の可能性があります。別の組み合わせで再試行してください。" },
            { "权限模式（仅触控板）", "権限モード（タッチパッドのみ）" },
            { "选择托盘图标", "トレイアイコンを選択" },
            { "确定并安装", "インストール" },
            { "保持当前配置", "現在の設定を保持" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "DevicePilot 設定 (*.ini)|*.ini|すべてのファイル (*.*)|*.*" },
            { "仅设置窗口内", "設定ウィンドウ内のみ" },
            { "全局", "グローバル" },
            { "共 {0} 行 · 日志文件 {1} KB", "全 {0} 行 · ログファイル {1} KB" },
            { "发现新版本 {0}", "バージョン {0} が利用可能です" },
            { "导入失败，现有配置未更改：{0}", "インポートに失敗しました。現在の設定は変更されていません：{0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "インポートすると現在の設定が上書きされます（先に自動バックアップされ、後でバックアップをインポートして戻せます）。インポートした自動化ルールとホットキーはすぐに有効になります。続けますか？" },
            { "导入配置", "設定をインポート" },
            { "导出失败：{0}", "エクスポートに失敗しました：{0}" },
            { "导出配置", "設定をエクスポート" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "ホットキーは未設定です。上でデバイスを選んで設定すると、ここに表示されます。" },
            { "已停用", "無効" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "クリップボードにコピーしました（デバイス ID とユーザーパスはマスク済み）" },
            { "已是最新版本（{0}）。", "最新バージョン（{0}）です。" },
            { "已设置的快捷键", "設定済みのホットキー" },
            { "当前版本 {0}", "現在のバージョン {0}" },
            { "恢复全部设备", "すべてのデバイスを復元" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "復元完了：成功 {0} 件、失敗 {1} 件。" },
            { "打开下载页", "ダウンロードページを開く" },
            { "搜索设备…", "デバイスを検索…" },
            { "检查更新", "アップデートを確認" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "アップデートの確認に失敗しました。GitHub に接続できない可能性があります。後でもう一度試すか、プロジェクトページを手動で開いてください。" },
            { "正在检查…", "確認中…" },
            { "没有被禁用的设备，无需恢复。", "無効なデバイスはありません。復元は不要です。" },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "ログをすべて消去しますか？取り消せませんが、デバイスの状態や設定には影響しません。" },
            { "稍后再说", "後で" },
            { "运行日志", "ログ" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "このファイルは DevicePilot の設定ではありません。何も変更されていません。" },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "このファイルを読み取れませんでした。何も変更されていません。ファイルが使用中か、読み取り権限があるか確認してください。" },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "設定ファイルが破損しているか認識できないため、既定の設定を使用しています。元のファイルは {0} にバックアップされました。" },
            { "配置已导入并生效。", "設定をインポートし、適用しました。" },
            { "配置已导入并生效。原配置已备份为 {0}。", "設定をインポートし、適用しました。以前の設定は {0} にバックアップされました。" },
            { "配置已导出。", "設定をエクスポートしました。" },
            { "（无发行说明）", "（リリースノートなし）" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "ログは空です。実行記録とデバイス操作がここに表示されます。" },
            { "刷新", "更新" },
            { "复制全部", "すべてコピー" },
            { "清空日志", "ログを消去" },
            { "打开日志文件夹", "ログフォルダーを開く" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "トレイに表示するデバイスアイコンを選択してください（複数選択可。後で設定から変更できます）：" },
            { "没有匹配的设备，换个关键词试试", "一致するデバイスがありません。別のキーワードで検索してください。" },
            { "正在刷新…", "更新中…" },
            { "与其他设备冲突", "他のデバイスと競合" },
            { "共 {0} 台 · 显示 {1} 台", "{0} 台 · {1} 台を表示中" },
            { "切换触控板", "タッチパッドを切り替え" },
            { "打开项目主页", "プロジェクトページを開く" },
            { "未识别到触控板", "タッチパッド未検出" },
            { "在日志中查找…", "ログ内を検索…" },
            { "查找", "検索" },
            { "显示", "表示" },
            { "扫描失败，请重试", "スキャンに失敗しました。もう一度お試しください" },
            { "未找到匹配内容，换个关键词试试", "一致する内容が見つかりません。別のキーワードで検索してください。" },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "{0}/{1} 件目の一致 · {2} 行目" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "末尾 512 KB 内に {0} 行 · ログファイル {1} KB · それ以前は非表示" },
            { "复制失败，请重试", "コピーに失敗しました。もう一度お試しください" },
            { "清空日志失败，请稍后重试", "ログを消去できませんでした。しばらくしてからお試しください" },
            { "打开日志文件夹失败，请稍后重试", "ログフォルダーを開けませんでした。しばらくしてからお試しください" },
            { "…（本行过长，显示时已截断）", "…（行が長すぎるため表示時に切り捨て）" },
            { "日志读取失败，请稍后重试", "ログを読み取れませんでした。しばらくしてからお試しください" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "設定の保存に失敗しました。変更が適用されていない可能性があります。プログラムフォルダーの書き込み権限を確認してください。" },
            { "最近操作", "最近の操作" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "まだ操作記録がありません。デバイスの有効化・無効化がここに表示されます。" },
            { "启用", "有効化" },
            { "禁用", "無効化" },
            { "成功", "成功" },
            { "失败", "失敗" },
            { "托盘", "トレイ" },
            { "设置页", "設定" },
            { "恢复全部", "すべて復元" },
            { "外接鼠标", "外部マウス" },
            { "开机默认", "起動時の既定" },
            { "等待主键…（Esc 取消）", "メインキーを待っています…（Esc でキャンセル）" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Ctrl、Alt、Shift、Win のいずれかを押しながらメインキーを押してください" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} は使用できます。Enter で確定（Esc でキャンセル）" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ {0} のホットキーと競合しています。別の組み合わせを選んでください" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} は Windows の予約キーで登録できません" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} は他のアプリで使用中です。別の組み合わせを選んでください" },
            { "确定", "OK" },
            { "取消", "キャンセル" },
            { "触控板：{0}（中键或 {1} 切换）", "タッチパッド：{0}（中クリックまたは {1}）" },
            { "触控板：{0}（左键或 {1} 切换）", "タッチパッド：{0}（左クリックまたは {1}）" },
            { "触控板状态：{0} · {1}", "タッチパッド：{0} · {1}" },
            { "{0}：{1}", "{0}：{1}" },
            { "搜索设置", "設定を検索" },
            { "没有匹配的设置，换个关键词试试", "一致する設定がありません。別のキーワードで検索してください。" },
            { "当前页面", "現在のページ" },
            { "当前视图", "現在の表示" },
            { "托盘图标：{0}", "トレイアイコン: {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "キーワードで設定を検索。上下キーで選び、Enter で開きます" },
            { "输入关键词筛选设备", "キーワードでデバイスを絞り込み" },
            { "设备列表", "デバイス一覧" },
            { "设备类别雷达", "デバイスカテゴリレーダー" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "上下キーでデバイスを選び、Enter で有効/無効を切り替えます" },
            { "左右键选择类别，Enter 打开该类别", "左右キーでカテゴリを選び、Enter で開きます" },
            { "清空搜索", "検索をクリア" },
            { "选择设备", "デバイスを選択" },
            { "搜索结果", "検索結果" },
            { "按 Ctrl+{0} 切换到此页", "Ctrl+{0} でこのページに切り替え" },
            { "电源", "電源" },
            { "插电时触控板", "AC電源接続時のタッチパッド" },
            { "用电池时触控板", "バッテリー使用時のタッチパッド" },
            { "保持不变", "変更しない" },
            { "自动开启", "自動でオン" },
            { "自动关闭", "自動でオフ" },
            { "未检测到电池，此项不可用。", "バッテリーが検出されないため、この項目は使えません。" },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "電源状態が変わりましたが、「毎回確認する（UAC）」モードのため、タッチパッドは自動で変更されていません。" },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "外付けマウスの状態が変わりましたが、「毎回確認する（UAC）」モードのため、タッチパッドは自動で変更されていません。" },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "権限が拒否されたため、待機中の操作はキャンセルされ、UAC は再度表示されません。" },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "別の DevicePilot プロセスがデバイスを操作中です。少し待ってから再試行してください。" },
            { "需先启动托盘程序，才能调整类别图标。", "カテゴリアイコンを変更するには、まずトレイを起動してください。" },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "ホットキーを保存しました。トレイが起動していないため、起動時に自動登録されます。" },
            { "命令行", "コマンドライン" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ インポートした設定に重複するホットキーがあります：{0}。「トレイとホットキー」で変更しないと、すべて有効にならない場合があります。" },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ ホットキーの上限（64 個）に達しました。別のデバイスのホットキーを消去してから設定してください。" },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "ホットキーを保存しましたが、マスタースイッチがオフです。オンにすると有効になります。" },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ このキーはホットキーの主キーに使えません。別の組み合わせを選んでください" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ 設定に重複するホットキーがあります：{0}。「トレイとホットキー」で変更しないと、すべて有効にならない場合があります。" },
            { "注册失败", "登録失敗" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "タッチパッドの状態が不明です。アイコンを右クリックして再スキャンするか、デバイス マネージャーでドライバーを確認してください。" },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "{0}でトレイアイコンをクリックしてもタッチパッドを切り替えられます。右クリックで全デバイスを復元できます。" },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "「デバイス」ページでデバイスを選んで「操作対象に設定」をクリックするか、デバイス マネージャーでドライバーを確認してください。" },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "状態が不明な場合は、トレイアイコンを右クリックして再スキャンするか、デバイス マネージャーでドライバーを確認してください。" },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "デバイスが見つかりませんでした。「デバイスを更新」で再試行するか、デバイス マネージャーで確認してください。" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "復元完了：成功 {0} 件、失敗 {1} 件。ログを確認するか、デバイス マネージャーで失敗したデバイスを手動で有効化してください。" },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "タッチパッドは現在オンです。{0} でオフにでき、右クリックで全デバイスを復元できます。" },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "トレイアイコンは非表示です。「トレイとホットキー」ページで再表示できます。" },
        }; return ja; } }
    private static Dictionary<string,string> ko;
    private static Dictionary<string,string> Ko
    { get { if (ko == null) ko = new Dictionary<string,string> {
            { "触控板", "터치패드" },
            { "鼠标", "마우스" },
            { "麦克风", "마이크" },
            { "扬声器", "스피커" },
            { "摄像头", "카메라" },
            { "音频设备", "오디오 장치" },
            { "键盘（受保护）", "키보드(보호됨)" },
            { "系统/存储（受保护）", "시스템/스토리지(보호됨)" },
            { "其他设备", "기타 장치" },
            { "全部设备", "모든 장치" },
            { "系统设备", "시스템" },
            { "键盘", "키보드" },
            { "已开启", "켜짐" },
            { "已关闭", "꺼짐" },
            { "状态未知", "상태 알 수 없음" },
            { "未发现设备", "장치를 찾을 수 없음" },
            { "部分开启（{0}/{1} 台）", "일부 켜짐 ({0}/{1}대)" },
            { "已启用", "사용" },
            { "已禁用", "사용 안 함" },
            { "受保护", "보호됨" },
            { "可开关", "전환 가능" },
            { "未知（ProblemCode={0}）", "알 수 없음(ProblemCode={0})" },
            { "设备无法启动（ProblemCode={0}）", "시작할 수 없음(ProblemCode={0})" },
            { "设备正在移除（ProblemCode={0}）", "제거 중(ProblemCode={0})" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "없거나 드라이버 준비 안 됨(ProblemCode={0})" },
            { "驱动未安装（ProblemCode={0}）", "드라이버 미설치(ProblemCode={0})" },
            { "设备无法正常工作（ProblemCode={0}）", "정상 작동하지 않음(ProblemCode={0})" },
            { "驱动损坏或缺失（ProblemCode={0}）", "드라이버 손상 또는 없음(ProblemCode={0})" },
            { "设备已被系统停止（ProblemCode={0}）", "Windows가 중지함(ProblemCode={0})" },
            { "设备未连接（ProblemCode={0}）", "연결 안 됨(ProblemCode={0})" },
            { "状态读不到（ProblemCode={0}）", "상태를 읽을 수 없음(ProblemCode={0})" },
            { "状态 {0}", "상태 {0}" },
            { "未知设备", "알 수 없는 장치" },
            { "未命名设备", "이름 없는 장치" },
            { "常规", "일반" },
            { "设备", "장치" },
            { "外观与语言", "모양 및 언어" },
            { "托盘与快捷键", "트레이 및 단축키" },
            { "关于", "정보" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "로컬 하드웨어 목록 · 보호된 장치는 보기 전용" },
            { "刷新设备", "장치 새로 고침" },
            { "雷达", "레이더" },
            { "列表", "목록" },
            { "启用设备", "장치 사용" },
            { "禁用设备", "장치 사용 안 함" },
            { "开机默认状态", "시작 시 상태" },
            { "保持原状态", "현재 상태 유지" },
            { "默认开启", "기본 켜짐" },
            { "默认关闭", "기본 꺼짐" },
            { "计划任务（免 UAC）", "예약 작업(UAC 없음)" },
            { "每次操作都确认（UAC）", "매번 확인(UAC)" },
            { "点击托盘图标切换", "트레이 클릭으로 전환" },
            { "鼠标中键", "마우스 가운데 버튼" },
            { "鼠标左键", "마우스 왼쪽 버튼" },
            { "明暗模式", "모양" },
            { "跟随系统", "시스템 설정" },
            { "浅色", "밝게" },
            { "深色", "어둡게" },
            { "主题色", "강조 색상" },
            { "自定义颜色", "사용자 지정 색상" },
            { "选择颜色", "색상 선택" },
            { "界面语言", "표시 언어" },
            { "托盘图标", "트레이 아이콘" },
            { "快捷键", "단축키" },
            { "快捷键总开关", "단축키 사용" },
            { "为设备单独设置快捷键", "장치별 단축키" },
            { "设置快捷键", "단축키 설정" },
            { "清空", "지우기" },
            { "启用此设备快捷键", "이 단축키 사용" },
            { "全局生效", "전역" },
            { "请先选择可以开关的设备。", "먼저 전환 가능한 장치를 선택하세요." },
            { "按下组合键（Esc 取消）", "키 조합을 누르세요(Esc 취소)" },
            { "版本 {0}", "버전 {0}" },
            { "设备开关与快捷键管理", "장치 스위치 및 단축키 관리" },
            { "支持与维护", "지원 및 유지 관리" },
            { "设备管理器", "장치 관리자" },
            { "查看日志", "로그 보기" },
            { "设备名称", "장치 이름" },
            { "类别", "범주" },
            { "状态", "상태" },
            { "保护", "보호" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "이 범주에 장치가 없습니다. “모든 장치”로 바꾸면 전체를 볼 수 있습니다." },
            { "{0}\r\n{1} 台", "{0}\r\n{1}대" },
            { "本机设备", "이 PC" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "터치패드: 감지 중…" },
            { "开启触控板", "터치패드 켜기" },
            { "关闭触控板", "터치패드 끄기" },
            { "设置…", "설정…" },
            { "重新扫描设备", "장치 다시 검사" },
            { "打开设备管理器", "장치 관리자 열기" },
            { "隐藏托盘图标", "트레이 아이콘 숨기기" },
            { "退出", "종료" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "감지된 장치: {0}" },
            { "设备扫描已完成。", "장치 검사가 완료되었습니다." },
            { "{0}状态：{1}", "{0}: {1}" },
            { "开启{0}", "{0} 켜기" },
            { "关闭{0}", "{0} 끄기" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "장치 작업이 실패했거나 취소되었습니다. 로그를 확인하거나 장치 관리자에서 상태를 확인하세요." },
            { "触控板状态：正在操作…", "터치패드: 작업 중…" },
            { "触控板：正在操作…", "터치패드: 작업 중…" },
            { "触控板：未识别", "터치패드: 찾을 수 없음" },
            { "触控板：{0}（中键单击切换）", "터치패드: {0}(가운데 클릭으로 전환)" },
            { "触控板状态：未识别", "터치패드: 찾을 수 없음" },
            { "触控板状态：{0}", "터치패드: {0}" },
            { "触控板{0}", "터치패드 {0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "터치패드가 꺼져 있습니다. 아이콘을 가운데 클릭하거나 {0} 키를 눌러 켜세요." },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "터치패드가 현재 켜져 있습니다. 가운데 클릭하거나 {0} 키를 눌러 끌 수 있고, 우클릭하면 모든 장치를 복원할 수 있습니다." },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "시작 시 터치패드 켜기로 설정되었지만 '매번 확인(UAC)' 모드라 자동 실행되지 않았습니다. 아이콘을 가운데 클릭하세요." },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "시작 시 터치패드 끄기로 설정되었지만 '매번 확인(UAC)' 모드라 자동 실행되지 않았습니다. 아이콘을 가운데 클릭하세요." },
            { "出错：{0}。建议：查看日志后重试。", "오류: {0}. 로그를 확인하고 다시 시도하세요." },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}: 현재 상태를 알 수 없습니다. 아이콘을 우클릭해 다시 검사하거나 설정에서 수동으로 선택하세요." },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "터치패드 상태를 알 수 없습니다(ProblemCode={0}). 작업이 취소되었습니다. 우클릭해 다시 검사하거나 장치 관리자에서 드라이버를 확인하세요." },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "권한이 부족해 작업이 취소되었습니다. 현재 상태: {0}. Install-Exe.cmd를 다시 실행하거나 설정에서 권한 모드를 바꾸세요." },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "작업이 실패했습니다. 자세한 내용은 로그를 확인하세요. 현재 상태: {0}. 우클릭해 로그를 확인하거나 장치 관리자에서 수동으로 복구하세요." },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "작업 중 장치가 사라졌거나 드라이버가 다시 로드되었습니다. 현재 상태를 알 수 없습니다. 우클릭해 다시 검사하거나 장치 관리자를 확인하세요." },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "작업 결과를 확인하지 못했습니다. 아직 처리 중일 수 있습니다. 실제 상태: {0}. 잠시 기다려 아이콘을 확인하거나 로그를 확인하세요." },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "터치패드를 찾을 수 없습니다. 드라이버가 아직 로드되지 않았거나 장치가 시스템에서 제거되었을 수 있습니다. 아이콘을 우클릭해 다시 검사하거나, 설정의 “장치” 페이지에서 직접 선택하거나, 장치 관리자에서 드라이버를 확인하세요." },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "터치패드 후보가 여러 개 감지되어 대상을 정할 수 없어 작업이 취소되었습니다. 설정에서 대상 장치를 수동으로 선택하세요." },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "수동으로 선택한 터치패드가 지금 보이지 않습니다. 선택을 유지했고 자동으로 바꾸지 않았습니다. 다시 연결하거나 설정에서 대상을 다시 선택하세요." },
            { "安装成功", "설치 완료" },
            { "卸载成功", "제거 완료" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "자동 시작을 기록하지 못해 재시작 후 트레이 아이콘이 자동으로 실행되지 않습니다.\r\n레지스트리 권한을 확인하고 설치를 다시 실행하거나 설정에서 자동 시작을 켜세요." },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "설치는 완료되었지만 트레이 프로그램을 실행하지 못했습니다.\r\nDevicePilot.exe를 두 번 클릭해 수동으로 실행하세요." },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "트레이 아이콘 선택을 저장하지 못해 다시 시작하면 이전 아이콘 표시로 돌아갑니다.\r\n프로그램 폴더의 쓰기 권한을 확인한 뒤 설치 프로그램을 다시 실행하거나 설정에서 조정하세요." },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "자동 시작을 제거하지 못해 재시작 후에도 트레이 아이콘이 자동으로 실행됩니다.\r\n설정에서 자동 시작을 끄거나 작업 관리자의 '시작 프로그램'에서 TouchpadTray를 사용 안 함으로 설정하세요." },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "예약 작업이 삭제되지 않았습니다(UAC 취소?).\r\n작업 스케줄러에서 Dell-G15-Touchpad-* 작업 3개를 수동으로 삭제하세요." },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "장치 검사가 실패했거나 시간 초과되어 목록이 업데이트되지 않았습니다. “장치 새로 고침”을 눌러 다시 시도하고, 계속 실패하면 로그를 확인하세요." },
            { "设备扫描", "장치 검사" },
            { "请先选择设备。", "먼저 장치를 선택하세요." },
            { "设备管理", "장치 관리" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "키보드, 디스크 또는 핵심 시스템 장치입니다. DevicePilot에서는 보기만 가능하며 끌 수 없습니다." },
            { "设备保护", "장치 보호" },
            { "设备已经处于启用状态。", "장치가 이미 사용 상태입니다." },
            { "设备已经处于禁用状态。", "장치가 이미 사용 안 함 상태입니다." },
            { "确定要启用此设备吗？\r\n{0}", "이 장치를 사용하시겠습니까?\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "이 장치를 사용하지 않으시겠습니까?\r\n{0}\r\n언제든지 다시 사용할 수 있습니다." },
            { "确认设备操作", "장치 작업 확인" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "작업이 실패했거나 취소되었습니다. 관리자 권한과 장치가 이 작업을 지원하는지 확인하세요." },
            { "开机自启", "로그인 시 시작" },
            { "外接鼠标时自动禁用触控板", "외부 마우스 연결 시 터치패드 끄기" },
            { "操作进行中，请稍候。", "작업 중입니다. 잠시 기다려 주세요." },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "장치 상태를 알 수 없어(ProblemCode={0}) 작업을 취소했습니다. 장치 관리자에서 드라이버를 확인하세요." },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "로그온 시 자동 시작을 설정하지 못해 변경 사항이 없습니다. 레지스트리 권한을 확인하고 다시 시도하세요." },
            { "操作进行中，请稍候再退出。", "작업 중입니다. 종료하기 전에 잠시 기다려 주세요." },
            { "操作已完成，设备状态已确认。", "완료했습니다. 장치 상태를 확인했습니다." },
            { "设备已启用：{0}", "장치를 사용하도록 설정했습니다: {0}" },
            { "设备已禁用：{0}", "장치를 사용하지 않도록 설정했습니다: {0}" },
            { "触控板：{0}（左键单击切换）", "터치패드: {0}(왼쪽 클릭으로 전환)" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "터치패드가 꺼져 있습니다. 아이콘을 왼쪽 클릭하거나 {0} 키를 눌러 켜세요." },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "터치패드가 현재 비활성화되어 있습니다. 설정을 열거나 “모든 장치 복원”으로 활성화할 수 있습니다." },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "터치패드가 현재 켜져 있습니다. 왼쪽 클릭하거나 {0} 키를 눌러 끌 수 있고, 우클릭하면 모든 장치를 복원할 수 있습니다." },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "예약 작업이 등록되지 않았습니다(UAC 취소?).\r\n예약 작업 모드에서는 전환이 실패합니다. 설치를 다시 실행해 UAC에서 '예'를 클릭하거나 설정에서 '매번 확인(UAC)' 모드로 바꾸세요." },
            { "设为目标触控板", "대상 터치패드로 설정" },
            { "已设为目标触控板。", "대상 터치패드로 설정했습니다." },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "단축키 등록에 실패했습니다. 다른 앱에서 이미 사용 중일 수 있습니다. 다른 조합으로 다시 시도하세요." },
            { "权限模式（仅触控板）", "권한 모드(터치패드만)" },
            { "选择托盘图标", "트레이 아이콘 선택" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "트레이에 표시할 장치 아이콘을 선택하세요(여러 개 선택 가능, 나중에 설정에서 변경 가능):" },
            { "确定并安装", "설치" },
            { "保持当前配置", "현재 설정 유지" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "DevicePilot 설정 (*.ini)|*.ini|모든 파일 (*.*)|*.*" },
            { "仅设置窗口内", "설정 창에서만" },
            { "全局", "전역" },
            { "共 {0} 行 · 日志文件 {1} KB", "총 {0}줄 · 로그 파일 {1} KB" },
            { "发现新版本 {0}", "새 버전: {0}" },
            { "导入失败，现有配置未更改：{0}", "가져오기에 실패했습니다. 현재 설정은 변경되지 않았습니다: {0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "가져오면 현재 설정을 덮어씁니다. 현재 설정은 먼저 자동 백업되며, 나중에 백업 파일을 다시 가져와 복원할 수 있습니다. 가져온 자동화 규칙과 단축키는 즉시 적용됩니다. 계속할까요?" },
            { "导入配置", "설정 가져오기" },
            { "导出失败：{0}", "내보내기 실패: {0}" },
            { "导出配置", "설정 내보내기" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "설정된 단축키가 없습니다. 위에서 장치를 선택해 설정하면 여기에 표시됩니다." },
            { "已停用", "사용 안 함" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "클립보드에 복사했습니다(장치 ID와 사용자 경로 마스킹됨)" },
            { "已是最新版本（{0}）。", "최신 버전({0})을 사용 중입니다." },
            { "已设置的快捷键", "설정된 단축키" },
            { "当前版本 {0}", "현재 버전 {0}" },
            { "恢复全部设备", "모든 장치 복원" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "복원 완료: 성공 {0}개, 실패 {1}개." },
            { "打开下载页", "다운로드 페이지 열기" },
            { "搜索设备…", "장치 검색…" },
            { "检查更新", "업데이트 확인" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "업데이트 확인에 실패했습니다. GitHub에 연결할 수 없을 수 있습니다. 나중에 다시 시도하거나 프로젝트 페이지를 직접 열어보세요." },
            { "正在检查…", "확인 중…" },
            { "没有被禁用的设备，无需恢复。", "복원할 장치가 없습니다." },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "전체 로그를 지울까요? 되돌릴 수 없지만 장치 상태와 설정에는 영향이 없습니다." },
            { "稍后再说", "나중에" },
            { "运行日志", "로그" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "이 파일은 DevicePilot 설정 파일이 아닙니다. 아무것도 변경되지 않았습니다." },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "이 파일을 읽을 수 없습니다. 아무것도 변경되지 않았습니다. 파일이 사용 중인지 또는 읽기 권한이 있는지 확인하세요." },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "설정 파일이 손상되었거나 인식할 수 없어 기본 설정을 사용 중입니다. 원본 파일은 {0}(으)로 백업되었습니다." },
            { "配置已导入并生效。", "설정을 가져와 적용했습니다." },
            { "配置已导入并生效。原配置已备份为 {0}。", "설정을 가져와 적용했습니다. 이전 설정은 {0}에 백업되었습니다." },
            { "配置已导出。", "설정을 내보냈습니다." },
            { "（无发行说明）", "(릴리스 노트 없음)" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "로그가 비어 있습니다. 실행 및 장치 작업 기록이 여기에 표시됩니다." },
            { "刷新", "새로 고침" },
            { "复制全部", "모두 복사" },
            { "清空日志", "로그 지우기" },
            { "打开日志文件夹", "로그 폴더 열기" },
            { "没有匹配的设备，换个关键词试试", "일치하는 장치가 없습니다. 다른 키워드를 입력해 보세요." },
            { "正在刷新…", "새로 고치는 중…" },
            { "与其他设备冲突", "다른 장치와 충돌" },
            { "共 {0} 台 · 显示 {1} 台", "총 {0}대 · {1}대 표시" },
            { "切换触控板", "터치패드 전환" },
            { "打开项目主页", "프로젝트 페이지 열기" },
            { "未识别到触控板", "터치패드를 찾을 수 없음" },
            { "在日志中查找…", "로그에서 찾기…" },
            { "查找", "찾기" },
            { "显示", "표시" },
            { "扫描失败，请重试", "스캔에 실패했습니다. 다시 시도하세요" },
            { "未找到匹配内容，换个关键词试试", "일치하는 내용이 없습니다. 다른 키워드를 입력해 보세요." },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "{0}/{1}번째 일치 · {2}번째 줄" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "마지막 512 KB 내 {0}줄 · 로그 파일 {1} KB · 이전 로그는 표시되지 않음" },
            { "复制失败，请重试", "복사에 실패했습니다. 다시 시도하세요" },
            { "清空日志失败，请稍后重试", "로그를 지우지 못했습니다. 나중에 다시 시도하세요" },
            { "打开日志文件夹失败，请稍后重试", "로그 폴더를 열지 못했습니다. 나중에 다시 시도하세요" },
            { "…（本行过长，显示时已截断）", "…(줄이 너무 길어 표시 시 잘림)" },
            { "日志读取失败，请稍后重试", "로그를 읽지 못했습니다. 나중에 다시 시도하세요" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "설정을 저장하지 못했습니다. 변경 사항이 적용되지 않았을 수 있습니다. 프로그램 폴더의 쓰기 권한을 확인하세요." },
            { "最近操作", "최근 작업" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "아직 작업 기록이 없습니다. 장치 켜기/끄기 기록이 여기에 표시됩니다." },
            { "启用", "사용" },
            { "禁用", "사용 안 함" },
            { "成功", "성공" },
            { "失败", "실패" },
            { "托盘", "트레이" },
            { "设置页", "설정" },
            { "恢复全部", "모두 복원" },
            { "外接鼠标", "외장 마우스" },
            { "开机默认", "시작 기본값" },
            { "等待主键…（Esc 取消）", "기본 키 대기 중…(Esc 취소)" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Ctrl, Alt, Shift, Win 중 하나를 누른 채 기본 키를 누르세요" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} 사용 가능 — Enter로 확인(Esc 취소)" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ {0}의 단축키와 충돌합니다. 다른 조합을 선택하세요" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0}은(는) Windows 예약 조합이라 등록할 수 없습니다" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0}은(는) 다른 앱에서 사용 중입니다. 다른 조합을 선택하세요" },
            { "确定", "확인" },
            { "取消", "취소" },
            { "触控板：{0}（中键或 {1} 切换）", "터치패드: {0}(가운데 클릭 또는 {1})" },
            { "触控板：{0}（左键或 {1} 切换）", "터치패드: {0}(왼쪽 클릭 또는 {1})" },
            { "触控板状态：{0} · {1}", "터치패드: {0} · {1}" },
            { "{0}：{1}", "{0}: {1}" },
            { "搜索设置", "설정 검색" },
            { "没有匹配的设置，换个关键词试试", "일치하는 설정이 없습니다. 다른 키워드를 입력해 보세요." },
            { "当前页面", "현재 페이지" },
            { "当前视图", "현재 보기" },
            { "托盘图标：{0}", "트레이 아이콘: {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "키워드로 설정을 검색하세요. 위/아래 키로 선택하고 Enter로 엽니다" },
            { "输入关键词筛选设备", "키워드로 장치 필터링" },
            { "设备列表", "장치 목록" },
            { "设备类别雷达", "장치 범주 레이더" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "위/아래 키로 장치를 선택하고 Enter로 활성화/비활성화하세요" },
            { "左右键选择类别，Enter 打开该类别", "왼쪽/오른쪽 키로 범주를 선택하고 Enter로 여세요" },
            { "清空搜索", "검색 지우기" },
            { "选择设备", "장치 선택" },
            { "搜索结果", "검색 결과" },
            { "按 Ctrl+{0} 切换到此页", "Ctrl+{0}을(를) 눌러 이 페이지로 이동" },
            { "电源", "전원" },
            { "插电时触控板", "전원 연결 시 터치패드" },
            { "用电池时触控板", "배터리 사용 시 터치패드" },
            { "保持不变", "변경하지 않음" },
            { "自动开启", "자동으로 켜기" },
            { "自动关闭", "자동으로 끄기" },
            { "未检测到电池，此项不可用。", "배터리가 감지되지 않아 이 항목을 사용할 수 없습니다." },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "전원 상태가 바뀌었지만 ‘매번 확인(UAC)’ 모드라 터치패드를 자동으로 변경하지 않았습니다." },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "외장 마우스 상태가 바뀌었지만 ‘매번 확인(UAC)’ 모드라 터치패드를 자동으로 변경하지 않았습니다." },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "권한이 거부되어 대기 중이던 작업이 취소되었으며 UAC가 다시 표시되지 않습니다." },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "다른 DevicePilot 프로세스가 장치를 조작 중입니다. 잠시 후 다시 시도하세요." },
            { "需先启动托盘程序，才能调整类别图标。", "범주 아이콘을 변경하려면 먼저 트레이를 시작하세요." },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "단축키를 저장했습니다. 트레이가 실행 중이 아니므로, 트레이 시작 시 자동으로 등록됩니다." },
            { "命令行", "명령줄" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ 가져온 설정에 중복된 단축키 조합이 있습니다: {0}. 「트레이 및 단축키」에서 변경하지 않으면 모두 작동하지 않을 수 있습니다." },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ 단축키 한도(64개)에 도달했습니다. 다른 장치의 단축키를 지운 뒤 설정하세요." },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "단축키를 저장했지만 전체 단축키 스위치가 꺼져 있습니다. 켜면 적용됩니다." },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ 이 키는 단축키 기본 키로 사용할 수 없습니다. 다른 조합을 선택하세요" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ 설정에 중복된 단축키 조합이 있습니다: {0}. 「트레이 및 단축키」에서 변경하지 않으면 모두 작동하지 않을 수 있습니다." },
            { "注册失败", "등록 실패" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "터치패드 상태를 알 수 없습니다. 아이콘을 우클릭해 장치를 다시 검사하거나 장치 관리자에서 드라이버를 확인하세요." },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "{0}으로 트레이 아이콘을 클릭해 터치패드를 전환할 수도 있습니다. 우클릭하면 모든 장치를 복원할 수 있습니다." },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "“장치” 페이지에서 장치를 선택해 “대상 터치패드로 설정”을 클릭하거나 장치 관리자에서 드라이버를 확인하세요." },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "상태를 알 수 없을 때는 트레이 아이콘을 우클릭해 다시 검사하거나 장치 관리자에서 드라이버를 확인하세요." },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "장치를 찾지 못했습니다. “장치 새로 고침”을 눌러 다시 시도하거나 장치 관리자에서 확인하세요." },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "복원 완료: 성공 {0}개, 실패 {1}개. 로그를 확인하거나 장치 관리자에서 실패한 장치를 직접 사용으로 설정하세요." },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "터치패드가 현재 켜져 있습니다. {0} 키를 눌러 끌 수 있고, 우클릭하면 모든 장치를 복원할 수 있습니다." },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "트레이 아이콘이 숨겨져 있습니다. “트레이 및 단축키” 페이지에서 다시 표시할 수 있습니다." },
        }; return ko; } }
    private static Dictionary<string,string> es;
    private static Dictionary<string,string> Es
    { get { if (es == null) es = new Dictionary<string,string> {
            { "触控板", "Panel táctil" },
            { "鼠标", "Ratón" },
            { "麦克风", "Micrófono" },
            { "扬声器", "Altavoz" },
            { "摄像头", "Cámara" },
            { "音频设备", "Dispositivos de audio" },
            { "键盘（受保护）", "Teclado (protegido)" },
            { "系统/存储（受保护）", "Sistema/Almacenamiento (protegido)" },
            { "其他设备", "Otros dispositivos" },
            { "全部设备", "Todos los dispositivos" },
            { "系统设备", "Sistema" },
            { "键盘", "Teclado" },
            { "已开启", "Activado" },
            { "已关闭", "Desactivado" },
            { "状态未知", "Estado desconocido" },
            { "未发现设备", "No se encontraron dispositivos" },
            { "部分开启（{0}/{1} 台）", "Parcialmente activado ({0} de {1})" },
            { "已启用", "Habilitado" },
            { "已禁用", "Deshabilitado" },
            { "受保护", "Protegido" },
            { "可开关", "Controlable" },
            { "未知（ProblemCode={0}）", "Desconocido (ProblemCode={0})" },
            { "设备无法启动（ProblemCode={0}）", "No puede iniciarse (ProblemCode={0})" },
            { "设备正在移除（ProblemCode={0}）", "Se está quitando (ProblemCode={0})" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "No está presente o el controlador no está listo (ProblemCode={0})" },
            { "驱动未安装（ProblemCode={0}）", "Controlador no instalado (ProblemCode={0})" },
            { "设备无法正常工作（ProblemCode={0}）", "No funciona correctamente (ProblemCode={0})" },
            { "驱动损坏或缺失（ProblemCode={0}）", "Controlador dañado o ausente (ProblemCode={0})" },
            { "设备已被系统停止（ProblemCode={0}）", "Detenido por Windows (ProblemCode={0})" },
            { "设备未连接（ProblemCode={0}）", "No conectado (ProblemCode={0})" },
            { "状态读不到（ProblemCode={0}）", "Estado no legible (ProblemCode={0})" },
            { "状态 {0}", "Estado {0}" },
            { "未知设备", "Dispositivo desconocido" },
            { "未命名设备", "Dispositivo sin nombre" },
            { "常规", "General" },
            { "设备", "Dispositivos" },
            { "外观与语言", "Apariencia e idioma" },
            { "托盘与快捷键", "Bandeja y atajos" },
            { "关于", "Acerca de" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "Hardware de este equipo · Los dispositivos protegidos solo se muestran" },
            { "刷新设备", "Actualizar" },
            { "雷达", "Radar" },
            { "列表", "Lista" },
            { "启用设备", "Habilitar dispositivo" },
            { "禁用设备", "Deshabilitar dispositivo" },
            { "开机默认状态", "Estado al iniciar" },
            { "保持原状态", "Mantener estado actual" },
            { "默认开启", "Activado por defecto" },
            { "默认关闭", "Desactivado por defecto" },
            { "计划任务（免 UAC）", "Tarea programada (sin UAC)" },
            { "每次操作都确认（UAC）", "Confirmar cada vez (UAC)" },
            { "点击托盘图标切换", "Clic para alternar" },
            { "鼠标中键", "Botón central del ratón" },
            { "鼠标左键", "Botón izquierdo del ratón" },
            { "明暗模式", "Modo de apariencia" },
            { "跟随系统", "Seguir el sistema" },
            { "浅色", "Claro" },
            { "深色", "Oscuro" },
            { "主题色", "Color de acento" },
            { "自定义颜色", "Personalizado" },
            { "选择颜色", "Elegir color" },
            { "界面语言", "Idioma de la interfaz" },
            { "托盘图标", "Iconos de bandeja" },
            { "快捷键", "Atajos" },
            { "快捷键总开关", "Activar atajos" },
            { "为设备单独设置快捷键", "Atajo por dispositivo" },
            { "设置快捷键", "Establecer atajo" },
            { "清空", "Borrar" },
            { "启用此设备快捷键", "Atajo de este dispositivo" },
            { "全局生效", "Global" },
            { "请先选择可以开关的设备。", "Seleccione primero un dispositivo controlable." },
            { "按下组合键（Esc 取消）", "Pulse una combinación (Esc para cancelar)" },
            { "版本 {0}", "Versión {0}" },
            { "设备开关与快捷键管理", "Interruptores de dispositivos y atajos" },
            { "支持与维护", "Soporte y mantenimiento" },
            { "设备管理器", "Administrador de dispositivos" },
            { "查看日志", "Ver registro" },
            { "设备名称", "Nombre del dispositivo" },
            { "类别", "Categoría" },
            { "状态", "Estado" },
            { "保护", "Protección" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "No hay dispositivos en esta categoría. Cambie a «Todos los dispositivos» para verlos todos." },
            { "{0}\r\n{1} 台", "{0}\r\n{1}" },
            { "本机设备", "Este equipo" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "Panel táctil: detectando…" },
            { "开启触控板", "Activar panel táctil" },
            { "关闭触控板", "Desactivar panel táctil" },
            { "设置…", "Configuración…" },
            { "重新扫描设备", "Buscar dispositivos de nuevo" },
            { "打开设备管理器", "Abrir Administrador de dispositivos" },
            { "隐藏托盘图标", "Ocultar icono de bandeja" },
            { "退出", "Salir" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "Dispositivo detectado: {0}" },
            { "设备扫描已完成。", "Análisis de dispositivos completo." },
            { "{0}状态：{1}", "{0}: {1}" },
            { "开启{0}", "Activar {0}" },
            { "关闭{0}", "Desactivar {0}" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "La operación del dispositivo falló o se canceló. Revise el registro o compruebe el estado en el Administrador de dispositivos." },
            { "触控板状态：正在操作…", "Panel táctil: en curso…" },
            { "触控板：正在操作…", "Panel táctil: en curso…" },
            { "触控板：未识别", "Panel táctil: no detectado" },
            { "触控板：{0}（中键单击切换）", "Panel táctil: {0} (clic central para alternar)" },
            { "触控板状态：未识别", "Panel táctil: no detectado" },
            { "触控板状态：{0}", "Panel táctil: {0}" },
            { "触控板{0}", "Panel táctil {0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "El panel táctil está desactivado. Haga clic central en el icono o pulse {0} para activarlo." },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "El panel táctil está activado. Clic central o pulse {0} para desactivarlo; clic derecho para restaurar todos los dispositivos." },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "El panel táctil debe activarse al iniciar, pero el modo «Confirmar cada vez (UAC)» lo impidió. Haga clic central en el icono para hacerlo ahora." },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "El panel táctil debe desactivarse al iniciar, pero el modo «Confirmar cada vez (UAC)» lo impidió. Haga clic central en el icono para hacerlo ahora." },
            { "出错：{0}。建议：查看日志后重试。", "Error: {0}. Revise el registro e inténtelo de nuevo." },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}: estado actual desconocido. Haga clic derecho para buscar de nuevo o seleccione el dispositivo en Configuración." },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "Estado del panel táctil desconocido (ProblemCode={0}); operación cancelada. Clic derecho para buscar de nuevo o revise el controlador en el Administrador de dispositivos." },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "Permiso insuficiente; operación cancelada. Estado actual: {0}. Ejecute Install-Exe.cmd de nuevo o cambie el modo de permisos en Configuración." },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "La operación falló; vea el registro. Estado actual: {0}. Clic derecho para ver el registro o recupere manualmente en el Administrador de dispositivos." },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "El dispositivo desapareció o su controlador se recargó durante la operación; estado desconocido. Clic derecho para buscar de nuevo o revise el Administrador de dispositivos." },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "No se pudo confirmar el resultado; puede seguir en curso. Estado real: {0}. Espere un momento y revise el icono, o vea el registro." },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "No se encontró el panel táctil. El controlador puede no estar cargado aún o el sistema retiró el dispositivo. Haga clic derecho para buscar de nuevo, selecciónelo manualmente en la página «Dispositivos» de Configuración o revise el controlador en el Administrador de dispositivos." },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "Se detectaron varios paneles táctiles posibles; no se puede determinar el objetivo y se canceló la operación. Seleccione el dispositivo en Configuración." },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "El panel táctil elegido manualmente no es visible ahora. Se mantuvo su elección y no se cambió nada automáticamente. Vuelva a conectarlo o elíjalo de nuevo en Configuración." },
            { "安装成功", "Instalación completada" },
            { "卸载成功", "Desinstalación completada" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "No se pudo escribir el inicio automático, así que el icono de bandeja no se iniciará tras reiniciar.\r\nCompruebe los permisos del registro y vuelva a ejecutar el instalador, o active el inicio automático en Configuración." },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "La instalación terminó, pero el programa de bandeja no pudo iniciarse.\r\nHaga doble clic en DevicePilot.exe para iniciarlo manualmente." },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "No se pudo guardar la selección de iconos de la bandeja, por lo que tras reiniciar volverán los iconos anteriores.\r\nCompruebe el permiso de escritura de la carpeta del programa y vuelva a ejecutar el instalador o ajústelo en Configuración." },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "No se pudo eliminar el inicio automático, así que el icono seguirá iniciándose tras reiniciar.\r\nDesactívelo en Configuración o deshabilite TouchpadTray en la página Inicio del Administrador de tareas." },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "Las tareas programadas no se borraron (¿se canceló UAC?).\r\nElimine manualmente las tres tareas Dell-G15-Touchpad-* en el Programador de tareas." },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "El escaneo de dispositivos falló o agotó el tiempo; la lista no se actualizó. Pulse «Actualizar» para reintentarlo y revise el registro si sigue fallando." },
            { "设备扫描", "Análisis de dispositivos" },
            { "请先选择设备。", "Seleccione primero un dispositivo." },
            { "设备管理", "Gestión de dispositivos" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "Es un teclado, un disco o un dispositivo crítico del sistema. DevicePilot solo lo muestra; no puede deshabilitarse aquí." },
            { "设备保护", "Protección del dispositivo" },
            { "设备已经处于启用状态。", "El dispositivo ya está habilitado." },
            { "设备已经处于禁用状态。", "El dispositivo ya está deshabilitado." },
            { "确定要启用此设备吗？\r\n{0}", "¿Habilitar este dispositivo?\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "¿Deshabilitar este dispositivo?\r\n{0}\r\nPodrá habilitarlo de nuevo en cualquier momento." },
            { "确认设备操作", "Confirmar operación" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "La operación falló o se canceló. Compruebe el permiso de administrador y si el dispositivo admite esta operación." },
            { "开机自启", "Iniciar al iniciar sesión" },
            { "外接鼠标时自动禁用触控板", "Desactivar el panel táctil si hay un ratón externo" },
            { "操作进行中，请稍候。", "Operación en curso, espere." },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "Estado del dispositivo desconocido (ProblemCode={0}); operación cancelada. Compruebe el controlador en el Administrador de dispositivos." },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "No se pudo cambiar el inicio al iniciar sesión; no se hizo ningún cambio. Compruebe los permisos del registro e inténtelo de nuevo." },
            { "操作进行中，请稍候再退出。", "Operación en curso, espere antes de salir." },
            { "操作已完成，设备状态已确认。", "Listo. Estado del dispositivo confirmado." },
            { "设备已启用：{0}", "Dispositivo activado: {0}" },
            { "设备已禁用：{0}", "Dispositivo desactivado: {0}" },
            { "触控板：{0}（左键单击切换）", "Panel táctil: {0} (clic izquierdo para alternar)" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "El panel táctil está desactivado. Haga clic izquierdo en el icono o pulse {0} para activarlo." },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "El panel táctil está desactivado. Abra Configuración o use «Restaurar todos los dispositivos» para activarlo." },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "El panel táctil está activado. Clic izquierdo o pulse {0} para desactivarlo; clic derecho para restaurar todos los dispositivos." },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "Las tareas programadas no se registraron (¿se canceló UAC?).\r\nLa alternancia fallará en modo de tarea programada; reinstale y acepte UAC, o cambie al modo «Confirmar cada vez (UAC)» en Configuración." },
            { "设为目标触控板", "Usar como panel táctil" },
            { "已设为目标触控板。", "Ahora se usa como panel táctil." },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "No se pudo registrar el atajo; otra aplicación puede estar usándolo. Elija otra combinación e inténtelo de nuevo." },
            { "权限模式（仅触控板）", "Modo de permisos (solo panel táctil)" },
            { "选择托盘图标", "Elegir iconos de bandeja" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "Seleccione los iconos de dispositivo que se mostrarán en la bandeja del sistema (puede cambiarlo luego en Configuración):" },
            { "确定并安装", "Instalar" },
            { "保持当前配置", "Mantener actual" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "Configuración de DevicePilot (*.ini)|*.ini|Todos los archivos (*.*)|*.*" },
            { "仅设置窗口内", "Solo en Configuración" },
            { "全局", "Global" },
            { "共 {0} 行 · 日志文件 {1} KB", "{0} líneas · archivo de registro {1} KB" },
            { "发现新版本 {0}", "Nueva versión {0} disponible" },
            { "导入失败，现有配置未更改：{0}", "Error al importar, la configuración actual no cambió: {0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "La importación sobrescribirá su configuración actual (se hará una copia de seguridad antes y podrá restaurarla importando esa copia). Las reglas de automatización y los atajos importados se aplicarán de inmediato. ¿Continuar?" },
            { "导入配置", "Importar configuración" },
            { "导出失败：{0}", "Error al exportar: {0}" },
            { "导出配置", "Exportar configuración" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "Aún no hay atajos definidos. Elija un dispositivo arriba y defina uno; aparecerá aquí." },
            { "已停用", "Desactivado" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "Copiado al portapapeles (ID de dispositivos y rutas de usuario ocultos)" },
            { "已是最新版本（{0}）。", "Ya está en la última versión ({0})." },
            { "已设置的快捷键", "Atajos definidos" },
            { "当前版本 {0}", "Versión actual {0}" },
            { "恢复全部设备", "Restaurar todos los dispositivos" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "Restaurados: {0}. Fallidos: {1}." },
            { "打开下载页", "Abrir página de descarga" },
            { "搜索设备…", "Buscar…" },
            { "检查更新", "Buscar actualizaciones" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "Error al buscar actualizaciones. Puede que GitHub no sea accesible; inténtelo más tarde o abra la página del proyecto manualmente." },
            { "正在检查…", "Comprobando…" },
            { "没有被禁用的设备，无需恢复。", "No hay dispositivos desactivados; nada que restaurar." },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "¿Borrar todo el registro? No se puede deshacer, pero no afecta al estado de los dispositivos ni a la configuración." },
            { "稍后再说", "Más tarde" },
            { "运行日志", "Registro" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "Este archivo no es una configuración de DevicePilot; no se cambió nada." },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "No se pudo leer este archivo. No se cambió nada. Compruebe si está en uso o si no tiene permiso para leerlo." },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "El archivo de configuración estaba dañado o no se reconoció, así que se usan los ajustes predeterminados. El archivo original se guardó como {0}." },
            { "配置已导入并生效。", "Configuración importada y aplicada." },
            { "配置已导入并生效。原配置已备份为 {0}。", "Configuración importada y aplicada. La anterior se guardó como {0}." },
            { "配置已导出。", "Configuración exportada." },
            { "（无发行说明）", "(Sin notas de la versión)" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "El registro está vacío. La actividad y las acciones de dispositivos aparecerán aquí." },
            { "刷新", "Actualizar" },
            { "复制全部", "Copiar todo" },
            { "清空日志", "Borrar registro" },
            { "打开日志文件夹", "Abrir carpeta del registro" },
            { "没有匹配的设备，换个关键词试试", "Sin dispositivos coincidentes. Pruebe otra palabra." },
            { "正在刷新…", "Actualizando…" },
            { "与其他设备冲突", "En conflicto con otro dispositivo" },
            { "共 {0} 台 · 显示 {1} 台", "{0} dispositivos · mostrando {1}" },
            { "切换触控板", "Alternar panel táctil" },
            { "打开项目主页", "Abrir página del proyecto" },
            { "未识别到触控板", "Panel táctil no detectado" },
            { "在日志中查找…", "Buscar en el registro…" },
            { "查找", "Buscar" },
            { "显示", "Pantalla" },
            { "扫描失败，请重试", "Error al escanear, inténtelo de nuevo" },
            { "未找到匹配内容，换个关键词试试", "Sin coincidencias. Pruebe otra palabra." },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "Coincidencia {0} de {1} · línea {2}" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "Últimos 512 KB: {0} líneas · archivo {1} KB · registro anterior no mostrado" },
            { "复制失败，请重试", "No se pudo copiar; inténtelo de nuevo" },
            { "清空日志失败，请稍后重试", "No se pudo borrar el registro; inténtelo más tarde" },
            { "打开日志文件夹失败，请稍后重试", "No se pudo abrir la carpeta del registro; inténtelo más tarde" },
            { "…（本行过长，显示时已截断）", "… (línea demasiado larga; truncada al mostrar)" },
            { "日志读取失败，请稍后重试", "No se pudo leer el registro; inténtelo más tarde" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "No se pudo guardar la configuración; los cambios pueden no aplicarse. Compruebe el permiso de escritura de la carpeta del programa." },
            { "最近操作", "Actividad reciente" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "Aún no hay actividad. Las acciones de activar/desactivar dispositivos aparecerán aquí." },
            { "启用", "Activar" },
            { "禁用", "Desactivar" },
            { "成功", "Correcto" },
            { "失败", "Error" },
            { "托盘", "Bandeja" },
            { "设置页", "Ajustes" },
            { "恢复全部", "Restaurar todo" },
            { "外接鼠标", "Ratón externo" },
            { "开机默认", "Al iniciar" },
            { "等待主键…（Esc 取消）", "Esperando la tecla principal… (Esc para cancelar)" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Mantenga Ctrl, Alt, Shift o Win y pulse la tecla principal" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} está disponible; pulse Enter para confirmar (Esc para cancelar)" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ Entra en conflicto con el atajo de {0}; elija otra combinación" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} está reservada por Windows y no se puede registrar" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} ya está en uso por otra aplicación; elija otra combinación" },
            { "确定", "Aceptar" },
            { "取消", "Cancelar" },
            { "触控板：{0}（中键或 {1} 切换）", "Panel táctil: {0} (clic central o {1})" },
            { "触控板：{0}（左键或 {1} 切换）", "Panel táctil: {0} (clic izquierdo o {1})" },
            { "触控板状态：{0} · {1}", "Panel táctil: {0} · {1}" },
            { "{0}：{1}", "{0}: {1}" },
            { "搜索设置", "Buscar ajustes" },
            { "没有匹配的设置，换个关键词试试", "No hay ajustes coincidentes. Pruebe otra palabra." },
            { "当前页面", "Página actual" },
            { "当前视图", "Vista actual" },
            { "托盘图标：{0}", "Icono de bandeja: {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "Escriba para buscar ajustes. Use Arriba y Abajo para elegir y Enter para abrir" },
            { "输入关键词筛选设备", "Escriba para filtrar dispositivos" },
            { "设备列表", "Lista de dispositivos" },
            { "设备类别雷达", "Radar de categorías de dispositivos" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "Use Arriba y Abajo para elegir un dispositivo. Pulse Enter para activarlo o desactivarlo" },
            { "左右键选择类别，Enter 打开该类别", "Use Izquierda y Derecha para elegir una categoría. Pulse Enter para abrirla" },
            { "清空搜索", "Borrar búsqueda" },
            { "选择设备", "Elegir un dispositivo" },
            { "搜索结果", "Resultados de búsqueda" },
            { "按 Ctrl+{0} 切换到此页", "Pulse Ctrl+{0} para ir a esta página" },
            { "电源", "Energía" },
            { "插电时触控板", "Panel táctil enchufado" },
            { "用电池时触控板", "Panel táctil con batería" },
            { "保持不变", "Sin cambios" },
            { "自动开启", "Activar automáticamente" },
            { "自动关闭", "Desactivar automáticamente" },
            { "未检测到电池，此项不可用。", "No se detectó batería; esta opción no está disponible." },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "La fuente de energía cambió, pero el modo «Confirmar cada vez (UAC)» impidió cambiar el panel táctil automáticamente." },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "El estado del ratón externo cambió, pero el modo «Confirmar cada vez (UAC)» impidió cambiar el panel táctil automáticamente." },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "Se denegó el permiso, así que la operación en espera se canceló y UAC no se mostrará de nuevo." },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "Otro proceso de DevicePilot está operando un dispositivo. Inténtelo de nuevo en unos momentos." },
            { "需先启动托盘程序，才能调整类别图标。", "Inicie la bandeja antes de cambiar los iconos de categoría." },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "Atajo guardado. La bandeja no está en ejecución; se registrará al iniciarla." },
            { "命令行", "Línea de comandos" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ La configuración importada contiene atajos duplicados: {0}. Cámbielos en «Bandeja y atajos» o es posible que no funcionen todos." },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ Se alcanzó el límite de atajos (64). Borre el atajo de un dispositivo antes de crear otro." },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "Atajo guardado, pero el interruptor general de atajos está desactivado. Actívelo para que funcione." },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ Esta tecla no puede ser la tecla principal del atajo; elija otra combinación" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ La configuración contiene atajos duplicados: {0}. Cámbielos en «Bandeja y atajos» o es posible que no funcionen todos." },
            { "注册失败", "Error de registro" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "El estado del panel táctil es desconocido. Haga clic derecho para buscar dispositivos de nuevo o revise el controlador en el Administrador de dispositivos." },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "También puede alternar el panel táctil haciendo clic en el icono de la bandeja con el {0}; clic derecho para restaurar todos los dispositivos." },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "Seleccione un dispositivo en la página «Dispositivos» y pulse «Usar como panel táctil», o revise el controlador en el Administrador de dispositivos." },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "Si el estado es desconocido, haga clic derecho en el icono de la bandeja para buscar de nuevo o revise el controlador en el Administrador de dispositivos." },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "No se encontró ningún dispositivo. Pulse «Actualizar» para reintentarlo o revise el Administrador de dispositivos." },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "Restaurados: {0}. Fallidos: {1}. Revise el registro o habilite manualmente los dispositivos fallidos en el Administrador de dispositivos." },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "El panel táctil está activado. Pulse {0} para desactivarlo; clic derecho para restaurar todos los dispositivos." },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "El icono de la bandeja está oculto. Puede volver a mostrarlo en la página «Bandeja y atajos»." },
        }; return es; } }
    private static Dictionary<string,string> fr;
    private static Dictionary<string,string> Fr
    { get { if (fr == null) fr = new Dictionary<string,string> {
            { "触控板", "Pavé tactile" },
            { "鼠标", "Souris" },
            { "麦克风", "Microphone" },
            { "扬声器", "Haut-parleur" },
            { "摄像头", "Caméra" },
            { "音频设备", "Périphériques audio" },
            { "键盘（受保护）", "Clavier (protégé)" },
            { "系统/存储（受保护）", "Système/Stockage (protégé)" },
            { "其他设备", "Autres périphériques" },
            { "全部设备", "Tous les périphériques" },
            { "系统设备", "Système" },
            { "键盘", "Clavier" },
            { "已开启", "Activé" },
            { "已关闭", "Désactivé" },
            { "状态未知", "État inconnu" },
            { "未发现设备", "Aucun périphérique trouvé" },
            { "部分开启（{0}/{1} 台）", "Partiellement activé ({0} sur {1})" },
            { "已启用", "Activé" },
            { "已禁用", "Désactivé" },
            { "受保护", "Protégé" },
            { "可开关", "Contrôlable" },
            { "未知（ProblemCode={0}）", "Inconnu (ProblemCode={0})" },
            { "设备无法启动（ProblemCode={0}）", "Ne peut pas démarrer (ProblemCode={0})" },
            { "设备正在移除（ProblemCode={0}）", "En cours de retrait (ProblemCode={0})" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "Absent ou pilote non prêt (ProblemCode={0})" },
            { "驱动未安装（ProblemCode={0}）", "Pilote non installé (ProblemCode={0})" },
            { "设备无法正常工作（ProblemCode={0}）", "Ne fonctionne pas correctement (ProblemCode={0})" },
            { "驱动损坏或缺失（ProblemCode={0}）", "Pilote endommagé ou manquant (ProblemCode={0})" },
            { "设备已被系统停止（ProblemCode={0}）", "Arrêté par Windows (ProblemCode={0})" },
            { "设备未连接（ProblemCode={0}）", "Non connecté (ProblemCode={0})" },
            { "状态读不到（ProblemCode={0}）", "État illisible (ProblemCode={0})" },
            { "状态 {0}", "État {0}" },
            { "未知设备", "Périphérique inconnu" },
            { "未命名设备", "Périphérique sans nom" },
            { "常规", "Général" },
            { "设备", "Périphériques" },
            { "外观与语言", "Apparence et langue" },
            { "托盘与快捷键", "Notification et raccourcis" },
            { "关于", "À propos" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "Matériel local · Les périphériques protégés sont en lecture seule" },
            { "刷新设备", "Actualiser" },
            { "雷达", "Radar" },
            { "列表", "Liste" },
            { "启用设备", "Activer le périphérique" },
            { "禁用设备", "Désactiver le périphérique" },
            { "开机默认状态", "État au démarrage" },
            { "保持原状态", "Conserver l'état actuel" },
            { "默认开启", "Activé par défaut" },
            { "默认关闭", "Désactivé par défaut" },
            { "计划任务（免 UAC）", "Tâche planifiée (sans UAC)" },
            { "每次操作都确认（UAC）", "Confirmer à chaque fois (UAC)" },
            { "点击托盘图标切换", "Clic pour basculer" },
            { "鼠标中键", "Bouton central de la souris" },
            { "鼠标左键", "Bouton gauche de la souris" },
            { "明暗模式", "Apparence" },
            { "跟随系统", "Système" },
            { "浅色", "Clair" },
            { "深色", "Sombre" },
            { "主题色", "Couleur d'accentuation" },
            { "自定义颜色", "Personnalisée" },
            { "选择颜色", "Choisir…" },
            { "界面语言", "Langue de l'interface" },
            { "托盘图标", "Icônes de notification" },
            { "快捷键", "Raccourcis clavier" },
            { "快捷键总开关", "Activer les raccourcis" },
            { "为设备单独设置快捷键", "Raccourci par périphérique" },
            { "设置快捷键", "Définir le raccourci" },
            { "清空", "Effacer" },
            { "启用此设备快捷键", "Activer ce raccourci" },
            { "全局生效", "Global" },
            { "请先选择可以开关的设备。", "Sélectionnez d'abord un périphérique contrôlable." },
            { "按下组合键（Esc 取消）", "Appuyez sur une combinaison (Échap pour annuler)" },
            { "版本 {0}", "Version {0}" },
            { "设备开关与快捷键管理", "Gestion des périphériques et raccourcis" },
            { "支持与维护", "Assistance et maintenance" },
            { "设备管理器", "Gestionnaire de périphériques" },
            { "查看日志", "Afficher le journal" },
            { "设备名称", "Nom du périphérique" },
            { "类别", "Catégorie" },
            { "状态", "État" },
            { "保护", "Protection" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "Aucun périphérique dans cette catégorie. Passez à « Tous les périphériques » pour tout voir." },
            { "{0}\r\n{1} 台", "{0}\r\n{1}" },
            { "本机设备", "Ce PC" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "Pavé tactile : détection…" },
            { "开启触控板", "Activer le pavé tactile" },
            { "关闭触控板", "Désactiver le pavé tactile" },
            { "设置…", "Paramètres…" },
            { "重新扫描设备", "Relancer la recherche" },
            { "打开设备管理器", "Ouvrir le Gestionnaire de périphériques" },
            { "隐藏托盘图标", "Masquer l'icône de notification" },
            { "退出", "Quitter" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "Périphérique détecté : {0}" },
            { "设备扫描已完成。", "Recherche de périphériques terminée." },
            { "{0}状态：{1}", "{0} : {1}" },
            { "开启{0}", "Activer {0}" },
            { "关闭{0}", "Désactiver {0}" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "L'opération a échoué ou a été annulée. Consultez le journal ou vérifiez l'état dans le Gestionnaire de périphériques." },
            { "触控板状态：正在操作…", "Pavé tactile : en cours…" },
            { "触控板：正在操作…", "Pavé tactile : en cours…" },
            { "触控板：未识别", "Pavé tactile : non détecté" },
            { "触控板：{0}（中键单击切换）", "Pavé tactile : {0} (clic central pour basculer)" },
            { "触控板状态：未识别", "Pavé tactile : non détecté" },
            { "触控板状态：{0}", "Pavé tactile : {0}" },
            { "触控板{0}", "Pavé tactile {0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "Le pavé tactile est désactivé. Cliquez avec le bouton central ou appuyez sur {0} pour l'activer." },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "Le pavé tactile est activé. Clic central ou {0} pour le désactiver ; clic droit pour restaurer tous les périphériques." },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "Le pavé tactile doit s'activer au démarrage, mais le mode « Confirmer à chaque fois (UAC) » l'a empêché. Cliquez avec le bouton central pour le faire maintenant." },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "Le pavé tactile doit se désactiver au démarrage, mais le mode « Confirmer à chaque fois (UAC) » l'a empêché. Cliquez avec le bouton central pour le faire maintenant." },
            { "出错：{0}。建议：查看日志后重试。", "Erreur : {0}. Consultez le journal et réessayez." },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0} : état actuel inconnu. Cliquez avec le bouton droit pour relancer la recherche ou choisissez le périphérique dans les paramètres." },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "État du pavé tactile inconnu (ProblemCode={0}) ; opération annulée. Clic droit pour relancer la recherche ou vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "Autorisation insuffisante ; opération annulée. État actuel : {0}. Relancez Install-Exe.cmd ou changez le mode d'autorisation dans les paramètres." },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "Échec de l'opération ; voir le journal. État actuel : {0}. Clic droit pour le journal ou récupération manuelle dans le Gestionnaire de périphériques." },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "Le périphérique a disparu ou son pilote a été rechargé pendant l'opération ; état inconnu. Clic droit pour relancer la recherche ou vérifiez le Gestionnaire de périphériques." },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "Résultat non confirmé ; l'opération est peut-être encore en cours. État réel : {0}. Attendez un instant et vérifiez l'icône, ou consultez le journal." },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "Pavé tactile introuvable. Le pilote n'est peut-être pas encore chargé ou le périphérique a été retiré par le système. Cliquez avec le bouton droit pour relancer la recherche, sélectionnez-le manuellement sur la page « Périphériques » des paramètres ou vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "Plusieurs pavés tactiles possibles détectés ; cible indéterminée, opération annulée. Choisissez le périphérique dans les paramètres." },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "Le pavé tactile choisi manuellement n'est pas visible pour le moment. Votre choix a été conservé, sans bascule automatique. Reconnectez-le ou choisissez-le à nouveau dans les paramètres." },
            { "安装成功", "Installation réussie" },
            { "卸载成功", "Désinstallation réussie" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "Le démarrage automatique n'a pas pu être écrit ; l'icône de notification ne démarrera pas après un redémarrage.\r\nVérifiez les autorisations du registre et relancez l'installation, ou activez le démarrage automatique dans les paramètres." },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "Installation terminée, mais le programme de notification n'a pas pu démarrer.\r\nDouble-cliquez sur DevicePilot.exe pour le démarrer manuellement." },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "La sélection des icônes de la zone de notification n'a pas pu être enregistrée ; les anciennes icônes reviendront après un redémarrage.\r\nVérifiez l'autorisation d'écriture du dossier du programme, puis relancez l'installateur ou ajustez-la dans les paramètres." },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "Le démarrage automatique n'a pas pu être supprimé ; l'icône démarrera encore après un redémarrage.\r\nDésactivez-le dans les paramètres ou désactivez TouchpadTray dans l'onglet Démarrage du Gestionnaire des tâches." },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "Les tâches planifiées n'ont pas été supprimées (UAC annulé ?).\r\nSupprimez manuellement les trois tâches Dell-G15-Touchpad-* dans le Planificateur de tâches." },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "L'analyse des périphériques a échoué ou expiré ; la liste n'a pas été mise à jour. Cliquez sur « Actualiser » pour réessayer et consultez le journal si l'échec persiste." },
            { "设备扫描", "Recherche de périphériques" },
            { "请先选择设备。", "Sélectionnez d'abord un périphérique." },
            { "设备管理", "Gestion des périphériques" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "Il s'agit d'un clavier, d'un disque ou d'un périphérique système critique. DevicePilot ne fait que l'afficher ; il ne peut pas être désactivé ici." },
            { "设备保护", "Protection du périphérique" },
            { "设备已经处于启用状态。", "Le périphérique est déjà activé." },
            { "设备已经处于禁用状态。", "Le périphérique est déjà désactivé." },
            { "确定要启用此设备吗？\r\n{0}", "Activer ce périphérique ?\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "Désactiver ce périphérique ?\r\n{0}\r\nVous pourrez le réactiver à tout moment." },
            { "确认设备操作", "Confirmer l'opération" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "Échec ou annulation. Vérifiez l'autorisation d'administrateur et si le périphérique prend en charge cette opération." },
            { "开机自启", "Démarrer à la connexion" },
            { "外接鼠标时自动禁用触控板", "Désactiver le pavé tactile avec une souris externe" },
            { "操作进行中，请稍候。", "Opération en cours, veuillez patienter." },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "État du périphérique inconnu (ProblemCode={0}) ; opération annulée. Vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "Impossible de modifier le démarrage à l'ouverture de session ; aucun changement n'a été apporté. Vérifiez les autorisations du Registre, puis réessayez." },
            { "操作进行中，请稍候再退出。", "Opération en cours, patientez avant de quitter." },
            { "操作已完成，设备状态已确认。", "Terminé. État du périphérique confirmé." },
            { "设备已启用：{0}", "Périphérique activé : {0}" },
            { "设备已禁用：{0}", "Périphérique désactivé : {0}" },
            { "触控板：{0}（左键单击切换）", "Pavé tactile : {0} (clic gauche pour basculer)" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "Le pavé tactile est désactivé. Cliquez avec le bouton gauche ou appuyez sur {0} pour l'activer." },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "Le pavé tactile est désactivé. Ouvrez les Paramètres ou utilisez « Restaurer tous les périphériques » pour l'activer." },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "Le pavé tactile est activé. Clic gauche ou {0} pour le désactiver ; clic droit pour restaurer tous les périphériques." },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "Les tâches planifiées n'ont pas été enregistrées (UAC annulé ?).\r\nLa bascule échouera en mode tâche planifiée ; réinstallez et acceptez l'UAC, ou passez au mode « Confirmer à chaque fois (UAC) » dans les paramètres." },
            { "设为目标触控板", "Utiliser comme pavé tactile" },
            { "已设为目标触控板。", "Utilisé comme pavé tactile." },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "Échec de l'enregistrement du raccourci ; une autre application l'utilise peut-être. Choisissez une autre combinaison et réessayez." },
            { "权限模式（仅触控板）", "Mode d'autorisation (pavé tactile uniquement)" },
            { "选择托盘图标", "Choisir les icônes de notification" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "Sélectionnez les icônes de périphérique à afficher dans la zone de notification (modifiable ensuite dans Paramètres) :" },
            { "确定并安装", "Installer" },
            { "保持当前配置", "Conserver les paramètres" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "Configuration DevicePilot (*.ini)|*.ini|Tous les fichiers (*.*)|*.*" },
            { "仅设置窗口内", "Paramètres uniquement" },
            { "全局", "Global" },
            { "共 {0} 行 · 日志文件 {1} KB", "{0} lignes · fichier journal {1} Ko" },
            { "发现新版本 {0}", "Nouvelle version {0} disponible" },
            { "导入失败，现有配置未更改：{0}", "Échec de l'import, paramètres actuels inchangés : {0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "L'import remplacera vos paramètres actuels (sauvegardés au préalable ; vous pourrez les restaurer en important la sauvegarde). Les règles d'automatisation et raccourcis importés s'appliqueront immédiatement. Continuer ?" },
            { "导入配置", "Importer les paramètres" },
            { "导出失败：{0}", "Échec de l'export : {0}" },
            { "导出配置", "Exporter les paramètres" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "Aucun raccourci défini pour le moment. Choisissez un périphérique ci-dessus et définissez-en un ; il apparaîtra ici." },
            { "已停用", "Désactivé" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "Copié dans le presse-papiers (ID de périphériques et chemins utilisateur masqués)" },
            { "已是最新版本（{0}）。", "Vous avez la dernière version ({0})." },
            { "已设置的快捷键", "Raccourcis définis" },
            { "当前版本 {0}", "Version actuelle {0}" },
            { "恢复全部设备", "Restaurer tous les périphériques" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "Restauration terminée : {0} réussis, {1} échoués." },
            { "打开下载页", "Ouvrir la page de téléchargement" },
            { "搜索设备…", "Rechercher…" },
            { "检查更新", "Rechercher des mises à jour" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "Échec de la recherche de mises à jour. GitHub est peut-être inaccessible ; réessayez plus tard ou ouvrez la page du projet manuellement." },
            { "正在检查…", "Vérification…" },
            { "没有被禁用的设备，无需恢复。", "Aucun périphérique désactivé ; rien à restaurer." },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "Effacer tout le journal ? Cette action est irréversible, mais elle n'affecte ni l'état des périphériques ni les paramètres." },
            { "稍后再说", "Plus tard" },
            { "运行日志", "Journal" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "Ce fichier n'est pas une configuration DevicePilot ; rien n'a été modifié." },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "Impossible de lire ce fichier. Rien n'a été modifié. Vérifiez s'il est utilisé ou si vous n'avez pas l'autorisation de le lire." },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "Le fichier de configuration était endommagé ou illisible, les paramètres par défaut sont donc utilisés. Le fichier d'origine a été sauvegardé sous {0}." },
            { "配置已导入并生效。", "Paramètres importés et appliqués." },
            { "配置已导入并生效。原配置已备份为 {0}。", "Paramètres importés et appliqués. Anciens paramètres sauvegardés sous {0}." },
            { "配置已导出。", "Paramètres exportés." },
            { "（无发行说明）", "(Aucune note de version)" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "Le journal est vide. L'activité et les actions sur les périphériques apparaîtront ici." },
            { "刷新", "Actualiser" },
            { "复制全部", "Tout copier" },
            { "清空日志", "Effacer le journal" },
            { "打开日志文件夹", "Ouvrir le dossier du journal" },
            { "没有匹配的设备，换个关键词试试", "Aucun périphérique correspondant. Essayez un autre mot-clé." },
            { "正在刷新…", "Actualisation…" },
            { "与其他设备冲突", "Conflit avec un autre périphérique" },
            { "共 {0} 台 · 显示 {1} 台", "{0} périphériques · {1} affichés" },
            { "切换触控板", "Basculer le pavé tactile" },
            { "打开项目主页", "Ouvrir la page du projet" },
            { "未识别到触控板", "Pavé tactile non détecté" },
            { "在日志中查找…", "Rechercher dans le journal…" },
            { "查找", "Rechercher" },
            { "显示", "Affichage" },
            { "扫描失败，请重试", "Échec de l'analyse, veuillez réessayer" },
            { "未找到匹配内容，换个关键词试试", "Aucune correspondance. Essayez un autre mot-clé." },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "Occurrence {0} sur {1} · ligne {2}" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "Derniers 512 Ko : {0} lignes · fichier {1} Ko · journal antérieur non affiché" },
            { "复制失败，请重试", "Échec de la copie ; réessayez" },
            { "清空日志失败，请稍后重试", "Impossible d'effacer le journal ; réessayez plus tard" },
            { "打开日志文件夹失败，请稍后重试", "Impossible d'ouvrir le dossier du journal ; réessayez plus tard" },
            { "…（本行过长，显示时已截断）", "… (ligne trop longue ; tronquée à l'affichage)" },
            { "日志读取失败，请稍后重试", "Impossible de lire le journal ; réessayez plus tard" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "Échec de l'enregistrement des paramètres ; les modifications peuvent ne pas s'appliquer. Vérifiez les droits d'écriture du dossier du programme." },
            { "最近操作", "Activité récente" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "Aucune activité pour le moment. Les activations/désactivations de périphériques apparaîtront ici." },
            { "启用", "Activer" },
            { "禁用", "Désactiver" },
            { "成功", "Réussi" },
            { "失败", "Échec" },
            { "托盘", "Zone de notification" },
            { "设置页", "Paramètres" },
            { "恢复全部", "Tout restaurer" },
            { "外接鼠标", "Souris externe" },
            { "开机默认", "Au démarrage" },
            { "等待主键…（Esc 取消）", "En attente de la touche principale… (Échap pour annuler)" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Maintenez Ctrl, Alt, Maj ou Win, puis appuyez sur la touche principale" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} est disponible — Entrée pour confirmer (Échap pour annuler)" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ Conflit avec le raccourci de {0} ; choisissez une autre combinaison" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} est réservée par Windows et ne peut pas être enregistrée" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} est déjà utilisée par une autre application ; choisissez une autre combinaison" },
            { "确定", "Confirmer" },
            { "取消", "Annuler" },
            { "触控板：{0}（中键或 {1} 切换）", "Pavé tactile : {0} (clic central ou {1})" },
            { "触控板：{0}（左键或 {1} 切换）", "Pavé tactile : {0} (clic gauche ou {1})" },
            { "触控板状态：{0} · {1}", "Pavé tactile : {0} · {1}" },
            { "{0}：{1}", "{0} : {1}" },
            { "搜索设置", "Rechercher un réglage" },
            { "没有匹配的设置，换个关键词试试", "Aucun paramètre correspondant. Essayez un autre mot-clé." },
            { "当前页面", "Page actuelle" },
            { "当前视图", "Affichage actuel" },
            { "托盘图标：{0}", "Icône de la zone de notification : {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "Saisissez un mot-clé pour rechercher un paramètre. Flèches haut/bas pour choisir, Entrée pour ouvrir" },
            { "输入关键词筛选设备", "Saisissez un mot-clé pour filtrer les périphériques" },
            { "设备列表", "Liste des périphériques" },
            { "设备类别雷达", "Radar des catégories de périphériques" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "Flèches haut/bas pour choisir un périphérique. Entrée pour l'activer ou le désactiver" },
            { "左右键选择类别，Enter 打开该类别", "Flèches gauche/droite pour choisir une catégorie. Entrée pour l'ouvrir" },
            { "清空搜索", "Effacer la recherche" },
            { "选择设备", "Choisir un périphérique" },
            { "搜索结果", "Résultats de recherche" },
            { "按 Ctrl+{0} 切换到此页", "Ctrl+{0} pour afficher cette page" },
            { "电源", "Alimentation" },
            { "插电时触控板", "Pavé tactile sur secteur" },
            { "用电池时触控板", "Pavé tactile sur batterie" },
            { "保持不变", "Ne pas changer" },
            { "自动开启", "Activer automatiquement" },
            { "自动关闭", "Désactiver automatiquement" },
            { "未检测到电池，此项不可用。", "Aucune batterie détectée : cette option est indisponible." },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "La source d’alimentation a changé, mais le mode « Confirmer à chaque fois (UAC) » a empêché le changement automatique du pavé tactile." },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "L’état de la souris externe a changé, mais le mode « Confirmer à chaque fois (UAC) » a empêché le changement automatique du pavé tactile." },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "L'autorisation a été refusée : l'opération en attente est annulée et l'UAC ne s'affichera plus." },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "Un autre processus DevicePilot contrôle un périphérique. Réessayez dans un instant." },
            { "需先启动托盘程序，才能调整类别图标。", "Démarrez la zone de notification avant de modifier les icônes de catégorie." },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "Raccourci enregistré. La zone de notification n'est pas lancée ; il sera enregistré à son démarrage." },
            { "命令行", "Ligne de commande" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ Les paramètres importés contiennent des raccourcis en double : {0}. Modifiez-les dans « Notification et raccourcis », sinon ils risquent de ne pas tous fonctionner." },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ La limite de raccourcis (64) est atteinte. Effacez le raccourci d'un périphérique avant d'en créer un autre." },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "Raccourci enregistré, mais l'interrupteur général des raccourcis est désactivé. Activez-le pour l'utiliser." },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ Cette touche ne peut pas servir de touche principale ; choisissez une autre combinaison" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ Les paramètres contiennent des raccourcis en double : {0}. Modifiez-les dans « Notification et raccourcis », sinon ils risquent de ne pas tous fonctionner." },
            { "注册失败", "Échec d'enregistrement" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "L'état du pavé tactile est inconnu. Cliquez avec le bouton droit pour relancer la recherche ou vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "Vous pouvez aussi basculer le pavé tactile en cliquant sur l’icône de notification avec le {0} ; clic droit pour restaurer tous les périphériques." },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "Sélectionnez un périphérique sur la page « Périphériques » et cliquez sur « Utiliser comme pavé tactile », ou vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "Si l'état est inconnu, cliquez avec le bouton droit sur l'icône de notification pour relancer la recherche ou vérifiez le pilote dans le Gestionnaire de périphériques." },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "Aucun périphérique trouvé. Cliquez sur « Actualiser » pour réessayer ou vérifiez le Gestionnaire de périphériques." },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "Restauration terminée : {0} réussis, {1} échoués. Consultez le journal ou activez manuellement les périphériques en échec dans le Gestionnaire de périphériques." },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "Le pavé tactile est activé. {0} pour le désactiver ; clic droit pour restaurer tous les périphériques." },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "L'icône de notification est masquée. Vous pouvez la réafficher sur la page « Notification et raccourcis »." },
        }; return fr; } }
    private static Dictionary<string,string> de;
    private static Dictionary<string,string> De
    { get { if (de == null) de = new Dictionary<string,string> {
            { "触控板", "Touchpad" },
            { "鼠标", "Maus" },
            { "麦克风", "Mikrofon" },
            { "扬声器", "Lautsprecher" },
            { "摄像头", "Kamera" },
            { "音频设备", "Audiogeräte" },
            { "键盘（受保护）", "Tastatur (geschützt)" },
            { "系统/存储（受保护）", "System/Speicher (geschützt)" },
            { "其他设备", "Andere Geräte" },
            { "全部设备", "Alle Geräte" },
            { "系统设备", "System" },
            { "键盘", "Tastatur" },
            { "已开启", "Ein" },
            { "已关闭", "Aus" },
            { "状态未知", "Status unbekannt" },
            { "未发现设备", "Keine Geräte gefunden" },
            { "部分开启（{0}/{1} 台）", "Teilweise ein ({0} von {1})" },
            { "已启用", "Aktiviert" },
            { "已禁用", "Deaktiviert" },
            { "受保护", "Geschützt" },
            { "可开关", "Schaltbar" },
            { "未知（ProblemCode={0}）", "Unbekannt (ProblemCode={0})" },
            { "设备无法启动（ProblemCode={0}）", "Kann nicht gestartet werden (ProblemCode={0})" },
            { "设备正在移除（ProblemCode={0}）", "Wird entfernt (ProblemCode={0})" },
            { "设备不存在或驱动未就绪（ProblemCode={0}）", "Nicht vorhanden oder Treiber nicht bereit (ProblemCode={0})" },
            { "驱动未安装（ProblemCode={0}）", "Treiber nicht installiert (ProblemCode={0})" },
            { "设备无法正常工作（ProblemCode={0}）", "Funktioniert nicht ordnungsgemäß (ProblemCode={0})" },
            { "驱动损坏或缺失（ProblemCode={0}）", "Treiber beschädigt oder fehlt (ProblemCode={0})" },
            { "设备已被系统停止（ProblemCode={0}）", "Von Windows angehalten (ProblemCode={0})" },
            { "设备未连接（ProblemCode={0}）", "Nicht verbunden (ProblemCode={0})" },
            { "状态读不到（ProblemCode={0}）", "Status nicht lesbar (ProblemCode={0})" },
            { "状态 {0}", "Status {0}" },
            { "未知设备", "Unbekanntes Gerät" },
            { "未命名设备", "Unbenanntes Gerät" },
            { "常规", "Allgemein" },
            { "设备", "Geräte" },
            { "外观与语言", "Darstellung & Sprache" },
            { "托盘与快捷键", "Infobereich & Tastenkürzel" },
            { "关于", "Info" },
            { "本机硬件清单 · 受保护设备只能查看，不能开关", "Hardware dieses PCs · Geschützte Geräte werden nur angezeigt" },
            { "刷新设备", "Aktualisieren" },
            { "雷达", "Radar" },
            { "列表", "Liste" },
            { "启用设备", "Gerät aktivieren" },
            { "禁用设备", "Gerät deaktivieren" },
            { "开机默认状态", "Status beim Start" },
            { "保持原状态", "Aktuellen Status behalten" },
            { "默认开启", "Standardmäßig ein" },
            { "默认关闭", "Standardmäßig aus" },
            { "计划任务（免 UAC）", "Geplante Aufgabe (ohne UAC)" },
            { "每次操作都确认（UAC）", "Jedes Mal bestätigen (UAC)" },
            { "点击托盘图标切换", "Klick zum Umschalten" },
            { "鼠标中键", "Mittlere Maustaste" },
            { "鼠标左键", "Linke Maustaste" },
            { "明暗模式", "Darstellungsmodus" },
            { "跟随系统", "System" },
            { "浅色", "Hell" },
            { "深色", "Dunkel" },
            { "主题色", "Akzentfarbe" },
            { "自定义颜色", "Eigene Farbe" },
            { "选择颜色", "Farbe wählen" },
            { "界面语言", "Sprache" },
            { "托盘图标", "Symbole im Infobereich" },
            { "快捷键", "Tastenkürzel" },
            { "快捷键总开关", "Hauptschalter für Tastenkürzel" },
            { "为设备单独设置快捷键", "Tastenkürzel pro Gerät" },
            { "设置快捷键", "Tastenkürzel festlegen" },
            { "清空", "Löschen" },
            { "启用此设备快捷键", "Tastenkürzel aktivieren" },
            { "全局生效", "Global" },
            { "请先选择可以开关的设备。", "Wählen Sie zuerst ein schaltbares Gerät." },
            { "按下组合键（Esc 取消）", "Tastenkombination drücken (Esc zum Abbrechen)" },
            { "版本 {0}", "Version {0}" },
            { "设备开关与快捷键管理", "Geräte ein-/ausschalten & Tastenkürzel" },
            { "支持与维护", "Support & Wartung" },
            { "设备管理器", "Geräte-Manager" },
            { "查看日志", "Protokoll anzeigen" },
            { "设备名称", "Gerätename" },
            { "类别", "Kategorie" },
            { "状态", "Status" },
            { "保护", "Schutz" },
            { "此类别下没有设备。切换到“全部设备”可查看全部。", "Keine Geräte in dieser Kategorie. „Alle Geräte“ zeigt alle an." },
            { "{0}\r\n{1} 台", "{0}\r\n{1}" },
            { "本机设备", "Dieser PC" },
            { "DevicePilot", "DevicePilot" },
            { "触控板状态：检测中", "Touchpad: wird erkannt…" },
            { "开启触控板", "Touchpad einschalten" },
            { "关闭触控板", "Touchpad ausschalten" },
            { "设置…", "Einstellungen…" },
            { "重新扫描设备", "Erneut scannen" },
            { "打开设备管理器", "Geräte-Manager öffnen" },
            { "隐藏托盘图标", "Symbol im Infobereich ausblenden" },
            { "退出", "Beenden" },
            { "DevicePilot · {0}", "DevicePilot · {0}" },
            { "已识别设备：{0}", "Erkanntes Gerät: {0}" },
            { "设备扫描已完成。", "Gerätescan abgeschlossen." },
            { "{0}状态：{1}", "{0}: {1}" },
            { "开启{0}", "{0} einschalten" },
            { "关闭{0}", "{0} ausschalten" },
            { "设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。", "Geräteaktion fehlgeschlagen oder abgebrochen. Protokoll prüfen oder Status im Geräte-Manager prüfen." },
            { "触控板状态：正在操作…", "Touchpad: läuft…" },
            { "触控板：正在操作…", "Touchpad: läuft…" },
            { "触控板：未识别", "Touchpad: nicht erkannt" },
            { "触控板：{0}（中键单击切换）", "Touchpad: {0} (Mittelklick zum Umschalten)" },
            { "触控板状态：未识别", "Touchpad: nicht erkannt" },
            { "触控板状态：{0}", "Touchpad: {0}" },
            { "触控板{0}", "Touchpad {0}" },
            { "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。", "Das Touchpad ist aus. Zum Einschalten mit der mittleren Maustaste auf das Symbol klicken oder {0} drücken." },
            { "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "Das Touchpad ist ein. Mittelklick oder {0} schaltet es aus; Rechtsklick stellt alle Geräte wieder her." },
            { "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。", "Das Touchpad soll beim Start ein sein, wurde aber wegen des Modus „Jedes Mal bestätigen (UAC)“ nicht automatisch umgeschaltet. Klicken Sie mit der mittleren Maustaste auf das Symbol." },
            { "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。", "Das Touchpad soll beim Start aus sein, wurde aber wegen des Modus „Jedes Mal bestätigen (UAC)“ nicht automatisch umgeschaltet. Klicken Sie mit der mittleren Maustaste auf das Symbol." },
            { "出错：{0}。建议：查看日志后重试。", "Fehler: {0}. Protokoll prüfen und erneut versuchen." },
            { "{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。", "{0}: aktueller Status unbekannt. Rechtsklick für einen neuen Scan oder Gerät in den Einstellungen wählen." },
            { "触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "Touchpad-Status unbekannt (ProblemCode={0}); Vorgang abgebrochen. Rechtsklick für einen neuen Scan oder Treiber im Geräte-Manager prüfen." },
            { "权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。", "Unzureichende Berechtigung; Vorgang abgebrochen. Aktueller Status: {0}. Install-Exe.cmd erneut ausführen oder Berechtigungsmodus ändern." },
            { "操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。", "Vorgang fehlgeschlagen; Details im Protokoll. Aktueller Status: {0}. Rechtsklick für Protokoll oder manuelle Wiederherstellung im Geräte-Manager." },
            { "操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。", "Gerät ist während des Vorgangs verschwunden oder Treiber wurde neu geladen; Status unbekannt. Rechtsklick für einen neuen Scan oder Geräte-Manager prüfen." },
            { "操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。", "Ergebnis nicht bestätigt; der Vorgang läuft möglicherweise noch. Tatsächlicher Status: {0}. Kurz warten und Symbol prüfen oder Protokoll ansehen." },
            { "找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。", "Touchpad nicht gefunden. Der Treiber ist möglicherweise noch nicht geladen oder das Gerät wurde vom System entfernt. Rechtsklick für einen neuen Scan, manuelle Auswahl auf der Seite „Geräte“ in den Einstellungen oder Treiber im Geräte-Manager prüfen." },
            { "检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。", "Mehrere mögliche Touchpads erkannt; Ziel nicht bestimmbar, Vorgang abgebrochen. Zielgerät in den Einstellungen wählen." },
            { "手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。", "Das manuell gewählte Touchpad ist derzeit nicht sichtbar. Ihre Auswahl bleibt bestehen, es wurde nichts automatisch umgeschaltet. Verbinden Sie es erneut oder wählen Sie es in den Einstellungen neu." },
            { "安装成功", "Installation erfolgreich" },
            { "卸载成功", "Deinstallation erfolgreich" },
            { "开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。", "Der Autostart konnte nicht geschrieben werden; das Symbol startet nach einem Neustart nicht automatisch.\r\nRegistrierungsrechte prüfen und Installation erneut ausführen oder Autostart in den Einstellungen aktivieren." },
            { "安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。", "Installation abgeschlossen, aber das Programm im Infobereich konnte nicht starten.\r\nDevicePilot.exe doppelklicken, um es manuell zu starten." },
            { "托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。", "Die Auswahl der Tray-Symbole konnte nicht gespeichert werden, daher kehren nach einem Neustart die bisherigen Symbole zurück.\r\nPrüfen Sie die Schreibberechtigung für den Programmordner und führen Sie das Installationsprogramm erneut aus oder passen Sie sie in den Einstellungen an." },
            { "开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。", "Der Autostart konnte nicht entfernt werden; das Symbol startet nach einem Neustart weiterhin.\r\nIn den Einstellungen deaktivieren oder TouchpadTray im Task-Manager unter Autostart deaktivieren." },
            { "计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。", "Die geplanten Aufgaben wurden nicht gelöscht (UAC abgebrochen?).\r\nDie drei Dell-G15-Touchpad-*-Aufgaben manuell in der Aufgabenplanung löschen." },
            { "设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。", "Der Gerätescan ist fehlgeschlagen oder hat das Zeitlimit überschritten; die Liste wurde nicht aktualisiert. Klicken Sie auf „Aktualisieren“ und prüfen Sie bei wiederholtem Fehlschlag das Protokoll." },
            { "设备扫描", "Gerätescan" },
            { "请先选择设备。", "Wählen Sie zuerst ein Gerät." },
            { "设备管理", "Geräteverwaltung" },
            { "这是键盘、磁盘或系统关键设备，只能查看，不能禁用。", "Dies ist eine Tastatur, Festplatte oder ein kritisches Systemgerät. DevicePilot zeigt es nur an; es kann hier nicht deaktiviert werden." },
            { "设备保护", "Geräteschutz" },
            { "设备已经处于启用状态。", "Das Gerät ist bereits aktiviert." },
            { "设备已经处于禁用状态。", "Das Gerät ist bereits deaktiviert." },
            { "确定要启用此设备吗？\r\n{0}", "Dieses Gerät aktivieren?\r\n{0}" },
            { "确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。", "Dieses Gerät deaktivieren?\r\n{0}\r\nSie können es jederzeit wieder aktivieren." },
            { "确认设备操作", "Geräteaktion bestätigen" },
            { "操作失败或已取消。请确认你有管理员权限，且该设备支持开关。", "Aktion fehlgeschlagen oder abgebrochen. Administratorrechte und Geräteunterstützung prüfen." },
            { "开机自启", "Bei Anmeldung starten" },
            { "外接鼠标时自动禁用触控板", "Touchpad bei externer Maus deaktivieren" },
            { "操作进行中，请稍候。", "Vorgang läuft, bitte warten." },
            { "设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。", "Gerätestatus unbekannt (ProblemCode={0}); Vorgang abgebrochen. Prüfen Sie den Treiber im Geräte-Manager." },
            { "开机自启设置失败，未做更改。请检查注册表权限后重试。", "Autostart bei Anmeldung konnte nicht geändert werden; es wurde nichts geändert. Prüfen Sie die Registrierungsberechtigungen und versuchen Sie es erneut." },
            { "操作进行中，请稍候再退出。", "Vorgang läuft, bitte vor dem Beenden warten." },
            { "操作已完成，设备状态已确认。", "Fertig. Gerätestatus bestätigt." },
            { "设备已启用：{0}", "Gerät aktiviert: {0}" },
            { "设备已禁用：{0}", "Gerät deaktiviert: {0}" },
            { "触控板：{0}（左键单击切换）", "Touchpad: {0} (Linksklick zum Umschalten)" },
            { "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。", "Das Touchpad ist aus. Zum Einschalten auf das Symbol klicken oder {0} drücken." },
            { "触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。", "Das Touchpad ist derzeit deaktiviert. Öffnen Sie die Einstellungen oder nutzen Sie „Alle Geräte wiederherstellen“, um es zu aktivieren." },
            { "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。", "Das Touchpad ist ein. Linksklick oder {0} schaltet es aus; Rechtsklick stellt alle Geräte wieder her." },
            { "计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。", "Die geplanten Aufgaben wurden nicht registriert (UAC abgebrochen?).\r\nUmschalten schlägt im Modus „Geplante Aufgabe“ fehl; Installation erneut ausführen und UAC bestätigen oder in den Einstellungen auf „Jedes Mal bestätigen (UAC)“ wechseln." },
            { "设为目标触控板", "Als Touchpad verwenden" },
            { "已设为目标触控板。", "Wird jetzt als Touchpad verwendet." },
            { "快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。", "Tastenkürzel konnte nicht registriert werden; eine andere App verwendet es möglicherweise. Wählen Sie eine andere Kombination und versuchen Sie es erneut." },
            { "权限模式（仅触控板）", "Berechtigungsmodus (nur Touchpad)" },
            { "选择托盘图标", "Symbole im Infobereich auswählen" },
            { "勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）：", "Wählen Sie die Gerätesymbole für den Infobereich (später in den Einstellungen änderbar):" },
            { "确定并安装", "Installieren" },
            { "保持当前配置", "Einstellungen behalten" },
            { "DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*", "DevicePilot-Konfiguration (*.ini)|*.ini|Alle Dateien (*.*)|*.*" },
            { "仅设置窗口内", "Nur im Einstellungsfenster" },
            { "全局", "Global" },
            { "共 {0} 行 · 日志文件 {1} KB", "{0} Zeilen · Protokolldatei {1} KB" },
            { "发现新版本 {0}", "Neue Version {0} verfügbar" },
            { "导入失败，现有配置未更改：{0}", "Import fehlgeschlagen, aktuelle Einstellungen unverändert: {0}" },
            { "导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？", "Der Import überschreibt Ihre aktuellen Einstellungen (sie werden vorher gesichert und lassen sich durch Import der Sicherung wiederherstellen). Importierte Automatisierungsregeln und Tastenkürzel gelten sofort. Fortfahren?" },
            { "导入配置", "Einstellungen importieren" },
            { "导出失败：{0}", "Export fehlgeschlagen: {0}" },
            { "导出配置", "Einstellungen exportieren" },
            { "还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。", "Noch keine Tastenkürzel festgelegt. Wählen Sie oben ein Gerät und legen Sie eines fest; es erscheint dann hier." },
            { "已停用", "Deaktiviert" },
            { "已复制到剪贴板（设备 ID 和用户路径已隐藏）", "In Zwischenablage kopiert (Geräte-IDs und Benutzerpfade maskiert)" },
            { "已是最新版本（{0}）。", "Sie verwenden die neueste Version ({0})." },
            { "已设置的快捷键", "Festgelegte Tastenkürzel" },
            { "当前版本 {0}", "Aktuelle Version {0}" },
            { "恢复全部设备", "Alle Geräte wiederherstellen" },
            { "恢复完成：成功 {0} 个，失败 {1} 个。", "Wiederherstellung abgeschlossen: {0} erfolgreich, {1} fehlgeschlagen." },
            { "打开下载页", "Downloadseite öffnen" },
            { "搜索设备…", "Geräte suchen…" },
            { "检查更新", "Nach Updates suchen" },
            { "检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。", "Prüfung auf Updates fehlgeschlagen. GitHub ist möglicherweise nicht erreichbar; versuchen Sie es später erneut oder öffnen Sie die Projektseite manuell." },
            { "正在检查…", "Wird geprüft…" },
            { "没有被禁用的设备，无需恢复。", "Keine Geräte deaktiviert; nichts wiederherzustellen." },
            { "确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。", "Gesamtes Protokoll löschen? Dies kann nicht rückgängig gemacht werden, betrifft aber weder Gerätestatus noch Einstellungen." },
            { "稍后再说", "Später" },
            { "运行日志", "Protokoll" },
            { "这个文件不是 DevicePilot 配置，未做任何更改。", "Diese Datei ist keine DevicePilot-Konfiguration; es wurde nichts geändert." },
            { "无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。", "Diese Datei konnte nicht gelesen werden. Es wurde nichts geändert. Prüfen Sie, ob sie verwendet wird oder ob Sie keine Leseberechtigung haben." },
            { "配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。", "Die Einstellungsdatei war beschädigt oder nicht erkennbar, daher werden die Standardeinstellungen verwendet. Die Originaldatei wurde als {0} gesichert." },
            { "配置已导入并生效。", "Einstellungen importiert und angewendet." },
            { "配置已导入并生效。原配置已备份为 {0}。", "Einstellungen importiert und angewendet. Vorherige Einstellungen als {0} gesichert." },
            { "配置已导出。", "Einstellungen exportiert." },
            { "（无发行说明）", "(Keine Versionshinweise)" },
            { "暂无日志。运行和设备操作记录会显示在这里。", "Das Protokoll ist leer. Aktivität und Geräteaktionen erscheinen hier." },
            { "刷新", "Aktualisieren" },
            { "复制全部", "Alles kopieren" },
            { "清空日志", "Protokoll löschen" },
            { "打开日志文件夹", "Protokollordner öffnen" },
            { "没有匹配的设备，换个关键词试试", "Keine übereinstimmenden Geräte. Versuchen Sie ein anderes Stichwort." },
            { "正在刷新…", "Aktualisierung…" },
            { "与其他设备冲突", "Konflikt mit einem anderen Gerät" },
            { "共 {0} 台 · 显示 {1} 台", "{0} Geräte · {1} angezeigt" },
            { "切换触控板", "Touchpad umschalten" },
            { "打开项目主页", "Projektseite öffnen" },
            { "未识别到触控板", "Touchpad nicht erkannt" },
            { "在日志中查找…", "Im Protokoll suchen…" },
            { "查找", "Suchen" },
            { "显示", "Anzeige" },
            { "扫描失败，请重试", "Scan fehlgeschlagen, bitte erneut versuchen" },
            { "未找到匹配内容，换个关键词试试", "Keine Treffer. Versuchen Sie ein anderes Stichwort." },
            { "第 {0}/{1} 处匹配 · 第 {2} 行", "Treffer {0} von {1} · Zeile {2}" },
            { "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示", "Letzte 512 KB: {0} Zeilen · Datei {1} KB · älteres Protokoll nicht angezeigt" },
            { "复制失败，请重试", "Kopieren fehlgeschlagen; bitte erneut versuchen" },
            { "清空日志失败，请稍后重试", "Protokoll konnte nicht geleert werden; später erneut versuchen" },
            { "打开日志文件夹失败，请稍后重试", "Protokollordner konnte nicht geöffnet werden; später erneut versuchen" },
            { "…（本行过长，显示时已截断）", "… (Zeile zu lang; Anzeige gekürzt)" },
            { "日志读取失败，请稍后重试", "Protokoll konnte nicht gelesen werden; später erneut versuchen" },
            { "配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。", "Einstellungen konnten nicht gespeichert werden; Änderungen wirken möglicherweise nicht. Prüfen Sie die Schreibberechtigung des Programmordners." },
            { "最近操作", "Letzte Aktionen" },
            { "暂无操作记录。设备启用或禁用后会显示在这里。", "Noch keine Aktionen. Hier erscheinen Geräte, die ein- oder ausgeschaltet wurden." },
            { "启用", "Aktivieren" },
            { "禁用", "Deaktivieren" },
            { "成功", "Erfolg" },
            { "失败", "Fehler" },
            { "托盘", "Infobereich" },
            { "设置页", "Einstellungen" },
            { "恢复全部", "Alle wiederherstellen" },
            { "外接鼠标", "Externe Maus" },
            { "开机默认", "Standard beim Start" },
            { "等待主键…（Esc 取消）", "Warte auf die Haupttaste… (Esc zum Abbrechen)" },
            { "请同时按住 Ctrl、Alt、Shift 或 Win，再按主键", "Halten Sie Strg, Alt, Umschalt oder Win und drücken Sie die Haupttaste" },
            { "✓ {0} 可用，按 Enter 确认（Esc 取消）", "✓ {0} ist verfügbar — Eingabe zum Bestätigen (Esc zum Abbrechen)" },
            { "⚠ 与 {0} 的快捷键冲突，请换一个组合键", "⚠ Konflikt mit dem Tastenkürzel für {0}; wählen Sie eine andere Kombination" },
            { "⚠ {0} 为系统保留组合键，无法注册", "⚠ {0} ist von Windows reserviert und kann nicht registriert werden" },
            { "⚠ {0} 已被其他程序占用，请换一个组合键", "⚠ {0} wird bereits von einer anderen App verwendet; wählen Sie eine andere Kombination" },
            { "确定", "Bestätigen" },
            { "取消", "Abbrechen" },
            { "触控板：{0}（中键或 {1} 切换）", "Touchpad: {0} (Mittelklick oder {1})" },
            { "触控板：{0}（左键或 {1} 切换）", "Touchpad: {0} (Linksklick oder {1})" },
            { "触控板状态：{0} · {1}", "Touchpad: {0} · {1}" },
            { "{0}：{1}", "{0}: {1}" },
            { "搜索设置", "Einstellungen suchen" },
            { "没有匹配的设置，换个关键词试试", "Keine übereinstimmenden Einstellungen. Versuchen Sie ein anderes Stichwort." },
            { "当前页面", "Aktuelle Seite" },
            { "当前视图", "Aktuelle Ansicht" },
            { "托盘图标：{0}", "Symbol im Infobereich: {0}" },
            { "输入关键词搜索设置，上下键选择，Enter 打开", "Stichwort eingeben, um Einstellungen zu suchen. Mit Auf/Ab auswählen, Enter öffnet" },
            { "输入关键词筛选设备", "Stichwort eingeben, um Geräte zu filtern" },
            { "设备列表", "Geräteliste" },
            { "设备类别雷达", "Radar der Gerätekategorien" },
            { "上下键选择设备，Enter 启用或禁用选中设备", "Mit Auf/Ab ein Gerät auswählen. Enter aktiviert oder deaktiviert es" },
            { "左右键选择类别，Enter 打开该类别", "Mit Links/Rechts eine Kategorie auswählen. Enter öffnet sie" },
            { "清空搜索", "Suche löschen" },
            { "选择设备", "Gerät auswählen" },
            { "搜索结果", "Suchergebnisse" },
            { "按 Ctrl+{0} 切换到此页", "Mit Strg+{0} zu dieser Seite wechseln" },
            { "电源", "Stromversorgung" },
            { "插电时触控板", "Touchpad bei Netzbetrieb" },
            { "用电池时触控板", "Touchpad im Akkubetrieb" },
            { "保持不变", "Unverändert lassen" },
            { "自动开启", "Automatisch einschalten" },
            { "自动关闭", "Automatisch ausschalten" },
            { "未检测到电池，此项不可用。", "Kein Akku erkannt – diese Option ist nicht verfügbar." },
            { "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "Die Stromquelle hat sich geändert, aber der Modus „Jedes Mal bestätigen (UAC)“ hat eine automatische Änderung des Touchpads verhindert." },
            { "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。", "Der Status der externen Maus hat sich geändert, aber der Modus „Jedes Mal bestätigen (UAC)“ hat eine automatische Änderung des Touchpads verhindert." },
            { "权限被拒绝，排队的操作已取消，不会再次弹出 UAC。", "Die Berechtigung wurde verweigert, daher wurde der wartende Vorgang abgebrochen und UAC wird nicht erneut angezeigt." },
            { "另一个 DevicePilot 进程正在操作设备，请稍候再试。", "Ein anderer DevicePilot-Prozess steuert gerade ein Gerät. Bitte versuchen Sie es gleich erneut." },
            { "需先启动托盘程序，才能调整类别图标。", "Starten Sie zuerst den Infobereich, um Kategorie-Symbole zu ändern." },
            { "快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。", "Tastenkürzel gespeichert. Der Infobereich läuft nicht; es wird beim Start automatisch registriert." },
            { "命令行", "Befehlszeile" },
            { "⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ Die importierten Einstellungen enthalten doppelte Tastenkürzel: {0}. Ändern Sie sie unter „Infobereich & Tastenkürzel“, sonst funktionieren möglicherweise nicht alle." },
            { "⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。", "⚠ Das Limit für Tastenkürzel (64) ist erreicht. Löschen Sie zuerst das Tastenkürzel eines Geräts." },
            { "快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。", "Tastenkürzel gespeichert, aber der Hauptschalter für Tastenkürzel ist aus. Schalten Sie ihn ein, damit es wirkt." },
            { "⚠ 这个按键不能用作快捷键主键，请换一个组合键", "⚠ Diese Taste kann nicht als Haupttaste verwendet werden; wählen Sie eine andere Kombination" },
            { "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。", "⚠ Die Einstellungen enthalten doppelte Tastenkürzel: {0}. Ändern Sie sie unter „Infobereich & Tastenkürzel“, sonst funktionieren möglicherweise nicht alle." },
            { "注册失败", "Registrierung fehlgeschlagen" },
            { "触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。", "Der Touchpad-Status ist unbekannt. Rechtsklick für einen neuen Gerätescan oder Treiber im Geräte-Manager prüfen." },
            { "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。", "Sie können das Touchpad auch mit der {0} über das Symbol im Infobereich umschalten; Rechtsklick stellt alle Geräte wieder her." },
            { "可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。", "Wählen Sie auf der Seite „Geräte“ ein Gerät und klicken Sie auf „Als Touchpad verwenden“, oder prüfen Sie den Treiber im Geräte-Manager." },
            { "状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。", "Bei unbekanntem Status Rechtsklick auf das Symbol im Infobereich für einen neuen Scan oder Treiber im Geräte-Manager prüfen." },
            { "未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。", "Keine Geräte gefunden. Klicken Sie auf „Aktualisieren“ oder prüfen Sie den Geräte-Manager." },
            { "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。", "Wiederherstellung abgeschlossen: {0} erfolgreich, {1} fehlgeschlagen. Protokoll prüfen oder fehlgeschlagene Geräte im Geräte-Manager manuell aktivieren." },
            { "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。", "Das Touchpad ist ein. {0} schaltet es aus; Rechtsklick stellt alle Geräte wieder her." },
            { "托盘图标已隐藏，可在“托盘与快捷键”页重新显示。", "Das Symbol im Infobereich ist ausgeblendet. Auf der Seite „Infobereich & Tastenkürzel“ lässt es sich wieder anzeigen." },
        }; return de; } }
}

// ---------- 配置（TouchpadTray.ini，与 exe 同目录） ----------
// 配置键全表（22 个已知键，保存时按此顺序落盘）：
//   DeviceId（空或含反斜杠的 PnP 实例 ID，<=512 字符）、
//   DeviceIdManual（0/1）、HotkeyModifiers（1..15 位掩码）、
//   HotkeyKey（合法虚拟键码）、HotkeyEnabled（0/1）、
//   TouchpadHotkeyMigrated（0/1）、AutoDisableWithMouse（0/1）、
//   PowerPluggedTouchpad / PowerBatteryTouchpad / StartupState
//   （keep/enable/disable）、PermissionMode（task/uac）、
//   ClickButton（middle/left）、Language（system/zh-CN/zh-TW/en/
//   ja/ko/es/fr/de）、Theme（system/light/dark，旧版 custom 迁移）、
//   AccentMode（system/custom）、AccentHex（#RRGGBB，#RGB 自动展开）、
//   ShowTrayIcon / ShowMouseTrayIcon / ShowMicrophoneTrayIcon /
//   ShowSpeakerTrayIcon / ShowCameraTrayIcon（0/1）、
//   DeviceHotkey（可多行，Base64 设备 ID|mods,key,global,enabled，
//   旧三段格式补 enabled=1，最多 64 条）。
// 加载口径：键名与枚举值大小写不敏感并归一为规范写法，布尔接受
// 0/1/true/false；非法值逐项回退（保留默认值或先前合法值），绝不
// 因一行写错把默认开的开关关掉。未知键（新版配置降级打开等）
// 原样保留并在保存时写回，不丢未来版本的设置；注释不保留。
internal class AppConfig
{
    // 配置同步锁：Save、DeviceHotkeys 字典读写都在锁内进行，
    // 避免后台线程保存/识别与 UI 线程改快捷键并发时枚举踩踏或集合被修改。
    // 外部代码不要直接碰 DeviceHotkeys 字典，统一走下面的封装方法。
    private readonly object syncRoot = new object();
    // 实例序号（全局递增）：两份配置之间拷贝/采用时按序号
    // 定序同时取两把锁，反向并发拷贝也不会死锁
    private static int nextInstanceId;
    private readonly int instanceId =
        System.Threading.Interlocked.Increment(ref nextInstanceId);
    private readonly Dictionary<string,string> deviceHotkeys = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    // 未知键保留：键名（原始大小写）-> 整行值，按首次出现顺序写回。
    // 上限防垃圾文件把配置撑大；已知键永不进这里。
    private readonly Dictionary<string,string> unknownValues =
        new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> unknownOrder = new List<string>();
    // 上次加载/成功落盘时的快照：Save 时只把「相对基线改过的字段」
    // 合并到磁盘现文件上，托盘/CLI/管理员子进程各持一份旧副本时
    // 后保存者不会把先保存者的改动整表覆盖回去。null=无基线全量写。
    private AppConfig baseline;
    // 标量/快捷键代次：每次经属性或封装方法改动递增。Save 快照时
    // 记下代次，IO 期间若又有改动，Adopt 时保留新改动不被旧快照
    // 吞掉（见 SaveCore 的合并回填），下一次 Save 再落盘。
    private long mutationGeneration;
    // 同实例 Save 串行门：只串行化 Save 本身，IO 期间不持
    // syncRoot，后台改标量/读快捷键不被文件 IO 堵住。
    private readonly object saveGate = new object();
    // 未知键因条数/长度/字符上限被截断（原文件有、内存没留全）：
    // 保存时拒绝落盘，避免静默丢弃未来版本设置（见 SaveCore）。
    private bool unknownTruncated;

    // 启动加载发现配置文件损坏/无法识别且已备份时的备份文件名，
    // 托盘/独立设置启动后据此提示用户一次（显示后清掉）；
    // 同一损坏内容只备份一次、只提示一次，不每次启动刷屏。
    public static string CorruptBackupName;

    // 返回快捷键绑定的快照副本，调用方枚举副本不受并发修改影响
    public Dictionary<string,string> SnapshotDeviceHotkeys()
    {
        lock (syncRoot)
            return new Dictionary<string,string>(deviceHotkeys, StringComparer.OrdinalIgnoreCase);
    }

    public bool TryGetDeviceHotkey(string deviceId, out string value)
    {
        value = null;
        if (String.IsNullOrEmpty(deviceId)) return false;
        lock (syncRoot) return deviceHotkeys.TryGetValue(deviceId, out value);
    }

    // 写入/覆盖绑定，返回是否实际写入：新设备且已达 64 条上限时
    // 拒绝写入（保存净化会任意丢一条，绝不能静默丢掉别人的绑定），
    // 调用方据此明确提示用户先清空一个
    public bool SetDeviceHotkey(string deviceId, string value)
    {
        string canonical;
        if (!IsValidDeviceId(deviceId, false)
            || !TryCanonicalHotkeyValue(value, out canonical)) return false;
        lock (syncRoot)
        {
            if (!deviceHotkeys.ContainsKey(deviceId)
                && deviceHotkeys.Count >= 64) return false;
            deviceHotkeys[deviceId] = canonical;
            mutationGeneration++;
            return true;
        }
    }

    // 仅当尚无绑定时写入（旧版快捷键迁移用），返回是否实际写入
    public bool TryAddDeviceHotkey(string deviceId, string value)
    {
        string canonical;
        if (!IsValidDeviceId(deviceId, false)
            || !TryCanonicalHotkeyValue(value, out canonical)) return false;
        lock (syncRoot)
        {
            if (deviceHotkeys.ContainsKey(deviceId)
                || deviceHotkeys.Count >= 64) return false;
            deviceHotkeys[deviceId] = canonical;
            mutationGeneration++;
            return true;
        }
    }

    public bool RemoveDeviceHotkey(string deviceId)
    {
        if (String.IsNullOrEmpty(deviceId)) return false;
        lock (syncRoot)
        {
            bool removed = deviceHotkeys.Remove(deviceId);
            if (removed) mutationGeneration++;
            return removed;
        }
    }

    // 绑定随目标设备迁移（目标切换/ID 变化共用）：新设备已有绑定
    // 时不覆盖、旧绑定保留；迁移在同一把锁内完成，先删后加也不会
    // 因 64 条上限被拒（净条数不变）。返回是否实际迁移。
    public bool MoveDeviceHotkey(string oldId, string newId)
    {
        if (String.IsNullOrEmpty(oldId) || String.IsNullOrEmpty(newId)
            || String.Equals(oldId, newId,
                StringComparison.OrdinalIgnoreCase)) return false;
        lock (syncRoot)
        {
            string value;
            if (!deviceHotkeys.TryGetValue(oldId, out value)
                || deviceHotkeys.ContainsKey(newId)) return false;
            deviceHotkeys.Remove(oldId);
            deviceHotkeys[newId] = value;
            mutationGeneration++;
            return true;
        }
    }
    // 标量一律走属性：setter 在 syncRoot 内赋值并递增代次，
    // Save 的快照/Adopt 与并发改动同锁协调，IO 期间的新改动
    // 不会被合并结果覆盖丢失。getter 同锁读，防撕裂读。
    private string deviceId = "";
    public string DeviceId                    // 手动指定/已识别的设备实例 ID，空=自动识别
    {
        get { lock (syncRoot) return deviceId; }
        set { lock (syncRoot) { deviceId = value; mutationGeneration++; } }
    }
    // DeviceId 是否用户在设置里手动指定的：手动指定不可见时保留原选择、
    // 绝不自动改选到别的触控板（外接触控板拔掉不能把目标偷偷换成内置的）；
    // 自动识别记住的 ID 失效时才允许改选唯一最高分候选并迁移快捷键。
    // 旧版配置没有此键，按自动识别处理，与旧行为一致。
    private bool deviceIdManual = false;
    public bool DeviceIdManual
    {
        get { lock (syncRoot) return deviceIdManual; }
        set { lock (syncRoot) { deviceIdManual = value; mutationGeneration++; } }
    }
    private int hotkeyModifiers = 0x0002 | 0x0001; // Ctrl+Alt
    public int HotkeyModifiers
    {
        get { lock (syncRoot) return hotkeyModifiers; }
        set { lock (syncRoot) { hotkeyModifiers = value; mutationGeneration++; } }
    }
    private int hotkeyKey = 0x54;              // T
    public int HotkeyKey
    {
        get { lock (syncRoot) return hotkeyKey; }
        set { lock (syncRoot) { hotkeyKey = value; mutationGeneration++; } }
    }
    private bool hotkeyEnabled = true;         // 快捷键总开关
    public bool HotkeyEnabled
    {
        get { lock (syncRoot) return hotkeyEnabled; }
        set { lock (syncRoot) { hotkeyEnabled = value; mutationGeneration++; } }
    }
    private bool touchpadHotkeyMigrated = false;
    public bool TouchpadHotkeyMigrated
    {
        get { lock (syncRoot) return touchpadHotkeyMigrated; }
        set { lock (syncRoot) { touchpadHotkeyMigrated = value; mutationGeneration++; } }
    }
    private bool autoDisableWithMouse = false; // 外接鼠标时自动禁用触控板
    public bool AutoDisableWithMouse
    {
        get { lock (syncRoot) return autoDisableWithMouse; }
        set { lock (syncRoot) { autoDisableWithMouse = value; mutationGeneration++; } }
    }
    private string powerPluggedTouchpad = "keep"; // 插电时触控板 keep/enable/disable
    public string PowerPluggedTouchpad
    {
        get { lock (syncRoot) return powerPluggedTouchpad; }
        set { lock (syncRoot) { powerPluggedTouchpad = value; mutationGeneration++; } }
    }
    private string powerBatteryTouchpad = "keep"; // 用电池时触控板 keep/enable/disable
    public string PowerBatteryTouchpad
    {
        get { lock (syncRoot) return powerBatteryTouchpad; }
        set { lock (syncRoot) { powerBatteryTouchpad = value; mutationGeneration++; } }
    }
    private string startupState = "keep";      // keep / enable / disable
    public string StartupState
    {
        get { lock (syncRoot) return startupState; }
        set { lock (syncRoot) { startupState = value; mutationGeneration++; } }
    }
    private string permissionMode = "task";    // task=计划任务免UAC / uac=每次操作都确认（UAC）
    public string PermissionMode
    {
        get { lock (syncRoot) return permissionMode; }
        set { lock (syncRoot) { permissionMode = value; mutationGeneration++; } }
    }
    private string clickButton = "middle";     // 托盘切换按键 middle / left
    public string ClickButton
    {
        get { lock (syncRoot) return clickButton; }
        set { lock (syncRoot) { clickButton = value; mutationGeneration++; } }
    }
    private string language = "system";
    public string Language
    {
        get { lock (syncRoot) return language; }
        set { lock (syncRoot) { language = value; mutationGeneration++; } }
    }
    private string theme = "system";
    public string Theme
    {
        get { lock (syncRoot) return theme; }
        set { lock (syncRoot) { theme = value; mutationGeneration++; } }
    }
    private string accentMode = "system";
    public string AccentMode
    {
        get { lock (syncRoot) return accentMode; }
        set { lock (syncRoot) { accentMode = value; mutationGeneration++; } }
    }
    private string accentHex = "#0A84FF";
    public string AccentHex
    {
        get { lock (syncRoot) return accentHex; }
        set { lock (syncRoot) { accentHex = value; mutationGeneration++; } }
    }
    private bool showTrayIcon = true;
    public bool ShowTrayIcon
    {
        get { lock (syncRoot) return showTrayIcon; }
        set { lock (syncRoot) { showTrayIcon = value; mutationGeneration++; } }
    }
    private bool showMouseTrayIcon = false;
    public bool ShowMouseTrayIcon
    {
        get { lock (syncRoot) return showMouseTrayIcon; }
        set { lock (syncRoot) { showMouseTrayIcon = value; mutationGeneration++; } }
    }
    private bool showMicrophoneTrayIcon = false;
    public bool ShowMicrophoneTrayIcon
    {
        get { lock (syncRoot) return showMicrophoneTrayIcon; }
        set { lock (syncRoot) { showMicrophoneTrayIcon = value; mutationGeneration++; } }
    }
    private bool showSpeakerTrayIcon = false;
    public bool ShowSpeakerTrayIcon
    {
        get { lock (syncRoot) return showSpeakerTrayIcon; }
        set { lock (syncRoot) { showSpeakerTrayIcon = value; mutationGeneration++; } }
    }
    private bool showCameraTrayIcon = false;
    public bool ShowCameraTrayIcon
    {
        get { lock (syncRoot) return showCameraTrayIcon; }
        set { lock (syncRoot) { showCameraTrayIcon = value; mutationGeneration++; } }
    }

    private static string ConfigPath
    {
        get { return Path.Combine(Path.GetDirectoryName(Program.ExePath), "TouchpadTray.ini"); }
    }

    public static string ConfigFilePath { get { return ConfigPath; } }

    // ---------- 字段校验（加载/保存共用同一口径） ----------

    // 设备实例 ID：PnP ID 恒含反斜杠（HID\...、ACPI\...、
    // SWD\MMDEVAPI\...）；不含反斜杠的垃圾值（如 DeviceId=x）
    // 不算合法，控制字符/等号一律拒绝，防落盘时注入新配置行
    public static bool IsValidDeviceId(string value, bool allowEmpty)
    {
        if (String.IsNullOrEmpty(value)) return allowEmpty;
        if (value.Length > 512 || value.IndexOf('\\') < 0) return false;
        foreach (char ch in value)
            if (Char.IsControl(ch) || ch == '=') return false;
        return true;
    }

    // 合法主键：排除鼠标键与修饰键本身（录制界面也录不出这些），
    // 其余虚拟键码放行，系统保留组合由录制/注册路径另行提示
    public static bool IsValidHotkeyKey(int key)
    {
        if (key < 1 || key > 255) return false;
        switch (key)
        {
            case 1: case 2: case 4: case 5: case 6:       // 鼠标键
            case 16: case 17: case 18:                    // Shift/Ctrl/Alt
            case 91: case 92:                             // Win
            case 160: case 161: case 162: case 163:
            case 164: case 165:                           // 左右修饰键
            case 229: case 231:                           // IME 处理键/Packet，不是实体主键
            case 255: return false;
            default: return true;
        }
    }

    private static bool TryParseBool(string value, out bool result)
    {
        result = false;
        if (value == "1"
            || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        { result = true; return true; }
        if (value == "0"
            || String.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    // 枚举值大小写不敏感匹配，返回规范写法；不匹配返回 null
    private static string CanonicalEnum(string value, params string[] allowed)
    {
        if (value == null) return null;
        foreach (string item in allowed)
            if (String.Equals(value, item, StringComparison.OrdinalIgnoreCase))
                return item;
        return null;
    }

    private static readonly string[] LanguageValues = new string[] {
        "system", "zh-CN", "zh-TW", "en", "ja", "ko", "es", "fr", "de" };
    private static readonly string[] SceneValues = new string[] {
        "keep", "enable", "disable" };

    // 主题色归一为 #RRGGBB（大写）；#RGB 展开；其余返回 null
    private static string NormalizeAccentHex(string value)
    {
        if (value == null) return null;
        if (Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}$"))
            return "#" + value.Substring(1).ToUpperInvariant();
        if (Regex.IsMatch(value, "^#[0-9A-Fa-f]{3}$"))
            return ("#" + value[1] + value[1] + value[2] + value[2]
                + value[3] + value[3]).ToUpperInvariant();
        return null;
    }

    // 快捷键绑定值归一：mods,key,global[,enabled]，旧三段补 enabled=1；
    // mods 必须 1..15（录制要求至少一个修饰键，0 修饰的全局单键
    // 会吞掉正常打字）、主键合法、标志只能 0/1
    private static bool TryCanonicalHotkeyValue(string value, out string canonical)
    {
        canonical = null;
        if (String.IsNullOrEmpty(value)) return false;
        string[] parts = value.Split(',');
        int mods, key;
        if ((parts.Length != 3 && parts.Length != 4)
            || !Int32.TryParse(parts[0].Trim(), out mods)
            || mods < 1 || mods > 15
            || !Int32.TryParse(parts[1].Trim(), out key)
            || !IsValidHotkeyKey(key)
            || (parts[2].Trim() != "0" && parts[2].Trim() != "1")
            || (parts.Length == 4
                && parts[3].Trim() != "0" && parts[3].Trim() != "1"))
            return false;
        canonical = mods + "," + key + "," + parts[2].Trim() + ","
            + (parts.Length == 3 ? "1" : parts[3].Trim());
        return true;
    }

    // 已知键名归一（大小写不敏感）；未知键返回 null
    private static string CanonicalKey(string key)
    {
        switch (key.ToLowerInvariant())
        {
            case "deviceid": return "DeviceId";
            case "deviceidmanual": return "DeviceIdManual";
            case "hotkeymodifiers": return "HotkeyModifiers";
            case "hotkeykey": return "HotkeyKey";
            case "hotkeyenabled": return "HotkeyEnabled";
            case "touchpadhotkeymigrated": return "TouchpadHotkeyMigrated";
            case "autodisablewithmouse": return "AutoDisableWithMouse";
            case "powerpluggedtouchpad": return "PowerPluggedTouchpad";
            case "powerbatterytouchpad": return "PowerBatteryTouchpad";
            case "startupstate": return "StartupState";
            case "permissionmode": return "PermissionMode";
            case "clickbutton": return "ClickButton";
            case "language": return "Language";
            case "theme": return "Theme";
            case "accentmode": return "AccentMode";
            case "accenthex": return "AccentHex";
            case "showtrayicon": return "ShowTrayIcon";
            case "showmousetrayicon": return "ShowMouseTrayIcon";
            case "showmicrophonetrayicon": return "ShowMicrophoneTrayIcon";
            case "showspeakertrayicon": return "ShowSpeakerTrayIcon";
            case "showcameratrayicon": return "ShowCameraTrayIcon";
            case "devicehotkey": return "DeviceHotkey";
            default: return null;
        }
    }

    // 把内存中的字段净化为可落盘的合法值：枚举非法回退默认、
    // DeviceId 非法清空、快捷键非法条目剔除。保存前对工作副本
    // 执行，保证写出的文件重读后与内存一致、绝不注入额外配置行。
    private void NormalizeInPlace()
    {
        if (!IsValidDeviceId(DeviceId, true)) DeviceId = "";
        if (DeviceId == null) DeviceId = "";
        if (DeviceId.Length == 0) DeviceIdManual = false;
        if (HotkeyModifiers < 1 || HotkeyModifiers > 15) HotkeyModifiers = 3;
        if (!IsValidHotkeyKey(HotkeyKey)) HotkeyKey = 0x54;
        PowerPluggedTouchpad = CanonicalEnum(PowerPluggedTouchpad, SceneValues) ?? "keep";
        PowerBatteryTouchpad = CanonicalEnum(PowerBatteryTouchpad, SceneValues) ?? "keep";
        StartupState = CanonicalEnum(StartupState, SceneValues) ?? "keep";
        PermissionMode = CanonicalEnum(PermissionMode, "task", "uac") ?? "task";
        ClickButton = CanonicalEnum(ClickButton, "middle", "left") ?? "middle";
        Language = CanonicalEnum(Language, LanguageValues) ?? "system";
        string theme = CanonicalEnum(Theme, "system", "light", "dark", "custom");
        if (theme == "custom") { Theme = "system"; AccentMode = "custom"; }
        else Theme = theme ?? "system";
        AccentMode = CanonicalEnum(AccentMode, "system", "custom") ?? "system";
        string accent = NormalizeAccentHex(AccentHex);
        if (accent == null)
        {
            // 命名颜色等内存形态统一格式化为 #RRGGBB 再落盘，
            // 否则原样写入后重读会被校验丢弃、回退默认色
            try
            {
                Color color = ColorTranslator.FromHtml(AccentHex);
                accent = String.Format("#{0:X2}{1:X2}{2:X2}",
                    color.R, color.G, color.B);
            }
            catch { accent = "#0A84FF"; }
        }
        AccentHex = accent;
        lock (syncRoot)
        {
            List<string> drop = new List<string>();
            foreach (KeyValuePair<string,string> pair in deviceHotkeys)
            {
                string canonical;
                if (!IsValidDeviceId(pair.Key, false)
                    || !TryCanonicalHotkeyValue(pair.Value, out canonical))
                    drop.Add(pair.Key);
                else if (canonical != pair.Value)
                    drop.Add(pair.Key); // 下面统一重写归一值
            }
            // 先收集再改，避免枚举中修改集合；归一值单独回填
            Dictionary<string,string> rewrite =
                new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in drop)
            {
                string canonical;
                if (IsValidDeviceId(id, false)
                    && TryCanonicalHotkeyValue(deviceHotkeys[id], out canonical))
                    rewrite[id] = canonical;
                deviceHotkeys.Remove(id);
            }
            foreach (KeyValuePair<string,string> pair in rewrite)
                deviceHotkeys[pair.Key] = pair.Value;
            while (deviceHotkeys.Count > 64)
            {
                string last = null;
                foreach (string id in deviceHotkeys.Keys) last = id;
                deviceHotkeys.Remove(last);
            }
        }
    }

    private void CopyScalarsTo(AppConfig target)
    {
        // 两把锁按实例序号定序同时持有再整表拷贝：快照不
        // 混入一半新一半旧的标量组合，反向并发拷贝
        // （A->B 与 B->A）取锁顺序一致不死锁。旧口径恒为
        // 源->目标，反向并发即反序嵌套（反射实测可复现）。
        // 属性 getter/setter 在锁内重入，不再单独竞争。
        // 调用方若已持其中一把锁（如 CloneSnapshot 持源锁、
        // Save 回填持目标锁），须保证已持的是序号较小者或
        // 另一对象未发布——现有调用点均满足（克隆/合并对象
        // 都是新建未发布、序号更大）
        object firstLock = instanceId <= target.instanceId
            ? syncRoot : target.syncRoot;
        object secondLock = instanceId <= target.instanceId
            ? target.syncRoot : syncRoot;
        lock (firstLock)
        lock (secondLock)
        {
        target.DeviceId = DeviceId;
        target.DeviceIdManual = DeviceIdManual;
        target.HotkeyModifiers = HotkeyModifiers;
        target.HotkeyKey = HotkeyKey;
        target.HotkeyEnabled = HotkeyEnabled;
        target.TouchpadHotkeyMigrated = TouchpadHotkeyMigrated;
        target.AutoDisableWithMouse = AutoDisableWithMouse;
        target.PowerPluggedTouchpad = PowerPluggedTouchpad;
        target.PowerBatteryTouchpad = PowerBatteryTouchpad;
        target.StartupState = StartupState;
        target.PermissionMode = PermissionMode;
        target.ClickButton = ClickButton;
        target.Language = Language;
        target.Theme = Theme;
        target.AccentMode = AccentMode;
        target.AccentHex = AccentHex;
        target.ShowTrayIcon = ShowTrayIcon;
        target.ShowMouseTrayIcon = ShowMouseTrayIcon;
        target.ShowMicrophoneTrayIcon = ShowMicrophoneTrayIcon;
        target.ShowSpeakerTrayIcon = ShowSpeakerTrayIcon;
        target.ShowCameraTrayIcon = ShowCameraTrayIcon;
        }
    }

    private AppConfig CloneSnapshot()
    {
        // 全程持本锁：标量/快捷键/未知键取同一时刻快照，
        // 不出现标量已新、快捷键还旧的撕裂组合（setter 与
        // 快捷键封装方法都要取本锁，锁内不会被并发改动）。
        // CopyScalarsTo 内再取本锁为同线程重入，目标为未发布
        // 的新对象，其 setter 取目标锁不与任何线程竞争
        lock (syncRoot)
        {
            AppConfig clone = new AppConfig();
            CopyScalarsTo(clone);
            foreach (KeyValuePair<string,string> pair in deviceHotkeys)
                clone.deviceHotkeys[pair.Key] = pair.Value;
            foreach (string key in unknownOrder)
                clone.AddUnknown(key, unknownValues[key]);
            clone.unknownTruncated = unknownTruncated;
            return clone;
        }
    }

    // 采用另一份配置的全部字段（合并落盘后与磁盘对齐用）
    private void AdoptFrom(AppConfig source)
    {
        // 锁序恒为源 -> 本对象：未知键先在源锁内快照，
        // 再取本锁整表换入。旧口径在本锁内再取源锁，
        // 与 CopyScalarsTo 的源 -> 目标嵌套反序，两条路径
        // 并发作用于同一对对象时有死锁窗口
        List<KeyValuePair<string,string>> unknownSnapshot =
            new List<KeyValuePair<string,string>>();
        bool sourceTruncated;
        lock (source.syncRoot)
        {
            foreach (string key in source.unknownOrder)
                unknownSnapshot.Add(new KeyValuePair<string,string>(
                    key, source.unknownValues[key]));
            sourceTruncated = source.unknownTruncated;
        }
        source.CopyScalarsTo(this);
        Dictionary<string,string> hotkeys = source.SnapshotDeviceHotkeys();
        lock (syncRoot)
        {
            deviceHotkeys.Clear();
            foreach (KeyValuePair<string,string> pair in hotkeys)
                deviceHotkeys[pair.Key] = pair.Value;
            unknownValues.Clear();
            unknownOrder.Clear();
            foreach (KeyValuePair<string,string> pair in unknownSnapshot)
                AddUnknown(pair.Key, pair.Value);
            unknownTruncated = sourceTruncated;
        }
    }

    // 记录未知键（调用方持锁或对象尚未发布）：同键后写覆盖先写，
    // 顺序按首次出现；条数/长度上限防垃圾文件撑大配置
    private void AddUnknown(string key, string value)
    {
        // 超上限/含非法字符的未知键留不全：记截断标记，
        // 保存时拒绝落盘并提示，绝不静默丢弃后假装已保存
        if (key.Length > 128 || value.Length > 1024)
        { unknownTruncated = true; return; }
        foreach (char ch in key)
            if (Char.IsControl(ch) || ch == '=' || ch == ' ')
            { unknownTruncated = true; return; }
        foreach (char ch in value)
            if (Char.IsControl(ch))
            { unknownTruncated = true; return; }
        if (!unknownValues.ContainsKey(key))
        {
            if (unknownOrder.Count >= 128)
            { unknownTruncated = true; return; }
            unknownOrder.Add(key);
        }
        unknownValues[key] = value;
    }

    // 未知键是否被截断（保存拒绝判定与反射实测用）
    internal bool UnknownKeysTruncated
    {
        get { lock (syncRoot) return unknownTruncated; }
    }

    public static AppConfig Load()
    {
        int recognized; bool hasCoreKey; bool readFailed;
        // 启动加载不设文件大小上限：万一配置异常变大，也不能回退默认后被下一次 Save 覆盖掉
        AppConfig config = LoadFromFileCore(ConfigPath, out recognized,
            out hasCoreKey, out readFailed, false);
        CleanupStaleTempFiles();
        // 文件存在且有实际内容、却一个已知键都识别不出（损坏/
        // 被其它内容覆盖/全是未来版本键）：先把原文件备份再用
        // 默认值，绝不让下一次 Save 把原文件无声覆盖掉。
        // 空文件/纯注释不算损坏，不备份不打扰。
        // 读失败（被占用/无权限）不是损坏：不备份不警告，
        // 后续 Save 的合并保护会拒绝盲写覆盖原文件；
        // 纯注释/空文件由 BackupCorruptConfig 内部判定同样不备份。
        if (recognized == 0 && !readFailed)
        {
            string backup = BackupCorruptConfig();
            if (backup != null)
            {
                CorruptBackupName = backup;
                Program.LogWarn("配置文件无法识别，已使用默认设置，原文件备份为 "
                    + backup);
            }
        }
        return config;
    }

    // 清理崩溃残留的保存临时文件（只删一天前的，绝不碰其它
    // 进程正在写的临时文件）
    private static void CleanupStaleTempFiles()
    {
        try
        {
            string dir = Path.GetDirectoryName(ConfigPath);
            // 配置与历史的保存临时文件同口径清理（崩溃残留）
            foreach (string pattern in new string[] {
                "TouchpadTray.ini.*.tmp",
                "TouchpadTray.history.*.tmp" })
            foreach (string temp in Directory.GetFiles(dir, pattern))
            {
                try
                {
                    if (File.GetLastWriteTime(temp)
                        < DateTime.Now.AddDays(-1))
                        File.Delete(temp);
                }
                catch { }
            }
            // 损坏备份有界轮转：配置/历史反复损坏时备份文件
            // 不能无限累积占盘，各保留最近 5 份（导入备份是
            // 用户主动行为生成的不在此列，不动）
            PruneOldBackups(dir, "TouchpadTray.ini.bak-corrupt-*", 5);
            PruneOldBackups(dir, "TouchpadTray.history.bad-*", 5);
        }
        catch { }
    }

    private static void PruneOldBackups(string dir, string pattern,
        int keep)
    {
        try
        {
            string[] files = Directory.GetFiles(dir, pattern);
            if (files.Length <= keep) return;
            Array.Sort(files, delegate(string a, string b)
            {
                DateTime ta, tb;
                try { ta = File.GetLastWriteTimeUtc(a); }
                catch { ta = DateTime.MinValue; }
                try { tb = File.GetLastWriteTimeUtc(b); }
                catch { tb = DateTime.MinValue; }
                return tb.CompareTo(ta); // 新的在前
            });
            for (int i = keep; i < files.Length; i++)
                try { File.Delete(files[i]); } catch { }
        }
        catch { }
    }

    // 备份损坏的配置文件：备份名带内容指纹（长度+FNV 哈希），
    // 同一损坏内容重复启动只备份一次（已存在返回 null 不再提示）。
    // 文件不存在/为空/纯空白返回 null；备份失败记日志返回 null，
    // 后续 Save 失败提示会让用户检查目录权限。
    private static string BackupCorruptConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return null;
            long length = 0;
            uint hash = 2166136261u;
            bool hasContent = false;
            // 纯注释文件（每行 ;/# 开头或空白）不算损坏：
            // 逐字节跟踪行首状态，只有非注释行出现非空白
            // 字节才算有实际内容。BOM 字节不算内容。
            bool lineStart = true;   // 本行尚未遇到非空白字节
            bool commentLine = false;
            using (FileStream stream = new FileStream(ConfigPath,
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                // 指纹只算前 8MB（长度仍记全长）：损坏文件异常
                // 变大时不在启动路径上整文件读一遍拖慢启动
                length = stream.Length;
                byte[] buffer = new byte[8192];
                int read;
                long hashed = 0;
                while (hashed < 8 * 1024 * 1024
                    && (read = stream.Read(buffer, 0,
                        (int)Math.Min(buffer.Length,
                            8 * 1024 * 1024 - hashed))) > 0)
                {
                    hashed += read;
                    for (int i = 0; i < read; i++)
                    {
                        hash ^= buffer[i];
                        hash *= 16777619u;
                        byte b = buffer[i];
                        if (b == (byte)'\n')
                        { lineStart = true; commentLine = false; continue; }
                        if (b <= 32) continue; // 空白不算内容
                        if (b == 0xEF || b == 0xBB || b == 0xBF
                            || b == 0xFF || b == 0xFE)
                            continue; // BOM 字节不算内容
                        if (lineStart)
                        {
                            lineStart = false;
                            commentLine = b == (byte)';' || b == (byte)'#';
                            if (!commentLine) hasContent = true;
                        }
                        else if (!commentLine) hasContent = true;
                    }
                }
            }
            if (length == 0 || !hasContent) return null;
            string backupName = "TouchpadTray.ini.bak-corrupt-"
                + length + "-" + hash.ToString("x8");
            string backupPath = Path.Combine(
                Path.GetDirectoryName(ConfigPath), backupName);
            if (File.Exists(backupPath)) return null;
            if (length > 64 * 1024 * 1024)
            {
                // 异常巨大的损坏文件不整份复制（防磁盘被备份
                // 撑满）：只留日志说明，后续保存仍受合并保护
                Program.LogWarn("损坏配置文件异常巨大（" + length
                    + " 字节），未做整份备份");
                return null;
            }
            // 先复制到临时名再改名：磁盘满/中途失败不留半截
            // 备份冒充完整备份（半截备份会让下次启动以为已备份）
            string tempBackup = backupPath + "."
                + Process.GetCurrentProcess().Id + ".tmp";
            try
            {
                File.Copy(ConfigPath, tempBackup, false);
                File.Move(tempBackup, backupPath);
            }
            catch
            {
                try { File.Delete(tempBackup); } catch { }
                throw;
            }
            return backupName;
        }
        catch (Exception ex)
        {
            Program.LogError("损坏配置备份失败：" + ex.Message);
            return null;
        }
    }

    // 从指定文件导入配置：与启动加载共用同一套逐项校验，非法值逐项回退默认。
    // recognized 返回识别到的已知配置键个数（按不同键计数、只算
    // 值合法的键，重复行不重复计），hasCoreKey 表示是否含合法
    // 核心键；导入方要求 recognized>=3 且含核心键，避免一行
    // ShowFooTrayIcon=1 之类的无关文件被当成 DevicePilot 配置。
    // readFailed 区分「读不到文件」（被占用/无权限/超限）与
    // 「读到了但不是本程序配置」，提示文案不同。
    public static AppConfig LoadFromFile(string path, out int recognized,
        out bool hasCoreKey, out bool readFailed)
    {
        return LoadFromFileCore(path, out recognized, out hasCoreKey,
            out readFailed, true);
    }

    public static AppConfig LoadFromFile(string path, out int recognized,
        out bool hasCoreKey)
    {
        bool readFailed;
        return LoadFromFileCore(path, out recognized, out hasCoreKey,
            out readFailed, true);
    }

    // 有界逐行读配置：按 BOM 识别 UTF-8/UTF-16（记事本另存
    // Unicode 也能读），无 BOM 按 UTF-8。单行上限 8192 字符
    // （超长行截断后按损坏行忽略其尾部）、总读取上限约
    // 400 万字符/10 万行，超限停止读取并记日志——已读到的
    // 合法键照常生效，不因文件尾部垃圾整份回退默认。
    private static System.Collections.Generic.IEnumerable<string>
        ReadConfigLines(string path)
    {
        using (FileStream stream = new FileStream(path,
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (StreamReader reader = new StreamReader(stream,
            Encoding.UTF8, true))
        {
            StringBuilder line = new StringBuilder();
            char[] buffer = new char[4096];
            long totalChars = 0;
            int lineCount = 0;
            bool truncated = false;
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalChars += read;
                if (totalChars > 4000000) { truncated = true; break; }
                for (int i = 0; i < read; i++)
                {
                    char ch = buffer[i];
                    if (ch == '\n')
                    {
                        yield return line.ToString();
                        line.Length = 0;
                        if (++lineCount > 100000)
                        {
                            truncated = true;
                            break;
                        }
                    }
                    else if (ch != '\r' && line.Length < 8192)
                        line.Append(ch);
                }
                if (truncated) break;
            }
            if (!truncated && line.Length > 0)
                yield return line.ToString();
            if (truncated)
                Program.LogWarn("配置文件异常巨大，已有界读取前部内容，"
                    + "超出部分忽略：" + path);
        }
    }

    private static AppConfig LoadFromFileCore(string path, out int recognized,
        out bool hasCoreKey, out bool readFailed, bool enforceSizeLimit)
    {
        recognized = 0;
        hasCoreKey = false;
        readFailed = false;
        AppConfig config = new AppConfig();
        try
        {
            if (!File.Exists(path))
            {
                config.baseline = config.CloneSnapshot();
                return config;
            }
            // 导入文件大小上限 1MB：正常导出配置只有几 KB，超限直接拒绝识别
            if (enforceSizeLimit && new FileInfo(path).Length > 1024 * 1024)
            {
                Program.LogWarn("配置导入拒绝：文件超过 1MB 上限：" + path);
                readFailed = true;
                config.baseline = config.CloneSnapshot();
                return config;
            }
            HashSet<string> recognizedKeys = new HashSet<string>(StringComparer.Ordinal);
            bool accentModeSeen = false;
            // 有界流式读取（见 ReadConfigLines）：启动加载不设
            // 文件大小拒绝上限，但读取本身有界——损坏/被塞入
            // 巨大内容时不能整文件进内存把启动拖崩；正常配置
            // 只有几 KB，上限内识别结果与整读一致
            foreach (string rawLine in ReadConfigLines(path))
            {
                string line = rawLine.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                string rawKey = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                string key = CanonicalKey(rawKey);
                if (key == null)
                {
                    // 未知键保留（未来版本设置降级不丢），但不计数、
                    // 不算核心键，无关文件靠它凑不够导入门槛
                    config.AddUnknown(rawKey, value);
                    continue;
                }
                // 逐项校验：值合法才赋值并计数；非法值保留默认值/
                // 先前合法值（重复行后写非法不覆盖先写合法）
                bool boolValue;
                int intValue;
                string enumValue;
                switch (key)
                {
                    case "DeviceId":
                        if (IsValidDeviceId(value, true))
                        {
                            config.DeviceId = value;
                            recognizedKeys.Add(key);
                            if (value.Length > 0) hasCoreKey = true;
                        }
                        break;
                    case "DeviceIdManual":
                        if (TryParseBool(value, out boolValue))
                        { config.DeviceIdManual = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "HotkeyModifiers":
                        if (Int32.TryParse(value, out intValue)
                            && intValue >= 1 && intValue <= 15)
                        { config.HotkeyModifiers = intValue; recognizedKeys.Add(key); }
                        break;
                    case "HotkeyKey":
                        if (Int32.TryParse(value, out intValue)
                            && IsValidHotkeyKey(intValue))
                        { config.HotkeyKey = intValue; recognizedKeys.Add(key); }
                        break;
                    case "HotkeyEnabled":
                        if (TryParseBool(value, out boolValue))
                        {
                            config.HotkeyEnabled = boolValue;
                            recognizedKeys.Add(key);
                            hasCoreKey = true;
                        }
                        break;
                    case "TouchpadHotkeyMigrated":
                        if (TryParseBool(value, out boolValue))
                        { config.TouchpadHotkeyMigrated = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "AutoDisableWithMouse":
                        if (TryParseBool(value, out boolValue))
                        { config.AutoDisableWithMouse = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "PowerPluggedTouchpad":
                        enumValue = CanonicalEnum(value, SceneValues);
                        if (enumValue != null)
                        { config.PowerPluggedTouchpad = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "PowerBatteryTouchpad":
                        enumValue = CanonicalEnum(value, SceneValues);
                        if (enumValue != null)
                        { config.PowerBatteryTouchpad = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "StartupState":
                        enumValue = CanonicalEnum(value, SceneValues);
                        if (enumValue != null)
                        { config.StartupState = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "PermissionMode":
                        enumValue = CanonicalEnum(value, "task", "uac");
                        if (enumValue != null)
                        {
                            config.PermissionMode = enumValue;
                            recognizedKeys.Add(key);
                            hasCoreKey = true;
                        }
                        break;
                    case "ClickButton":
                        enumValue = CanonicalEnum(value, "middle", "left");
                        if (enumValue != null)
                        { config.ClickButton = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "Language":
                        enumValue = CanonicalEnum(value, LanguageValues);
                        if (enumValue != null)
                        {
                            config.Language = enumValue;
                            recognizedKeys.Add(key);
                            hasCoreKey = true;
                        }
                        break;
                    case "Theme":
                        // custom 是旧版「主题+主题色」合并写法，迁移见下
                        enumValue = CanonicalEnum(value,
                            "system", "light", "dark", "custom");
                        if (enumValue != null)
                        { config.Theme = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "AccentMode":
                        enumValue = CanonicalEnum(value, "system", "custom");
                        if (enumValue != null)
                        {
                            config.AccentMode = enumValue;
                            accentModeSeen = true;
                            recognizedKeys.Add(key);
                        }
                        break;
                    case "AccentHex":
                        enumValue = NormalizeAccentHex(value);
                        if (enumValue != null)
                        { config.AccentHex = enumValue; recognizedKeys.Add(key); }
                        break;
                    case "ShowTrayIcon":
                        if (TryParseBool(value, out boolValue))
                        { config.ShowTrayIcon = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "ShowMouseTrayIcon":
                        if (TryParseBool(value, out boolValue))
                        { config.ShowMouseTrayIcon = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "ShowMicrophoneTrayIcon":
                        if (TryParseBool(value, out boolValue))
                        { config.ShowMicrophoneTrayIcon = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "ShowSpeakerTrayIcon":
                        if (TryParseBool(value, out boolValue))
                        { config.ShowSpeakerTrayIcon = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "ShowCameraTrayIcon":
                        if (TryParseBool(value, out boolValue))
                        { config.ShowCameraTrayIcon = boolValue; recognizedKeys.Add(key); }
                        break;
                    case "DeviceHotkey":
                        // 条数上限 64，设备 ID 合法，绑定值合法；
                        // 不合规条目逐条丢弃且不计数，存入归一值
                        if (TryParseDeviceHotkeyLine(value, config))
                            recognizedKeys.Add(key);
                        break;
                }
            }
            recognized = recognizedKeys.Count;
            // 旧版 Theme=custom 表示自定义主题色：仅当文件没有
            // 显式 AccentMode 时才迁移为 AccentMode=custom，
            // 新文件里显式写的 AccentMode=system 必须被尊重
            if (config.Theme == "custom")
            {
                config.Theme = "system";
                if (!accentModeSeen) config.AccentMode = "custom";
            }
            // 手动指定标记没有设备 ID 时无意义，清掉避免界面误报
            if (config.DeviceId.Length == 0) config.DeviceIdManual = false;
        }
        catch (Exception ex)
        {
            // 读失败（被占用/无权限）：回退默认并标记，导入方据此
            // 提示「无法读取」；启动方靠 Save 合并保护原文件不被覆盖
            Program.LogError("配置读取失败，使用默认配置：" + ex.Message);
            recognized = 0;
            hasCoreKey = false;
            readFailed = true;
            config = new AppConfig();
        }
        config.baseline = config.CloneSnapshot();
        return config;
    }

    // 解析一行 DeviceHotkey=Base64(设备ID)|mods,key,global[,enabled]
    private static bool TryParseDeviceHotkeyLine(string value, AppConfig config)
    {
        string[] parts = value.Split('|');
        if (parts.Length < 2) return false;
        try
        {
            // 严格 UTF-8 解码：坏字节直接拒绝，不产生替换符垃圾 ID
            string id = new UTF8Encoding(false, true)
                .GetString(Convert.FromBase64String(parts[0].Trim()));
            string data = parts.Length == 2 ? parts[1]
                : String.Join(",", parts, 1, parts.Length - 1);
            string canonical;
            if (!IsValidDeviceId(id, false)
                || !TryCanonicalHotkeyValue(data, out canonical))
                return false;
            lock (config.syncRoot)
            {
                if (!config.deviceHotkeys.ContainsKey(id)
                    && config.deviceHotkeys.Count >= 64)
                    return false;
                config.deviceHotkeys[id] = canonical;
            }
            return true;
        }
        catch { return false; }
    }

    // 保存配置，返回是否落盘成功；失败只写日志，提示由调用方决定
    // （托盘气泡 / 弹窗 / 导入导出错误），绝不静默假装已保存。
    // 合并语义：只把相对基线改过的字段写到磁盘现文件上，
    // 其它进程（CLI/管理员子进程/独立设置）先保存的改动不被覆盖；
    // 落盘后本实例采用合并结果，与磁盘保持一致。
    public bool Save()
    {
        return SaveCore(false);
    }

    // 导入专用保存：整表替换当前配置（导入语义就是覆盖），
    // 不做基线合并；调用方须先备份当前配置
    public bool SaveForImport()
    {
        return SaveCore(true);
    }

    private bool SaveCore(bool forceReplace)
    {
        // 同实例 Save 串行化走 saveGate；syncRoot 只在快照与
        // Adopt 的瞬间持有，文件 IO 期间后台改标量/快捷键
        // 不被堵住。IO 期间的新改动靠代次检测保留（见下）。
        lock (saveGate)
        {
        Mutex mutex = null;
        bool mutexAcquired = false;
        string tempPath = null;
        try
        {
            // 快照与代次同锁取得：代次之后的一切改动都不在
            // 本次落盘内容里，Adopt 时必须原样保留
            AppConfig current;
            long snapshotGeneration;
            AppConfig baseSnapshot;
            lock (syncRoot)
            {
                current = CloneSnapshot();
                snapshotGeneration = mutationGeneration;
                baseSnapshot = baseline;
            }
            if (current.UnknownKeysTruncated)
            {
                // 未知键超上限被截断：落盘会静默丢弃未来版本
                // 设置，拒绝保存并明确记日志（调用方按保存
                // 失败提示），原文件不动。导入整表替换同样
                // 拒绝：导入文件未知键超限时整份不导入，
                // 现有配置保持不变，不静默丢一部分。
                Program.LogError("配置保存中止：配置文件含超出保留上限"
                    + "的未知设置项，为避免静默丢弃未覆盖原文件。"
                    + "建议：检查 TouchpadTray.ini 中过长或过多的"
                    + "未知配置行。");
                return false;
            }
            mutexAcquired = TryAcquireConfigMutex(out mutex);
            // 净化前留一份原始快照：Adopt 回填 diff 以它为准，
            // 净化改动本身不被误判成 IO 期间的新改动回填旧值
            AppConfig rawSnapshot = current.CloneSnapshot();
            current.NormalizeInPlace();
            AppConfig merged;
            if (forceReplace || baseSnapshot == null
                || !File.Exists(ConfigPath))
            {
                merged = current;
            }
            else
            {
                int recognized; bool hasCoreKey; bool readFailed;
                AppConfig fresh = LoadFromFileCore(ConfigPath,
                    out recognized, out hasCoreKey, out readFailed, false);
                if (readFailed)
                {
                    // 现文件读不到（被占用/无权限）：盲写可能覆盖
                    // 一份完好的配置，宁可报保存失败让用户检查
                    Program.LogError("配置保存中止：现有配置文件无法读取，"
                        + "未覆盖原文件");
                    return false;
                }
                if (fresh.UnknownKeysTruncated)
                {
                    // 磁盘现文件的未知键超上限留不全：合并落盘
                    // 会把它们静默丢掉，拒绝保存保原文件
                    Program.LogError("配置保存中止：现有配置文件含超出"
                        + "保留上限的未知设置项，为避免静默丢弃"
                        + "未覆盖原文件。");
                    return false;
                }
                merged = fresh;
                if (!ApplyDiff(merged, baseSnapshot, current))
                {
                    // 新增快捷键合并时被 64 条上限等拒绝：如实报保存
                    // 失败且不落盘，绝不丢掉新绑定还假装已保存
                    Program.LogError("配置保存中止：快捷键合并失败"
                        + "（可能已达 64 条上限），未覆盖原文件");
                    return false;
                }
                merged.NormalizeInPlace();
            }
            tempPath = WriteConfigFile(merged);
            tempPath = null;
            lock (syncRoot)
            {
                if (mutationGeneration == snapshotGeneration)
                {
                    AdoptFrom(merged);
                }
                else
                {
                    // IO 期间有新改动：先采用合并结果，再把
                    // 快照之后改过的字段（相对快照的 diff）
                    // 回填到本实例保留，下一次 Save 落盘；
                    // 基线只对齐磁盘已落盘的合并结果，
                    // 新改动相对基线的 diff 不丢失。
                    AppConfig latest = CloneSnapshot();
                    AdoptFrom(merged);
                    if (!ApplyDiff(this, rawSnapshot, latest))
                    {
                        // 回填失败只可能因 IO 期间新增快捷键撞
                        // 64 条上限（磁盘现文件已被其它进程填满）：
                        // 这条新绑定还没落盘，绝不能静默丢掉还
                        // 报保存成功。直接保留进内存（暂时超上限，
                        // 本段在 syncRoot 内直写字典安全），下一
                        // 次 Save 合并时如实报失败提示用户
                        Dictionary<string,string> rawHotkeys =
                            rawSnapshot.SnapshotDeviceHotkeys();
                        foreach (KeyValuePair<string,string> pair
                            in latest.SnapshotDeviceHotkeys())
                        {
                            string rawValue;
                            if ((!rawHotkeys.TryGetValue(pair.Key,
                                    out rawValue)
                                || rawValue != pair.Value)
                                && !deviceHotkeys.ContainsKey(pair.Key))
                                deviceHotkeys[pair.Key] = pair.Value;
                        }
                        Program.LogWarn("配置保存期间新增的快捷键绑定"
                            + "已保留在内存中，但快捷键总数已达上限，"
                            + "下一次保存可能失败，请清空一个绑定。");
                    }
                }
                baseline = merged.CloneSnapshot();
            }
            return true;
        }
        catch (Exception ex)
        {
            Program.LogError("配置保存失败：" + ex.Message);
            if (tempPath != null) try { File.Delete(tempPath); } catch { }
            return false;
        }
        finally
        {
            if (mutex != null)
            {
                if (mutexAcquired)
                    try { mutex.ReleaseMutex(); } catch { }
                try { mutex.Dispose(); } catch { }
            }
        }
        }
    }

    // 把 current 相对 baseline 改过的字段应用到 merged（磁盘现值）：
    // 同字段两边都改时后保存者胜；快捷键增/改/删逐条合并；
    // 未知键以磁盘现文件为准（手改/新版写入的不被旧副本带回）
    // 返回 false 表示有改动没能合并进去（如新增快捷键撞 64 条
    // 上限），调用方必须中止保存报失败，不能静默丢改动
    private static bool ApplyDiff(AppConfig merged, AppConfig baseline,
        AppConfig current)
    {
        if (baseline.DeviceId != current.DeviceId) merged.DeviceId = current.DeviceId;
        if (baseline.DeviceIdManual != current.DeviceIdManual) merged.DeviceIdManual = current.DeviceIdManual;
        if (baseline.HotkeyModifiers != current.HotkeyModifiers) merged.HotkeyModifiers = current.HotkeyModifiers;
        if (baseline.HotkeyKey != current.HotkeyKey) merged.HotkeyKey = current.HotkeyKey;
        if (baseline.HotkeyEnabled != current.HotkeyEnabled) merged.HotkeyEnabled = current.HotkeyEnabled;
        if (baseline.TouchpadHotkeyMigrated != current.TouchpadHotkeyMigrated) merged.TouchpadHotkeyMigrated = current.TouchpadHotkeyMigrated;
        if (baseline.AutoDisableWithMouse != current.AutoDisableWithMouse) merged.AutoDisableWithMouse = current.AutoDisableWithMouse;
        if (baseline.PowerPluggedTouchpad != current.PowerPluggedTouchpad) merged.PowerPluggedTouchpad = current.PowerPluggedTouchpad;
        if (baseline.PowerBatteryTouchpad != current.PowerBatteryTouchpad) merged.PowerBatteryTouchpad = current.PowerBatteryTouchpad;
        if (baseline.StartupState != current.StartupState) merged.StartupState = current.StartupState;
        if (baseline.PermissionMode != current.PermissionMode) merged.PermissionMode = current.PermissionMode;
        if (baseline.ClickButton != current.ClickButton) merged.ClickButton = current.ClickButton;
        if (baseline.Language != current.Language) merged.Language = current.Language;
        if (baseline.Theme != current.Theme) merged.Theme = current.Theme;
        if (baseline.AccentMode != current.AccentMode) merged.AccentMode = current.AccentMode;
        if (baseline.AccentHex != current.AccentHex) merged.AccentHex = current.AccentHex;
        if (baseline.ShowTrayIcon != current.ShowTrayIcon) merged.ShowTrayIcon = current.ShowTrayIcon;
        if (baseline.ShowMouseTrayIcon != current.ShowMouseTrayIcon) merged.ShowMouseTrayIcon = current.ShowMouseTrayIcon;
        if (baseline.ShowMicrophoneTrayIcon != current.ShowMicrophoneTrayIcon) merged.ShowMicrophoneTrayIcon = current.ShowMicrophoneTrayIcon;
        if (baseline.ShowSpeakerTrayIcon != current.ShowSpeakerTrayIcon) merged.ShowSpeakerTrayIcon = current.ShowSpeakerTrayIcon;
        if (baseline.ShowCameraTrayIcon != current.ShowCameraTrayIcon) merged.ShowCameraTrayIcon = current.ShowCameraTrayIcon;
        Dictionary<string,string> baseHotkeys = baseline.SnapshotDeviceHotkeys();
        Dictionary<string,string> currentHotkeys = current.SnapshotDeviceHotkeys();
        foreach (KeyValuePair<string,string> pair in currentHotkeys)
        {
            string baseValue;
            if (!baseHotkeys.TryGetValue(pair.Key, out baseValue)
                || baseValue != pair.Value)
                if (!merged.SetDeviceHotkey(pair.Key, pair.Value))
                    return false;
        }
        foreach (string id in baseHotkeys.Keys)
            if (!currentHotkeys.ContainsKey(id))
                merged.RemoveDeviceHotkey(id);
        return true;
    }

    // 跨进程保存锁：托盘/独立设置/CLI/管理员子进程共用一把，
    // 串行化「读现文件-合并-替换」全过程。ACL 只放行当前用户/
    // 管理员组/SYSTEM（见 Program.CreateRestrictedMutex），同会话
    // 其它用户不能抢占阻塞保存。拿不到锁（超时/被抢占）时仍继续
    // 保存——基线合并已大幅缩小覆盖窗口，不能因锁问题让设置
    // 永远存不上；成败仍由落盘结果决定。
    private static bool TryAcquireConfigMutex(out Mutex mutex)
    {
        mutex = null;
        try
        {
            bool createdNew;
            mutex = Program.CreateRestrictedMutex(
                "DevicePilotConfigMutex", false, out createdNew);
            // 等待上限 500ms：UI 线程 Save 不被其它进程久冻；
            // 拿不到仍继续保存（基线合并缩小覆盖窗口）
            try { return mutex.WaitOne(500); }
            catch (AbandonedMutexException) { return true; }
        }
        catch
        {
            if (mutex != null) try { mutex.Dispose(); } catch { }
            mutex = null;
            return false;
        }
    }

    // 原子落盘：先写同目录临时文件并刷盘，再 Replace/Move 替换，
    // 崩溃/断电不截断原配置；临时名带进程 ID+随机后缀，
    // 多进程同时保存互不踩踏。失败时自行清理临时文件后重抛。
    private static string WriteConfigFile(AppConfig config)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("; TouchpadTray 配置文件");
        sb.AppendLine("DeviceId=" + config.DeviceId);
        sb.AppendLine("DeviceIdManual=" + (config.DeviceIdManual ? "1" : "0"));
        sb.AppendLine("HotkeyModifiers=" + config.HotkeyModifiers);
        sb.AppendLine("HotkeyKey=" + config.HotkeyKey);
        sb.AppendLine("HotkeyEnabled=" + (config.HotkeyEnabled ? "1" : "0"));
        sb.AppendLine("TouchpadHotkeyMigrated=" + (config.TouchpadHotkeyMigrated ? "1" : "0"));
        sb.AppendLine("AutoDisableWithMouse=" + (config.AutoDisableWithMouse ? "1" : "0"));
        sb.AppendLine("PowerPluggedTouchpad=" + config.PowerPluggedTouchpad);
        sb.AppendLine("PowerBatteryTouchpad=" + config.PowerBatteryTouchpad);
        sb.AppendLine("StartupState=" + config.StartupState);
        sb.AppendLine("PermissionMode=" + config.PermissionMode);
        sb.AppendLine("ClickButton=" + config.ClickButton);
        sb.AppendLine("Language=" + config.Language);
        sb.AppendLine("Theme=" + config.Theme);
        sb.AppendLine("AccentMode=" + config.AccentMode);
        sb.AppendLine("AccentHex=" + config.AccentHex);
        sb.AppendLine("ShowTrayIcon=" + (config.ShowTrayIcon ? "1" : "0"));
        sb.AppendLine("ShowMouseTrayIcon=" + (config.ShowMouseTrayIcon ? "1" : "0"));
        sb.AppendLine("ShowMicrophoneTrayIcon=" + (config.ShowMicrophoneTrayIcon ? "1" : "0"));
        sb.AppendLine("ShowSpeakerTrayIcon=" + (config.ShowSpeakerTrayIcon ? "1" : "0"));
        sb.AppendLine("ShowCameraTrayIcon=" + (config.ShowCameraTrayIcon ? "1" : "0"));
        foreach (KeyValuePair<string,string> hotkey
            in config.SnapshotDeviceHotkeys())
            sb.AppendLine("DeviceHotkey="
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(hotkey.Key))
                + "|" + hotkey.Value);
        // 未知键原样写回（未来版本设置不因降级保存丢失）
        lock (config.syncRoot)
        {
            foreach (string key in config.unknownOrder)
                sb.AppendLine(key + "=" + config.unknownValues[key]);
        }
        string tempPath = ConfigPath + "." + Process.GetCurrentProcess().Id
            + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (FileStream stream = new FileStream(tempPath,
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(preamble, 0, preamble.Length);
                stream.Write(body, 0, body.Length);
                // 刷到磁盘再替换：断电时要么旧文件完好、要么新文件完整
                stream.Flush(true);
            }
            if (File.Exists(ConfigPath))
                File.Replace(tempPath, ConfigPath, null);
            else
            {
                try { File.Move(tempPath, ConfigPath); }
                catch (IOException)
                {
                    // 检查与移动之间被其它进程建了文件：改走替换
                    if (File.Exists(ConfigPath))
                        File.Replace(tempPath, ConfigPath, null);
                    else throw;
                }
            }
            return null;
        }
        catch
        {
            try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public string HotkeyText()
    {
        return Program.FormatHotkey(HotkeyModifiers, HotkeyKey);
    }

    // 触控板绑定组合文案：有绑定显示绑定；旧版尚未迁移时显示旧版
    // 组合（迁移后即成为绑定）；已迁移但绑定被清空时返回空串，
    // 调用方据此不提快捷键，绝不拿旧组合冒充仍可按
    public string TouchpadHotkeyText()
    {
        string value;
        if (TryGetDeviceHotkey(DeviceId, out value))
        {
            string[] parts = value.Split(','); int modifiers, key;
            if (parts.Length >= 2
                && Int32.TryParse(parts[0], out modifiers)
                && Int32.TryParse(parts[1], out key))
                return Program.FormatHotkey(modifiers, key);
        }
        return TouchpadHotkeyMigrated ? "" : HotkeyText();
    }

    // 触控板绑定是否为已启用+全局（托盘提示/启动气泡是否可提
    // 「按组合键切换」的依据；是否真注册成功由 Program 再核对）
    public bool HasEnabledGlobalTouchpadHotkey()
    {
        string value;
        if (!TryGetDeviceHotkey(DeviceId, out value)) return false;
        string[] parts = value.Split(',');
        return parts.Length >= 4 && parts[2] == "1" && parts[3] == "1";
    }
}


// ---------- 设备候选 ----------
internal class DeviceCandidate
{
    public string Id;
    public string Name;
    public string Category;
    public bool Protected;
    public int Code;   // ProblemCode：0=启用 22=禁用
    public int Score;
}

// ---------- 设备识别与分类（纯函数：不碰 WMI/UI/配置，可反射实测） ----------
// 安全口径集中在这里，ScanDevices（触控板候选）、ScanAllDevices（全设备
// 清单）、管理员子进程复查（SetPnpDeviceState 走 ScanAllDevices）共用同一
// 套判定，保证「清单里显示触控板」与「主开关能识别它」永远一致：
// 1. 受保护类最先判定，名称/ID 再像触控板也不得绕过；
// 2. 只有白名单类别（触控板/鼠标/麦克风/扬声器/音频端点/摄像头）可操作，
//    其余一律受保护只显示；音频只认端点，控制器（MEDIA）受保护，
//    禁用端点不会全机无声；
// 3. 信号冲突（名称同时像键盘/鼠标又像触控板等）身份不明确，拒绝归入
//    触控板，宁可让用户在设备管理器处理，也不误禁用键盘。
internal static class DeviceClassifier
{
    // 触控板候选挑选结果（ResolveDevice 据此做日志/配置/快捷键副作用）
    public const int PickNone = 0;           // 无可用候选
    public const int PickUseConfigured = 1;  // 用配置里记住的设备
    public const int PickMigrateToTop = 2;   // 自动记住的 ID 失效，改选唯一最高分
    public const int PickUseTop = 3;         // 无配置，用唯一最高分
    public const int PickTieRefuse = 4;      // 多个候选并列最高分，拒绝猜
    public const int PickManualMissing = 5;  // 手动指定的设备不可见，保留不改选

    // 名称词表：覆盖 Windows 各语言的设备名。中文系统精密触控板叫
    // 「HID 兼容触摸板」，只认「触控板」会漏掉所有非 Synaptics 机器。
    private static readonly string[] TouchpadNameTokens = new string[] {
        "touchpad", "touch pad", "touch-pad", "clickpad", "click pad",
        "trackpad", "track pad", "触控板", "触摸板", "觸控板", "觸摸板",
        "タッチパッド", "터치패드", "panel táctil", "pavé tactile" };
    private static readonly string[] KeyboardNameTokens = new string[] {
        "keyboard", "键盘", "鍵盤", "キーボード", "키보드",
        "teclado", "clavier", "tastatur" };
    private static readonly string[] MouseNameTokens = new string[] {
        "mouse", "鼠标", "滑鼠", "マウス", "마우스",
        "ratón", "souris", "maus" };
    private static readonly string[] MicrophoneNameTokens = new string[] {
        "microphone", "麦克风", "麥克風", "话筒", "話筒", "マイク",
        "마이크", "micrófono", "mikrofon" };
    private static readonly string[] SpeakerNameTokens = new string[] {
        "speaker", "扬声器", "揚聲器", "headphone", "earphone",
        "耳机", "耳機", "耳塞", "音箱", "喇叭", "スピーカー",
        "ヘッドホン", "스피커", "헤드폰", "altavoz", "auricular",
        "haut-parleur", "casque", "lautsprecher", "kopfhörer" };
    // Image 类里混着扫描仪/一体机：名称像扫描/打印的绝不归摄像头，
    // 否则用户禁用「摄像头」会把扫描仪一起关掉还以为是相机。
    private static readonly string[] ScannerPrinterNameTokens = new string[] {
        "scanner", "scan", "扫描", "掃描", "スキャナ", "스캐너",
        "escáner", "printer", "打印机", "印表機", "プリンタ",
        "프린터", "impresora", "imprimante", "drucker" };

    private static bool ContainsAny(string text, string[] tokens)
    {
        if (String.IsNullOrEmpty(text)) return false;
        foreach (string token in tokens)
            if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        return false;
    }

    public static bool IsTouchpadName(string name)
    {
        return ContainsAny(name, TouchpadNameTokens);
    }

    public static bool IsKeyboardName(string name)
    {
        return ContainsAny(name, KeyboardNameTokens);
    }

    public static bool IsMouseName(string name)
    {
        return ContainsAny(name, MouseNameTokens);
    }

    // ID 里的分段标记（如 &COL02\、VEN_06CB&）：两侧不能是字母数字，
    // 免得序列号里恰好含 COL02/VEN_06CB 字样被误认成集合/厂商标记。
    private static bool HasIdToken(string id, string token)
    {
        if (String.IsNullOrEmpty(id)) return false;
        int index = 0;
        while (index <= id.Length - token.Length)
        {
            int found = id.IndexOf(token, index,
                StringComparison.OrdinalIgnoreCase);
            if (found < 0) return false;
            bool leftOk = found == 0
                || !Char.IsLetterOrDigit(id[found - 1]);
            int after = found + token.Length;
            bool rightOk = after >= id.Length
                || !Char.IsLetterOrDigit(id[after]);
            if (leftOk && rightOk) return true;
            index = found + 1;
        }
        return false;
    }

    // 已知触控板厂商标记：Synaptics(06CB)/ELAN/Synaptics(SYNA)/Alps/
    // 微软精密触控板(MSFT)，及 ACPI 枚举的 ELAN/SYN/ALP 前缀 ID。
    // 只作名称已确认时的加分，单独出现不构成候选（同厂商也做键盘/触摸屏）。
    private static bool HasTouchpadVendorId(string id)
    {
        return HasIdToken(id, "VEN_06CB") || HasIdToken(id, "VEN_ELAN")
            || HasIdToken(id, "VEN_SYNA") || HasIdToken(id, "VEN_ALPS")
            || HasIdToken(id, "VEN_MSFT")
            || ContainsAny(id, new string[] { "\\ELAN", "\\SYN", "\\ALP" });
    }

    // 受保护 PNPClass：键盘、磁盘、网卡、显示、系统、存储、USB 控制器、
    // 蓝牙适配器、音频控制器等关键类。分类时最先判定；其余未列出的类
    // 默认也受保护（见 Classify 兜底），此表是防白名单误伤的第二道闸。
    public static bool IsProtectedPnpClass(string pnp)
    {
        if (String.IsNullOrEmpty(pnp)) return false;
        string[] protectedClasses = new string[] {
            "Keyboard", "DiskDrive", "CDROM", "Net", "NetService",
            "NetTrans", "NetClient", "Display", "System", "Processor",
            "Computer", "Volume", "SCSIAdapter", "HDC", "FloppyDisk",
            "TapeDrive", "MTD", "Battery", "Firmware", "Ports", "USB",
            "Bluetooth", "MEDIA", "Monitor", "Printer", "PrintQueue",
            "Biometric", "Sensor", "SecurityDevices", "SmartCardReader",
            "SoftwareDevice", "SoftwareComponent", "Extension", "WPD",
            "Modem", "Infrared", "SDHost", "GPS", "1394" };
        foreach (string cls in protectedClasses)
            if (String.Equals(pnp, cls, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    // 触控板候选评分：0=不是候选。只在白名单类（HIDClass/Mouse，
    // 或类为空但 ID/名称强特征）内生效，受保护类恒为 0。
    // 精密触控板（HID over I2C）ID 形如 HID\VEN_ELAN&...、名称
    // 「HID 兼容触摸板」；PS/2 触控板 ID 为 ACPI\...、类 Mouse、
    // 名称含 TouchPad；蓝牙触控板 ID 为 BTHENUM\.../HID\{GUID}。
    // COL02 是厂商自定集合号，只对 Synaptics VEN_06CB 是已知触控板
    // 集合（Dell G15），其它厂商 COL02 可能是键盘/鼠标集合，
    // 单独出现不给分，必须有名称佐证。
    public static int TouchpadScore(string id, string name, string pnpClass)
    {
        if (String.IsNullOrEmpty(id)) return 0;
        if (IsProtectedPnpClass(pnpClass)) return 0;
        bool whitelistClass =
            String.Equals(pnpClass, "HIDClass", StringComparison.OrdinalIgnoreCase)
            || String.Equals(pnpClass, "Mouse", StringComparison.OrdinalIgnoreCase);
        bool strongId = HasIdToken(id, "VEN_06CB")
            && HasIdToken(id, "COL02");
        bool touchName = IsTouchpadName(name);
        if (!whitelistClass)
        {
            // 类为空（部分驱动报告方式）只认强特征，或 HID/ACPI 前缀
            // 加名称确认；其余类（Image/Camera/AudioEndpoint 等）一律不是。
            bool emptyClass = String.IsNullOrEmpty(pnpClass);
            bool knownPrefix = id.StartsWith("HID\\",
                    StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase);
            if (!emptyClass || !(strongId || (touchName && knownPrefix)))
                return 0;
        }
        bool keyboardName = IsKeyboardName(name);
        if (strongId)
        {
            // 强特征与键盘名冲突（名称明说键盘却带触控板集合标记）：
            // 身份说不清，拒绝。名称是泛称鼠标不否决强特征——部分驱动
            // 状态下精密触控板集合就枚举成「HID 兼容鼠标」。
            if (keyboardName && !touchName) return 0;
            return 90;
        }
        if (!touchName) return 0;
        // 名称同时像键盘/鼠标又像触控板（键鼠触控一体设备）：分不清
        // 这个实例到底是哪一部分，拒绝作候选，绝不误禁用键盘。
        if (keyboardName || IsMouseName(name)) return 0;
        if (HasIdToken(id, "COL02")) return 85;
        if (HasTouchpadVendorId(id)) return 80;
        return 70;
    }

    // 五类白名单分类 + 受保护兜底。返回内部类别键（中文，界面翻译）。
    public static string Classify(string id, string name, string pnpClass,
        out bool isProtected)
    {
        string category;
        if (String.Equals(pnpClass, "Keyboard",
                StringComparison.OrdinalIgnoreCase)
            || (String.Equals(pnpClass, "Mouse",
                    StringComparison.OrdinalIgnoreCase)
                && TouchpadScore(id, name, pnpClass) == 0
                && (IsKeyboardName(name) || IsTouchpadName(name))))
            // Mouse 类却叫键盘/触控板（复合设备集合报告错位，或名称
            // 同时含键盘+鼠标、触控板+鼠标等冲突信号且评分已否决）：
            // 分不清这个实例到底是哪一部分，按键盘保护，绝不让用户
            // 以「鼠标」名义把键盘或触控板集合禁掉。强特征触控板
            // （评分>0）不走这里，仍按触控板识别。
            category = "键盘（受保护）";
        else if (IsProtectedPnpClass(pnpClass))
            category = "系统/存储（受保护）";
        else if (TouchpadScore(id, name, pnpClass) > 0)
            category = "触控板";
        else if (String.Equals(pnpClass, "AudioEndpoint",
                StringComparison.OrdinalIgnoreCase))
        {
            // 只认端点：明确麦克风词优先（「耳机麦克风」是麦克风端点），
            // 裸「阵列」不算麦克风（扬声器阵列会被误判），
            // 「mic」须独立成词（Microsoft 里的 mic 不能误判扬声器端点）。
            bool isMic = ContainsAny(name, MicrophoneNameTokens)
                || (!String.IsNullOrEmpty(name)
                    && Regex.IsMatch(name, "\\bmic\\b",
                        RegexOptions.IgnoreCase));
            if (isMic) category = "麦克风";
            else if (ContainsAny(name, SpeakerNameTokens))
                category = "扬声器";
            else category = "音频设备";
        }
        else if (String.Equals(pnpClass, "Mouse",
                StringComparison.OrdinalIgnoreCase))
            category = "鼠标";
        else if (String.Equals(pnpClass, "Image",
                StringComparison.OrdinalIgnoreCase)
            || String.Equals(pnpClass, "Camera",
                StringComparison.OrdinalIgnoreCase))
            category = ContainsAny(name, ScannerPrinterNameTokens)
                ? "系统/存储（受保护）" : "摄像头";
        else
            category = "系统/存储（受保护）";
        isProtected = category.IndexOf("受保护",
            StringComparison.Ordinal) >= 0;
        return category;
    }

    // ProblemCode 界面/日志文案键（简中为键，含 {0} 的需 String.Format）。
    // 只有 0/22 是明确状态可操作；其余一律只解释不操作（见各操作入口），
    // 10 无法启动、28 驱动未装、45 未连接等不再笼统报「未知」。
    public static string ProblemCodeKey(int code)
    {
        switch (code)
        {
            case 0: return "已开启";
            case 22: return "已关闭";
            case 10: return "设备无法启动（ProblemCode={0}）";
            case 21: return "设备正在移除（ProblemCode={0}）";
            case 24: return "设备不存在或驱动未就绪（ProblemCode={0}）";
            case 28: return "驱动未安装（ProblemCode={0}）";
            case 31: return "设备无法正常工作（ProblemCode={0}）";
            case 39: return "驱动损坏或缺失（ProblemCode={0}）";
            case 43: return "设备已被系统停止（ProblemCode={0}）";
            case 45: return "设备未连接（ProblemCode={0}）";
            case -1: return "状态读不到（ProblemCode={0}）";
            default: return "未知（ProblemCode={0}）";
        }
    }

    // 候选挑选决策（纯函数）：ProblemCode=45（未连接的残留实例）不算
    // 可用候选，免得旧实例与新实例同分并列、永远拒绝识别；其余异常码
    // 仍算候选参与并列判定，身份不明确照样拒绝，不靠状态猜。
    // 手动指定的设备不可见时保留原选择（PickManualMissing），绝不自动
    // 改选；自动记住的 ID 失效才改选唯一最高分（PickMigrateToTop）。
    public static int PickTouchpad(List<DeviceCandidate> candidates,
        string configuredId, bool manual, out DeviceCandidate chosen)
    {
        chosen = null;
        List<DeviceCandidate> usable = new List<DeviceCandidate>();
        if (candidates != null)
            foreach (DeviceCandidate candidate in candidates)
                if (candidate != null && candidate.Code != 45)
                    usable.Add(candidate);
        if (usable.Count == 0)
            // 一个候选都没有时，手动指定同样算不可见（提示保留原选择），
            // 不能笼统报「找不到」让用户以为选择已被清掉
            return manual && !String.IsNullOrEmpty(configuredId)
                ? PickManualMissing : PickNone;
        usable.Sort(delegate(DeviceCandidate a, DeviceCandidate b)
        {
            int byScore = b.Score.CompareTo(a.Score);
            return byScore != 0 ? byScore
                : String.Compare(a.Id, b.Id,
                    StringComparison.OrdinalIgnoreCase);
        });
        if (!String.IsNullOrEmpty(configuredId))
        {
            foreach (DeviceCandidate candidate in usable)
                if (String.Equals(candidate.Id, configuredId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    chosen = candidate;
                    return PickUseConfigured;
                }
            if (manual) return PickManualMissing;
            if (usable.Count == 1 || usable[0].Score > usable[1].Score)
            {
                chosen = usable[0];
                return PickMigrateToTop;
            }
            return PickTieRefuse;
        }
        if (usable.Count > 1 && usable[0].Score == usable[1].Score)
            return PickTieRefuse;
        chosen = usable[0];
        return PickUseTop;
    }
}

// ---------- 最近操作记录（TouchpadTray.history，与配置同目录） ----------
// 只记设备名/类别/动作/结果/来源，绝不记设备完整 ID（隐私）。
// 记录以实际验证结果为准：成功与失败都记，失败明确标失败。
internal class OperationHistoryEntry
{
    public DateTime Time;
    public string Name;     // 设备名（可为空，界面回退到类别名）
    public string Category; // 内部类别键（中文，界面翻译）
    public string Source;   // tray/hotkey/settings/restore/automouse/startup/powerscene/cli
    public bool Enabled;    // true=启用 false=禁用
    public bool Success;    // 以操作后实际状态验证为准
}

internal static class OperationHistory
{
    private const int MaxEntries = 200; // 上限轮转，只留最近 200 条
    // 两把锁分工：syncRoot 只护内存记录（UI 快照只取它，永不做 IO，
    // 界面线程不会被文件/跨进程 Mutex 卡住）；ioLock 串行化文件读写，
    // 只在后台/CLI 线程持有。取锁顺序恒为 ioLock -> syncRoot，
    // 快照路径只取 syncRoot，不存在反序死锁。
    private static readonly object syncRoot = new object();
    private static readonly object ioLock = new object();
    private static List<OperationHistoryEntry> entries; // null=尚未加载，时间升序
    private static bool writeFailed; // 落盘失败时内存为准，不被旧文件覆盖
    private static bool loadedFromFile; // 内存记录来自文件（文件被删时据此清空）
    private static long oversizedLoggedLength = -1; // 异常过大日志去重（按文件长度）
    private static string corruptBackupKey; // 已备份的损坏文件指纹，避免重复备份
    private static string oversizedBackupKey; // 已备份的超大文件指纹，避免重复备份
    private static bool oversizedBackupFailed; // 超大文件备份失败：阻止覆盖原文件
    private static int reloadRunning; // 后台重读单飞标志
    private static int lastReloadTick; // 后台重读节流（TickCount）
    // 重读进行中/节流期内到达的回调排队合并：每个 done 恰好
    // 调用一次，绝不因单飞/节流被静默吞掉（界面会一直不刷新）
    private static readonly List<Action> pendingReloadDones =
        new List<Action>();

    private static string HistoryPath
    {
        get { return Path.Combine(Path.GetDirectoryName(Program.ExePath),
            "TouchpadTray.history"); }
    }

    // 记录一条已完成操作。后台线程调用安全：ioLock + 跨进程命名 Mutex，
    // 写入前先重读文件合并其它进程（如独立设置进程/CLI）的记录再落盘。
    // 文件 IO 全程不持 syncRoot，UI 快照读取不会被落盘拖住。
    public static void Record(string name, string category, bool enabled,
        bool success, string source)
    {
        OperationHistoryEntry entry = new OperationHistoryEntry();
        entry.Time = DateTime.Now;
        entry.Name = SanitizeName(name);
        entry.Category = SanitizeField(category, 32);
        entry.Source = IsKnownSource(source) ? source : "tray";
        entry.Enabled = enabled;
        entry.Success = success;
        lock (ioLock)
        {
            WithMutex(delegate
            {
                ReloadCoreLocked();
                List<OperationHistoryEntry> snapshot;
                lock (syncRoot)
                {
                    EnsureLoadedLocked();
                    entries.Add(entry);
                    TrimLocked();
                    snapshot = new List<OperationHistoryEntry>(entries);
                }
                bool written = WriteLocked(snapshot);
                lock (syncRoot) writeFailed = !written;
            }, 2000, true);
        }
    }

    // 最近 max 条（最新在前）的内存快照副本：只取 syncRoot 拷贝，
    // 绝不读文件、不等跨进程 Mutex，UI 线程可直接调用不冻结。
    // 尚未加载时返回空表，由 ReloadInBackground 补齐后刷新界面。
    public static List<OperationHistoryEntry> SnapshotRecent(int max)
    {
        lock (syncRoot)
        {
            List<OperationHistoryEntry> result =
                new List<OperationHistoryEntry>();
            if (entries == null) return result;
            for (int i = entries.Count - 1; i >= 0 && result.Count < max; i--)
            {
                OperationHistoryEntry e = entries[i];
                result.Add(new OperationHistoryEntry
                {
                    Time = e.Time, Name = e.Name, Category = e.Category,
                    Source = e.Source, Enabled = e.Enabled, Success = e.Success
                });
            }
            return result;
        }
    }

    // 同步重读后返回最近 max 条（CLI 用：进程短命，同步读才看得到
    // 托盘/设置进程刚写入的记录）。UI 线程不要调用本方法，
    // 改用 SnapshotRecent + ReloadInBackground。
    public static List<OperationHistoryEntry> Recent(int max)
    {
        lock (ioLock)
            WithMutex(delegate { ReloadCoreLocked(); }, 500, false);
        return SnapshotRecent(max);
    }

    // 后台重读历史文件（拾取其它进程的新记录/用户删文件清空），
    // 完成后回调 done（回调在线程池线程，界面刷新自行 BeginInvoke）。
    // 单飞 + 1 秒节流：切页/刷新连环触发也只读一次文件。
    public static void ReloadInBackground(Action done)
    {
        // 先登记回调再抢单飞：抢不到的回调由正在跑的那轮在
        // 结束时统一排空；节流期内到达的延后到节流窗口结束
        // 再重读一轮（数据可能正是节流期内变的），不直接丢弃
        lock (pendingReloadDones)
        {
            if (done != null) pendingReloadDones.Add(done);
        }
        if (Interlocked.CompareExchange(ref reloadRunning, 1, 0) != 0)
            return;
        int now = Environment.TickCount;
        int elapsed = lastReloadTick == 0 ? 1000
            : unchecked(now - lastReloadTick);
        if (elapsed >= 0 && elapsed < 1000)
        {
            // 节流延后：睡到窗口结束再跑，回调仍在队列里等排空；
            // 延后期间新到的回调只登记不另起线程（单飞仍持有）
            if (!Program.TryQueueWorkItem(delegate
            {
                try { Thread.Sleep(1000 - elapsed); } catch { }
                RunReloadAndDrainDones();
            }, "历史记录重读"))
                FailReloadStart();
            return;
        }
        if (!Program.TryQueueWorkItem(delegate
        {
            RunReloadAndDrainDones();
        }, "历史记录重读"))
            FailReloadStart();
    }

    // 重读工作项投递失败：复位单飞标志并直接排空已登记
    // 回调（界面按内存快照刷新），回调恰好一次、不悬空；
    // 排空期间新登记的回调若已被新一轮接管则不重复处理
    private static void FailReloadStart()
    {
        while (true)
        {
            List<Action> dones;
            lock (pendingReloadDones)
            {
                dones = new List<Action>(pendingReloadDones);
                pendingReloadDones.Clear();
                Interlocked.Exchange(ref reloadRunning, 0);
            }
            foreach (Action callback in dones)
                try { callback(); } catch { }
            lock (pendingReloadDones)
            {
                if (pendingReloadDones.Count == 0) return;
                // 排空期间登记的回调：抢回单飞则本轮一并排空，
                // 已被新一轮重读接管则由那一轮排空，不重复
                if (Interlocked.CompareExchange(
                        ref reloadRunning, 1, 0) != 0)
                    return;
            }
        }
    }

    // 执行重读并排空全部待执行回调。排空期间又有新回调到达
    // 时再重读一轮后排空，保证每个回调看到的都是登记之后
    // 的数据且恰好调用一次；单飞标志在队列真正排空后才释放，
    // 释放与登记之间无窗口（登记在锁内、释放前复查队列）。
    private static void RunReloadAndDrainDones()
    {
        while (true)
        {
            try
            {
                lock (ioLock)
                    WithMutex(delegate { ReloadCoreLocked(); }, 500, false);
            }
            catch { }
            lastReloadTick = Environment.TickCount;
            List<Action> dones;
            lock (pendingReloadDones)
            {
                dones = new List<Action>(pendingReloadDones);
                pendingReloadDones.Clear();
            }
            foreach (Action callback in dones)
                try { callback(); } catch { }
            lock (pendingReloadDones)
            {
                if (pendingReloadDones.Count == 0)
                {
                    Interlocked.Exchange(ref reloadRunning, 0);
                    // 释放后复查：恰在释放瞬间登记的回调若没能
                    // 抢到单飞（看到旧标志），这里重新抢回处理；
                    // 已被新一轮接管时抢不到，直接退出不重复跑
                    if (pendingReloadDones.Count > 0
                        && Interlocked.CompareExchange(
                            ref reloadRunning, 1, 0) == 0)
                        continue;
                    return;
                }
            }
            // 排空期间来了新回调：再重读一轮后排空
        }
    }

    private static bool IsKnownSource(string source)
    {
        return source == "tray" || source == "hotkey" || source == "settings"
            || source == "restore" || source == "automouse"
            || source == "startup" || source == "powerscene"
            || source == "cli";
    }

    // 设备名清洗：去控制字符、限长；长得像设备实例 ID 的一律丢弃，
    // 避免 ResolveDevice 名称为空时把 ID 当名字记进历史（隐私规范）
    private static string SanitizeName(string name)
    {
        if (String.IsNullOrEmpty(name)) return "";
        // 名字落盘走 Base64，分隔符可原样保留，只清控制字符
        StringBuilder builder = new StringBuilder(name.Length);
        foreach (char ch in name)
            builder.Append(Char.IsControl(ch) ? ' ' : ch);
        string clean = builder.ToString().Trim();
        if (clean.Length > 120) clean = clean.Substring(0, 120);
        // 形如 HID\VID_... 的设备实例 ID 前缀一律丢弃。用普通
        // 前缀判断而不用正则：逐字串里单个反斜杠会让正则模式
        // 非法并抛异常，曾导致具名设备的历史记录整体写不进/读不出
        int slash = clean.IndexOf('\\');
        if (slash > 0)
        {
            string prefix = clean.Substring(0, slash);
            foreach (string bus in new string[] { "HID", "USB",
                "BTHENUM", "PCI", "SWD", "ROOT", "ACPI" })
                if (String.Equals(prefix, bus,
                        StringComparison.OrdinalIgnoreCase))
                    return "";
        }
        if (clean.IndexOf('\\') >= 0 && clean.IndexOf('&') >= 0) return "";
        return clean;
    }

    private static string SanitizeField(string value, int maxLength)
    {
        if (String.IsNullOrEmpty(value)) return "";
        StringBuilder clean = new StringBuilder(value.Length);
        foreach (char ch in value)
            clean.Append(Char.IsControl(ch) || ch == '|' ? ' ' : ch);
        string text = clean.ToString().Trim();
        return text.Length <= maxLength ? text : text.Substring(0, maxLength);
    }

    // 以下两个 Locked 方法调用方必须已持 syncRoot
    private static void EnsureLoadedLocked()
    {
        if (entries == null) entries = new List<OperationHistoryEntry>();
    }

    private static void TrimLocked()
    {
        if (entries.Count > MaxEntries)
            entries.RemoveRange(0, entries.Count - MaxEntries);
    }

    // 从文件重读（调用方已持 ioLock+跨进程 Mutex；文件 IO 不持
    // syncRoot，只在换入内存记录的瞬间取它）。文件不存在视为空；
    // 读取失败保留内存现状，绝不因一次 IO 抖动把记录清空。
    private static void ReloadCoreLocked()
    {
        try
        {
            string path = HistoryPath;
            if (!File.Exists(path))
            {
                lock (syncRoot)
                {
                    EnsureLoadedLocked();
                    // 文件曾存在、现被用户删除：视为用户想清空记录，
                    // 内存同步清空，下次 Record 不把旧记录写回去复活。
                    // 即使此前落盘失败（writeFailed）也照此清空——
                    // 删除是用户的明确意图，不能被失败状态挡住；
                    // 从未成功读到文件时文件不存在只是还没建，保留内存。
                    if (loadedFromFile)
                    {
                        entries.Clear();
                        writeFailed = false;
                    }
                    loadedFromFile = false;
                }
                oversizedLoggedLength = -1;
                corruptBackupKey = null;
                oversizedBackupKey = null;
                oversizedBackupFailed = false;
                return;
            }
            // 正常文件最多 200 行约几十 KB；异常变大（损坏/被塞入
            // 其它内容）时拒绝整读，保留内存记录，避免卡顿/爆内存。
            // 同一长度只记一次日志，后台周期重读不刷屏。
            long length = new FileInfo(path).Length;
            if (length > 1024 * 1024)
            {
                if (oversizedLoggedLength != length)
                {
                    oversizedLoggedLength = length;
                    Program.LogWarn("操作记录文件异常过大（" + length
                        + " 字节），跳过读取，保留内存记录。");
                }
                // 下一次 Record 会全量重写覆盖此文件：覆盖前
                // 先备份（超大文件只留截断备份并注明），
                // 不让异常内容无声消失无从排查。同一版本
                // 指纹去重，备份失败则阻止本轮覆盖（见
                // WriteLocked 的 oversizedBackupFailed 守卫）。
                BackupOversizedFileLocked(path, length);
                lock (syncRoot) EnsureLoadedLocked();
                return;
            }
            oversizedLoggedLength = -1;
            oversizedBackupFailed = false;
            bool failed;
            lock (syncRoot) failed = writeFailed;
            if (failed)
            {
                // 此前落盘失败、文件还是旧版本：内存为准，不被旧文件
                // 覆盖（文件被删的清空意图已在上面处理，不受此挡）。
                // 但仍检查文件是否有损坏行并备份：否则下次落盘
                // 成功全量重写时，损坏内容被无声吞掉无从排查。
                // 只备份不换入内存，同一版本指纹去重不重复复制。
                try
                {
                    int corrupt = 0;
                    foreach (string line in
                        File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (String.IsNullOrEmpty(line)
                            || line.StartsWith(";")) continue;
                        if (ParseLine(line) == null) corrupt++;
                    }
                    if (corrupt > 0)
                        BackupCorruptFileLocked(path, length);
                }
                catch { }
                lock (syncRoot) EnsureLoadedLocked();
                return;
            }
            List<OperationHistoryEntry> loaded =
                new List<OperationHistoryEntry>();
            int corruptLines = 0;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (String.IsNullOrEmpty(line) || line.StartsWith(";"))
                    continue;
                OperationHistoryEntry entry = ParseLine(line);
                if (entry != null) loaded.Add(entry);
                else corruptLines++;
            }
            // 有损坏行：先把原文件备份为 .bad-时间戳 再换入可读部分，
            // 免得下次 Record 全量重写把损坏内容无声吞掉、无从排查。
            // 同一文件版本（长度+修改时间）只备份一次。
            if (corruptLines > 0) BackupCorruptFileLocked(path, length);
            lock (syncRoot)
            {
                entries = loaded;
                loadedFromFile = true;
                TrimLocked();
            }
        }
        catch (Exception ex)
        {
            Program.LogError("操作记录读取失败，保留内存记录：" + ex.Message);
            lock (syncRoot) EnsureLoadedLocked();
        }
    }

    // 超大历史文件备份（调用方已持 ioLock）：只复制前 1MB
    // 并在备份尾部注明已截断与原长，防异常大文件把备份
    // 撑满磁盘；同一版本（长度+修改时间）只备份一次。
    // 备份失败置 oversizedBackupFailed，WriteLocked 据此
    // 拒绝覆盖原文件，宁可本条记录落盘失败也不无声吞掉。
    private static void BackupOversizedFileLocked(string path, long length)
    {
        try
        {
            string key = length + "|"
                + File.GetLastWriteTimeUtc(path).Ticks;
            if (key == oversizedBackupKey) return;
            string backupPath = path + ".bad-oversized-"
                + DateTime.Now.ToString("yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture);
            if (File.Exists(backupPath))
                backupPath += "-" + Process.GetCurrentProcess().Id;
            string tempBackup = backupPath + "."
                + Process.GetCurrentProcess().Id + ".tmp";
            try
            {
                using (FileStream source = new FileStream(path,
                    FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite))
                using (FileStream target = new FileStream(tempBackup,
                    FileMode.CreateNew, FileAccess.Write,
                    FileShare.None))
                {
                    byte[] buffer = new byte[8192];
                    long remaining = 1024 * 1024;
                    int read;
                    while (remaining > 0
                        && (read = source.Read(buffer, 0,
                            (int)Math.Min(buffer.Length, remaining))) > 0)
                    {
                        target.Write(buffer, 0, read);
                        remaining -= read;
                    }
                    byte[] note = Encoding.UTF8.GetBytes(
                        "\r\n; 备份已截断：原文件共 " + length
                        + " 字节，本备份只保留前 1MB。\r\n");
                    target.Write(note, 0, note.Length);
                    target.Flush(true);
                }
                File.Move(tempBackup, backupPath);
            }
            catch
            {
                try { File.Delete(tempBackup); } catch { }
                throw;
            }
            oversizedBackupKey = key;
            oversizedBackupFailed = false;
            Program.LogWarn("操作记录文件异常过大，原文件已截断备份为 "
                + Path.GetFileName(backupPath)
                + "（只保留前 1MB）");
        }
        catch (Exception ex)
        {
            oversizedBackupFailed = true;
            Program.LogError("操作记录超大文件备份失败，已阻止覆盖"
                + "原文件：" + ex.Message);
        }
    }

    // 损坏历史文件备份（调用方已持 ioLock）：复制为
    // TouchpadTray.history.bad-yyyyMMdd-HHmmss，原文件不动，
    // 后续正常重写覆盖原文件时备份仍在。备份失败只记日志不阻断。
    private static void BackupCorruptFileLocked(string path, long length)
    {
        try
        {
            string key = length + "|"
                + File.GetLastWriteTimeUtc(path).Ticks;
            if (key == corruptBackupKey) return;
            corruptBackupKey = key;
            string backupPath = path + ".bad-"
                + DateTime.Now.ToString("yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture);
            if (File.Exists(backupPath))
                backupPath += "-" + Process.GetCurrentProcess().Id;
            // 先复制到临时名再改名：磁盘满/中途失败不留半截
            // 备份，且不把「已备份」指纹记在半截文件上
            string tempBackup = backupPath + "."
                + Process.GetCurrentProcess().Id + ".tmp";
            try
            {
                File.Copy(path, tempBackup, false);
                File.Move(tempBackup, backupPath);
            }
            catch
            {
                try { File.Delete(tempBackup); } catch { }
                corruptBackupKey = null; // 下次重读可重试备份
                throw;
            }
            Program.LogWarn("操作记录文件有损坏行，原文件已备份为 "
                + Path.GetFileName(backupPath));
        }
        catch (Exception ex)
        {
            Program.LogError("操作记录损坏备份失败：" + ex.Message);
        }
    }

    // 行格式：v1|yyyy-MM-ddTHH:mm:ss.fff|来源|类别|启用1/禁用0|成功1/失败0|设备名Base64
    // 设备名走 Base64，名字里有分隔符/换行也不会破坏格式
    private static OperationHistoryEntry ParseLine(string line)
    {
        // 单行上限：正常一行约 200 字节，超长行视为损坏直接跳过，
        // 不让一行垃圾 Base64 解出几 MB 的「设备名」
        if (String.IsNullOrEmpty(line) || line.Length > 4096
            || line.StartsWith(";")) return null;
        string[] parts = line.Split('|');
        if (parts.Length != 7 || parts[0] != "v1") return null;
        DateTime time;
        if (!DateTime.TryParseExact(parts[1], "yyyy-MM-ddTHH:mm:ss.fff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return null;
        if (!IsKnownSource(parts[2])) return null;
        if ((parts[4] != "0" && parts[4] != "1")
            || (parts[5] != "0" && parts[5] != "1")) return null;
        string name;
        try { name = Encoding.UTF8.GetString(Convert.FromBase64String(parts[6])); }
        catch { return null; }
        return new OperationHistoryEntry
        {
            Time = time,
            Name = SanitizeName(name),
            Category = SanitizeField(parts[3], 32),
            Source = parts[2],
            Enabled = parts[4] == "1",
            Success = parts[5] == "1"
        };
    }

    // 全量重写快照（最多 200 行，开销可忽略）：先写临时文件再替换，
    // 崩溃/断电不截断已有记录；失败只记日志并返回 false，不假报已保存。
    // 调用方已持 ioLock+跨进程 Mutex，不持 syncRoot。
    private static bool WriteLocked(List<OperationHistoryEntry> snapshot)
    {
        // 超大原文件备份失败时拒绝全量覆盖：记录保留在内存，
        // 下次 Record 重试备份后再落盘，不无声吞掉原文件
        if (oversizedBackupFailed)
        {
            Program.LogError("操作记录保存中止：超大原文件备份失败，"
                + "未覆盖原文件");
            return false;
        }
        string tempPath = null;
        try
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; DevicePilot 最近操作记录（最多保留 200 条）");
            sb.AppendLine("; 格式：v1|时间|来源|类别|启用1/禁用0|成功1/失败0|设备名(Base64 UTF-8)");
            foreach (OperationHistoryEntry e in snapshot)
            {
                sb.Append("v1|");
                sb.Append(e.Time.ToString("yyyy-MM-ddTHH:mm:ss.fff",
                    CultureInfo.InvariantCulture));
                sb.Append('|').Append(e.Source);
                sb.Append('|').Append(e.Category);
                sb.Append('|').Append(e.Enabled ? "1" : "0");
                sb.Append('|').Append(e.Success ? "1" : "0");
                sb.Append('|').Append(Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(e.Name ?? "")));
                sb.AppendLine();
            }
            tempPath = HistoryPath + "." + Process.GetCurrentProcess().Id
                + "." + Guid.NewGuid().ToString("N") + ".tmp";
            // 写临时文件并刷盘再替换（与配置同口径）：崩溃/断电
            // 要么旧记录完好、要么新记录完整；磁盘满在此抛错，
            // 原文件不动，失败如实返回不假报已保存
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (FileStream stream = new FileStream(tempPath,
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(preamble, 0, preamble.Length);
                stream.Write(body, 0, body.Length);
                stream.Flush(true);
            }
            if (File.Exists(HistoryPath))
                File.Replace(tempPath, HistoryPath, null);
            else
            {
                try { File.Move(tempPath, HistoryPath); }
                catch (IOException)
                {
                    // 检查与移动之间被其它进程建了文件：改走替换
                    if (File.Exists(HistoryPath))
                        File.Replace(tempPath, HistoryPath, null);
                    else throw;
                }
            }
            tempPath = null;
            return true;
        }
        catch (Exception ex)
        {
            Program.LogError("操作记录保存失败：" + ex.Message);
            if (tempPath != null) try { File.Delete(tempPath); } catch { }
            return false;
        }
    }

    // 跨进程互斥（与日志同一套路）：拿不到锁时 runAnyway 决定
    // 是照常执行（记录不能丢，文件替换本身原子）还是跳过（重读可跳过）
    private static void WithMutex(Action action, int timeoutMs, bool runAnyway)
    {
        bool acquired = false;
        Mutex mutex = null;
        try
        {
            bool createdNew;
            mutex = Program.CreateRestrictedMutex(
                "DevicePilotHistoryMutex", false, out createdNew);
            try { acquired = mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { acquired = true; }
        }
        catch { acquired = false; }
        try
        {
            if (acquired || runAnyway) action();
        }
        finally
        {
            if (acquired && mutex != null)
                try { mutex.ReleaseMutex(); } catch { }
            if (mutex != null) mutex.Dispose();
        }
    }
}

internal static class Program
{
    // 触控板 Hardware ID 特征（Synaptics VEN_06CB 的触控板集合 COL02 等）
    // 见 DeviceClassifier.TouchpadScore，此处不再重复定义
    private const string TaskToggle = "Dell-G15-Touchpad-Toggle";
    private const string TaskEnable = "Dell-G15-Touchpad-Enable";
    private const string TaskDisable = "Dell-G15-Touchpad-Disable";
    private const string RunKeyName = "TouchpadTray";
    private const int OperationTimeoutMs = 10000;

    // ---------- 命名对象 ACL（Mutex/事件共用同一口径） ----------
    // 只放行当前用户、管理员组与 SYSTEM，绝不放行所有用户（World）：
    // 同会话其它用户进程不能抢占操作锁长期阻塞设备操作、不能冒充
    // 单实例让托盘起不来、不能伪造「打开设置」信号。管理员子进程
    // （同用户提权或另一管理员凭据）与计划任务子进程靠管理员组
    // 放行，不会因先以管理员身份创建而普通进程打不开。名字不带
    // Global\ 前缀，仍限本会话。已有同名对象被他人以拒绝 ACL
    // 抢占时抛 UnauthorizedAccessException，调用方按失败关闭处理
    // （操作类拒绝执行，配置/历史/日志类无锁尽力而为），绝不退回
    // 无 ACL 打开去绕过对方的 ACL。仅 ACL 构造本身不支持的平台
    // （非 Windows 开发环境）才退回普通创建。
    internal static Mutex CreateRestrictedMutex(string name,
        bool initialOwner, out bool createdNew)
    {
        try
        {
            MutexSecurity security = new MutexSecurity();
            SecurityIdentifier user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                user = identity == null ? null : identity.User;
            if (user != null)
                security.AddAccessRule(new MutexAccessRule(user,
                    MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(
                    WellKnownSidType.BuiltinAdministratorsSid, null),
                MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(
                    WellKnownSidType.LocalSystemSid, null),
                MutexRights.FullControl, AccessControlType.Allow));
            return new Mutex(initialOwner, name, out createdNew, security);
        }
        catch (UnauthorizedAccessException) { throw; }
        catch
        {
            return new Mutex(initialOwner, name, out createdNew);
        }
    }

    internal static EventWaitHandle CreateRestrictedEvent(string name,
        out bool createdNew)
    {
        try
        {
            EventWaitHandleSecurity security =
                new EventWaitHandleSecurity();
            SecurityIdentifier user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                user = identity == null ? null : identity.User;
            if (user != null)
                security.AddAccessRule(new EventWaitHandleAccessRule(user,
                    EventWaitHandleRights.FullControl,
                    AccessControlType.Allow));
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(
                    WellKnownSidType.BuiltinAdministratorsSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(
                    WellKnownSidType.LocalSystemSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));
            return new EventWaitHandle(false, EventResetMode.AutoReset,
                name, out createdNew, security);
        }
        catch (UnauthorizedAccessException) { throw; }
        catch
        {
            createdNew = false;
            return new EventWaitHandle(false, EventResetMode.AutoReset,
                name);
        }
    }

    // 当前版本唯一口径：检查更新、--version、关于页、User-Agent 都用它；
    // 发版时同步改文件头 AssemblyVersion（四段，末段补 0）
    public const string CurrentVersion = "1.1.0";
    public static AppConfig Config;
    // 独立 --settings 进程（无托盘进程）标记：设置窗关闭时需退出进程，
    // 否则 Application.Run() 无主窗体会让进程残留后台
    public static bool StandaloneSettings;

    // ---------- 日志文件位置 ----------
    // 主位置：exe 同目录 TouchpadTray.log（用户找得到、打开文件夹直达）。
    // exe 目录不可写（如装进 Program Files）时写入失败，自动改写
    // %LOCALAPPDATA%\DevicePilot\TouchpadTray.log 兜底，查看器/清空/
    // 打开文件夹都跟随 LogPath，不会出现「详情见日志」但日志是空的。
    private const int LogMaxBytes = 128 * 1024;   // 超过即轮转
    private const int LogKeepBytes = 64 * 1024;   // 轮转后保留的尾部
    private const int LogMessageMaxChars = 2000;  // 单条消息上限（防超长行）
    private static volatile bool logUseFallback;  // 本进程已改用兜底位置

    private static string PrimaryLogPath
    {
        get { return Path.Combine(Path.GetDirectoryName(ExePath), "TouchpadTray.log"); }
    }

    private static string FallbackLogPath
    {
        get
        {
            string baseDir = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
            return Path.Combine(Path.Combine(baseDir, "DevicePilot"),
                "TouchpadTray.log");
        }
    }

    public static string LogPath
    {
        get
        {
            if (logUseFallback) return FallbackLogPath;
            // 主位置还没有日志、兜底位置有（上次运行改用过兜底）：
            // 直接指向兜底，新进程打开查看器也能看到旧日志
            try
            {
                if (!File.Exists(PrimaryLogPath)
                    && File.Exists(FallbackLogPath))
                    return FallbackLogPath;
            }
            catch { }
            return PrimaryLogPath;
        }
    }

    // 只读日志尾部（查看器传 512KB），日志文件再大打开也不卡。
    // 主位置与兜底位置都有日志时（托盘普通权限写兜底、管理员
    // 子进程写主位置）按时间戳合并两份尾部，查看器不漏任一侧
    // 的记录。文件不存在返回空串；读取失败返回 null，调用方
    // 据此区分「暂无日志」与「读取失败」，不把错误文案当正文。
    // truncated=任一文件比上限大、更早内容未读；totalBytes=合计大小。
    public static string ReadLogTail(int maxBytes,
        out bool truncated, out long totalBytes)
    {
        truncated = false;
        totalBytes = 0;
        if (maxBytes <= 0) maxBytes = 512 * 1024;
        string primary = PrimaryLogPath;
        string fallback = FallbackLogPath;
        bool hasPrimary = false, hasFallback = false;
        try { hasPrimary = File.Exists(primary); } catch { }
        try
        {
            hasFallback = File.Exists(fallback)
                && !String.Equals(primary, fallback,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        if (!hasPrimary && !hasFallback) return "";
        if (hasPrimary && !hasFallback)
            return ReadOneLogTail(primary, maxBytes,
                out truncated, out totalBytes);
        if (!hasPrimary)
            return ReadOneLogTail(fallback, maxBytes,
                out truncated, out totalBytes);
        bool truncA, truncB;
        long totalA, totalB;
        string textA = ReadOneLogTail(primary, maxBytes,
            out truncA, out totalA);
        string textB = ReadOneLogTail(fallback, maxBytes,
            out truncB, out totalB);
        if (textA == null && textB == null) return null;
        truncated = truncA || truncB;
        totalBytes = totalA + totalB;
        if (textA == null) return textB;
        if (textB == null) return textA;
        // 两份各自按时间递增，按行首时间戳稳定归并；
        // 无时间戳的行（旧格式残行）跟随上一行的时间戳
        List<string> linesA = SplitLogLines(textA);
        List<string> linesB = SplitLogLines(textB);
        StringBuilder merged = new StringBuilder(
            textA.Length + textB.Length);
        int i = 0, j = 0;
        string keyA = "", keyB = "";
        while (i < linesA.Count || j < linesB.Count)
        {
            if (i < linesA.Count) keyA = LogLineTimeKey(linesA[i], keyA);
            if (j < linesB.Count) keyB = LogLineTimeKey(linesB[j], keyB);
            if (j >= linesB.Count
                || (i < linesA.Count
                    && String.CompareOrdinal(keyA, keyB) <= 0))
                merged.Append(linesA[i++]).Append("\r\n");
            else
                merged.Append(linesB[j++]).Append("\r\n");
        }
        return merged.ToString();
    }

    // 拆日志行（去掉末尾空行，行内不含换行符）
    private static List<string> SplitLogLines(string text)
    {
        List<string> lines = new List<string>();
        foreach (string line in text.Replace("\r\n", "\n")
            .Replace('\r', '\n').Split('\n'))
            lines.Add(line);
        while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    // 行首时间戳排序键（yyyy-MM-dd HH:mm:ss 前 19 字符，
    // 字典序即时间序；无时间戳时沿用上一行的键）
    private static string LogLineTimeKey(string line, string previous)
    {
        if (line.Length >= 19
            && Char.IsDigit(line[0]) && line[4] == '-'
            && line[7] == '-' && line[10] == ' ' && line[13] == ':')
            return line.Substring(0, 19);
        return previous;
    }

    // 读单个日志文件的尾部（编码识别/截断处理见内注）
    private static string ReadOneLogTail(string path, int maxBytes,
        out bool truncated, out long totalBytes)
    {
        truncated = false;
        totalBytes = 0;
        try
        {
            if (!File.Exists(path)) return "";
            using (FileStream stream = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite))
            {
                totalBytes = stream.Length;
                long start = Math.Max(0, stream.Length - maxBytes);
                truncated = start > 0;
                stream.Seek(start, SeekOrigin.Begin);
                byte[] buffer = new byte[stream.Length - start];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = stream.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                // 编码：本程序写 UTF-8（带 BOM）；用户手动另存为
                // UTF-16 时按 BOM 识别，避免查看器满屏乱码
                Encoding encoding = Encoding.UTF8;
                if (start == 0 && read >= 2 && buffer[0] == 0xFF
                    && buffer[1] == 0xFE) encoding = Encoding.Unicode;
                else if (start == 0 && read >= 2 && buffer[0] == 0xFE
                    && buffer[1] == 0xFF) encoding = Encoding.BigEndianUnicode;
                string text = encoding.GetString(buffer, 0, read);
                if (truncated)
                {
                    // 尾读起点可能落在某行中间：丢掉第一个不完整行；
                    // 起点落在多字节字符中间时首字符是替换符，一并去掉
                    int firstBreak = text.IndexOf('\n');
                    if (firstBreak >= 0) text = text.Substring(firstBreak + 1);
                    else if (text.Length > 8192)
                        // 超长单行：只留最后 8KB，最新记录在末尾，
                        // 查看器再按头尾截断显示
                        text = text.Substring(text.Length - 8192);
                    else if (text.Length > 0 && text[0] == '\uFFFD')
                        text = text.Substring(1);
                }
                // NUL 字符会让文本框显示异常（手工改坏的文件），去掉
                return text.Replace("\0", "");
            }
        }
        catch { return null; }
    }

    // 兼容旧调用的简化版：读取失败按空处理
    public static string ReadLogTail(int maxBytes)
    {
        bool truncated; long totalBytes;
        string text = ReadLogTail(maxBytes, out truncated, out totalBytes);
        return text == null ? "" : text;
    }

    public static bool ClearLog()
    {
        try
        {
            // 与 Log() 同样取进程内锁 + 跨进程命名 Mutex，避免清空与
            // 其它进程写日志/轮转并发把文件写坏；Mutex 拿不到
            // （超时/无权创建）时仍尽力清空，不静默假装成功——
            // 成败由返回值告诉查看器，失败会明确提示用户
            bool clearedCurrent = false;
            lock (logLock)
            {
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    try
                    {
                        bool createdNew;
                        mutex = Program.CreateRestrictedMutex(
                            "DevicePilotLogMutex", false, out createdNew);
                        try { acquired = mutex.WaitOne(2000); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    catch { acquired = false; }
                    string current = LogPath;
                    // 主位置与兜底位置都清，避免清完当前、旧位置的
                    // 日志又被查看器读出来；当前位清掉才算成功，
                    // 另一位置失败（如目录不可写）不影响结果
                    foreach (string p in new string[] {
                        PrimaryLogPath, FallbackLogPath })
                    {
                        try
                        {
                            if (File.Exists(p) || p == current)
                            {
                                using (FileStream stream = new FileStream(p,
                                    FileMode.Create, FileAccess.Write,
                                    FileShare.ReadWrite)) { }
                                if (p == current) clearedCurrent = true;
                            }
                        }
                        catch { if (p == current) clearedCurrent = false; }
                    }
                }
                finally
                {
                    if (acquired && mutex != null)
                        try { mutex.ReleaseMutex(); } catch { }
                    if (mutex != null) mutex.Dispose();
                }
            }
            if (clearedCurrent) Log("日志已由用户清空");
            return clearedCurrent;
        }
        catch { return false; }
    }

    public static string ExePath
    {
        get { return Assembly.GetExecutingAssembly().Location; }
    }

    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int value);
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(
        IntPtr value);

    // 未处理异常兜底（进程启动最早期安装，配置加载之前）：
    // UI 线程异常只记日志不崩托盘（CatchException 模式）；
    // 后台线程异常在 .NET 里无法阻止进程终止，至少把完整
    // 堆栈写进日志再走，重启后能查到死因。日志本身已全程
    // 吞异常，这里再包一层，兜底处理器绝不二次抛错。
    private static int globalHandlersInstalled;
    private static void InstallGlobalExceptionHandlers()
    {
        if (Interlocked.Exchange(ref globalHandlersInstalled, 1) != 0)
            return;
        try
        {
            Application.SetUnhandledExceptionMode(
                UnhandledExceptionMode.CatchException);
        }
        catch { }
        try
        {
            Application.ThreadException += delegate(object sender,
                ThreadExceptionEventArgs e)
            {
                try
                {
                    LogError("未处理异常（UI 线程，已拦截不退出）："
                        + (e.Exception == null ? "(null)"
                            : e.Exception.ToString()));
                }
                catch { }
            };
        }
        catch { }
        try
        {
            AppDomain.CurrentDomain.UnhandledException +=
                delegate(object sender, UnhandledExceptionEventArgs e)
            {
                try
                {
                    Exception ex = e.ExceptionObject as Exception;
                    LogError("未处理异常（后台线程"
                        + (e.IsTerminating ? "，进程即将终止" : "")
                        + "）：" + (ex == null
                            ? Convert.ToString(e.ExceptionObject)
                            : ex.ToString()));
                }
                catch { }
            };
        }
        catch { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        InstallGlobalExceptionHandlers();
        // 声明 DPI 感知：优先 PerMonitorV2（-4，Win10 1703+，
        // 跨屏时收到 WM_DPICHANGED、非客户区随屏缩放），
        // 不可用回退 PerMonitor v1，再回退系统感知。
        // 不用 AutoScaleMode.Dpi：现有固定像素布局会被
        // WinForms 自动缩放放大错位；跨屏改由设置窗监听
        // WM_DPICHANGED 后防抖重建（ReopenSettings 保状态）。
        try
        {
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                SetProcessDpiAwareness(2);
        }
        catch
        {
            try { SetProcessDpiAwareness(2); }
            catch { try { SetProcessDPIAware(); } catch { } }
        }
        string mode = args != null && args.Length > 0
            ? (args[0] ?? "").ToLowerInvariant() : "";
        Mutex internalMutex = null;
        try
        {
            // 配置加载也在兜底内：加载本身已逐项容错，这里再防
            // 极端情况（内存不足/路径异常）直接崩掉无日志
            Config = AppConfig.Load();
            if (args == null) args = new string[0];
            // 无参数才启动托盘；带了参数就必须全部识别，
            // 未知/多余参数一律报错退出（退出码 2），绝不误启动托盘
            if (args.Length == 0) return RunTray(true);
            // 不接受额外参数的命令（公开命令与内部子进程入口一致严格校验，
            // 避免 --status 多打一个词还照常执行、掩盖脚本写错）
            string[] noExtraModes = new string[] {
                "--settings", "--toggle", "--enable", "--recover",
                "--disable", "--restore-all", "--status", "--scan",
                "--install", "--install-task", "--uninstall",
                "--uninstall-task", "--help", "-h", "/?", "--version",
                "--silent" };
            foreach (string known in noExtraModes)
                if (mode == known && args.Length > 1)
                    return CliUsageError(mode + " 不接受额外参数：" + args[1]);
            // 会改变设备/系统状态的命令记入口（版本+模式），与后续
            // 操作/权限结果行对照；--status/--scan/--history 等只读
            // 命令不记，脚本轮询不会把有用日志轮转掉。参数本身
            // （设备 ID 批量载荷等）不入日志。
            string[] mutatingModes = new string[] {
                "--toggle", "--enable", "--recover", "--disable",
                "--restore-all", "--install", "--install-task",
                "--uninstall", "--uninstall-task", "--do-toggle",
                "--do-enable", "--do-disable", "--device-enable",
                "--device-disable", "--device-enable-batch" };
            foreach (string mutating in mutatingModes)
                if (mode == mutating)
                    Log("命令行开始：" + mode + "（版本 "
                        + CurrentVersion + "）");
            // 管理员子进程实际执行设备操作的内部入口：只接受已提权
            // 进程（UAC 子进程/计划任务/管理员直跑）。普通权限直调
            // 一律拒绝（退出码 3），绝不自提权弹 UAC——公开命令
            // --toggle/--enable/--disable/--restore-all 才是普通
            // 权限入口，且它们持有跨进程操作锁、记历史、按实际
            // 状态验证；内部入口绕过这些直接下发会破坏串行与记录。
            string[] internalModes = new string[] {
                "--do-toggle", "--do-enable", "--do-disable",
                "--device-enable", "--device-disable",
                "--device-enable-batch", "--install-task",
                "--uninstall-task" };
            foreach (string internalMode in internalModes)
                if (mode == internalMode)
                {
                    if (!IsAdmin())
                    {
                        LogWarn("内部入口被拒绝（无管理员权限）：" + mode);
                        ConsoleWrite("权限不足：内部入口 " + mode
                            + " 只接受管理员进程，操作已取消，设备状态未改变。");
                        return 3;
                    }
                    // 机会式持有跨进程操作锁：管理员直调内部入口时
                    // 与托盘/CLI 串行；父进程派生时锁已由持锁父进程
                    // 持有，抢不到即按派生执行体继续，不父子死锁。
                    TryAcquireCrossProcessOperation(
                        out internalMutex, 0);
                    break;
                }
            if (mode == "--history")
            {
                if (args.Length > 2)
                    return CliUsageError("--history 最多接受一个参数（条数），多余参数：" + args[2]);
                return CliHistory(args.Length > 1 ? args[1] : null);
            }
            if (mode == "--version") return CliVersion();
            if (mode == "--restore-all") return CliRestoreAll();
            if (mode == "--settings") return RunStandaloneSettings();
            if (mode == "--toggle") return CliSetState(null);
            if (mode == "--enable" || mode == "--recover") return CliSetState(true);
            if (mode == "--disable") return CliSetState(false);
            if (mode == "--status") return CliStatus();
            if (mode == "--scan") return CliScan();
            if (mode == "--install") return Install();
            if (mode == "--install-task") return InstallTasks();
            if (mode == "--uninstall") return Uninstall();
            if (mode == "--uninstall-task") return UninstallTasks();
            if (mode == "--help" || mode == "-h" || mode == "/?") return CliHelp();
            if (mode == "--do-toggle" || mode == "--do-enable"
                || mode == "--do-disable")
            {
                // 可选第二参数为父进程已验证的目标触控板 ID（UAC
                // 通道绑定目标，子进程只操作该 ID 且复查其触控板
                // 身份）；计划任务无此参数，按配置识别。
                if (args.Length > 2)
                    return CliUsageError(mode + " 最多接受一个设备 ID 参数。");
                if (args.Length == 2 && !IsPlausibleDeviceId(args[1]))
                    return CliUsageError(mode + " 的设备 ID 参数不合法。");
                string expectedId = args.Length == 2 ? args[1] : null;
                return DoSetState(mode == "--do-toggle" ? (bool?)null
                    : mode == "--do-enable", expectedId);
            }
            if (mode == "--device-enable-batch")
            {
                if (args.Length != 2)
                    return CliUsageError("--device-enable-batch 需要且只接受一个参数。");
                List<string> ids;
                if (!TryDecodeBatchPayload(args[1], out ids))
                {
                    LogWarn("批量启用载荷不合法，已拒绝执行");
                    return CliUsageError("批量启用载荷不合法。");
                }
                bool batchDenied;
                return 10 + EnableDevicesBatch(ids, out batchDenied);
            }
            if (mode == "--device-enable" || mode == "--device-disable")
            {
                if (args.Length != 2)
                    return CliUsageError(mode + " 需要且只接受一个设备 ID 参数。");
                if (!IsPlausibleDeviceId(args[1]))
                    return CliUsageError(mode + " 的设备 ID 参数不合法。");
                return SetPnpDeviceState(args[1], mode == "--device-enable");
            }
            if (mode == "--silent") return RunTray(false);
            // 走到这里说明参数未被识别（包括空字符串参数）：
            // 原样回显用户输入便于对照，附完整帮助，退出码 2，不启动托盘
            LogWarn("命令行参数错误：未知参数 "
                + (args[0].Length == 0 ? "（空参数）" : args[0]));
            ConsoleWrite("未知参数：" + (args[0].Length == 0 ? "（空参数）" : args[0]));
            CliHelp();
            return 2;
        }
        catch (Exception ex)
        {
            LogError("未处理异常（模式=" + (mode.Length == 0 ? "托盘" : mode)
                + "）：" + ex.ToString());
            if (mode == "--install" || mode == "--uninstall")
            {
                try
                {
                    MessageBox.Show(ex.Message, I18n.T("DevicePilot"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            }
            // 带参数的命令（含 -h、/? 与未知参数）都把错误打到控制台；
            // 无参数托盘模式的异常只记日志，不弹控制台打扰桌面
            if (args.Length > 0) ConsoleWrite("错误：" + ex.Message);
            return 1;
        }
        finally { ReleaseCrossProcessOperation(internalMutex); }
    }

    // ---------- WMI 查询健壮性 ----------
    // 所有 WMI 查询统一带超时：WMI 服务卡死/重启中时，无超时的
    // Get()/枚举会让后台线程永久挂起，单飞标志（类别扫描/鼠标
    // 检测/托盘查询锁）随之永不复位，托盘状态再也不刷新。
    // ReturnImmediately=半同步枚举，超时对枚举等待同样生效；
    // 超时抛 ManagementException，调用方按「查询失败」处理
    // （保留旧缓存/退避重试），绝不拿半截结果冒充完整扫描。
    private static ManagementObjectSearcher NewWmiSearcher(
        string query, int timeoutSeconds)
    {
        ManagementObjectSearcher searcher =
            new ManagementObjectSearcher(query);
        try
        {
            searcher.Options.Timeout =
                TimeSpan.FromSeconds(timeoutSeconds);
            searcher.Options.ReturnImmediately = true;
            searcher.Options.BlockSize = 64;
        }
        catch { }
        return searcher;
    }

    // ProblemCode 安全转换：WMI 返回异常类型（字符串/浮点/超大
    // 整数/布尔）时 Convert.ToInt32 会抛异常拖垮整次扫描，或把
    // null 转成 0 冒充「已开启」。统一口径：读不到/类型不对/
    // 超出合理范围一律 -1（未知），操作入口据此拒绝，绝不盲动。
    private static int SafeProblemCode(object value)
    {
        if (value == null || value is bool) return -1;
        try
        {
            long code = Convert.ToInt64(value,
                CultureInfo.InvariantCulture);
            return code >= 0 && code <= 999 ? (int)code : -1;
        }
        catch { return -1; }
    }

    // 设备 ID/名称长度上限：异常驱动返回超长字符串时不撑大
    // 缓存/菜单/历史。ID 超过形态上限（512）视为不可信行跳过；
    // 名称截断到 256 字符足够显示。
    private static bool IsUsableDeviceId(string id)
    {
        return !String.IsNullOrEmpty(id) && id.Length <= 512;
    }

    private static string TruncateDeviceName(string name)
    {
        if (name == null) return "";
        return name.Length <= 256 ? name : name.Substring(0, 256);
    }

    // 全量扫描行数上限：正常机器 PnP 设备几百台。WMI 异常返回
    // 海量行时整批判定扫描失败（抛异常由调用方保留旧缓存），
    // 绝不把截断的半截清单当完整结果——半截清单会误报
    // 「设备不存在」甚至漏掉受保护判定。
    private const int MaxScanRows = 8192;

    // 设备启停方法调用：带 50 秒超时（与外层 Join 总等待对齐，
    // WMI 服务卡死时调用本身能返回而不是永久挂起后台线程）。
    // 返回值缺失/类型异常一律记 uint.MaxValue（失败），绝不把
    // Convert.ToUInt32(null)=0 当成「Windows 已确认成功」——
    // 最终成败虽还有实际状态验证兜底，返回值口径也要如实。
    private static uint InvokePnpMethod(ManagementObject target,
        string method)
    {
        InvokeMethodOptions options = new InvokeMethodOptions();
        try { options.Timeout = TimeSpan.FromSeconds(50); }
        catch { }
        using (ManagementBaseObject result =
            target.InvokeMethod(method, null, options))
        {
            if (result == null) return UInt32.MaxValue;
            object value = result["ReturnValue"];
            if (value == null || value is bool) return UInt32.MaxValue;
            try
            {
                ulong code = Convert.ToUInt64(value,
                    CultureInfo.InvariantCulture);
                return code <= UInt32.MaxValue
                    ? (uint)code : UInt32.MaxValue;
            }
            catch { return UInt32.MaxValue; }
        }
    }

    public static List<DeviceCandidate> ScanAllDevices(string category)
    {
        List<DeviceCandidate> items = new List<DeviceCandidate>();
        HashSet<string> seenProtected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int rowCount = 0;
        using (ManagementObjectSearcher s = NewWmiSearcher(
            "SELECT DeviceID,Name,PNPClass,ConfigManagerErrorCode FROM Win32_PnPEntity", 20))
        using (ManagementObjectCollection results = s.Get())
        foreach (ManagementObject d in results)
        using (d)
        {
            if (++rowCount > MaxScanRows)
                throw new InvalidOperationException(
                    "设备扫描返回行数异常（超过 " + MaxScanRows + "），已放弃本次扫描");
            string id, name, pnpClass;
            int rowCode;
            try
            {
                // 单行属性读取失败（设备正被拔出/驱动重载）只跳过
                // 该行，不拖垮整次扫描；跳过的设备按「不存在」
                // 处理，操作入口会拒绝，不会误操作
                id = Convert.ToString(d["DeviceID"]);
                name = TruncateDeviceName(
                    CleanDeviceName(Convert.ToString(d["Name"])));
                pnpClass = Convert.ToString(d["PNPClass"]);
                rowCode = SafeProblemCode(d["ConfigManagerErrorCode"]);
            }
            catch { continue; }
            string pnp = pnpClass;
            // 空名称不跳过：与触控板候选同一资格口径（强特征触控板
            // 名称为空也要进清单、能操作），显示名用占位名且不含 ID
            if (!IsUsableDeviceId(id)) continue;
            // 分类统一走 DeviceClassifier（受保护最先、白名单可操作、
            // 信号冲突拒绝），与触控板候选评分同一口径；
            // 管理员子进程 SetPnpDeviceState 复查也走这里，自动受益。
            bool protect;
            string cat = DeviceClassifier.Classify(id, name, pnp, out protect);
            if (category!="全部设备")
            {
                if (category=="其他设备")
                {
                    if (cat=="触控板" || cat=="鼠标" || cat=="麦克风" || cat=="扬声器" || cat=="音频设备" || cat=="摄像头" || cat=="键盘（受保护）" || cat=="系统/存储（受保护）") continue;
                }
                else if (cat!=category) continue;
            }
            // Firmware/WMI can expose the same protected system device repeatedly.
            // Keep one visible row per identical protected device name and category.
            // 空名称用 ID 做去重键（仅内部去重，不显示），免得多台
            // 空名受保护设备被占位名合并成一行
            string dedupeName = String.IsNullOrEmpty(name) ? id : name.Trim();
            if (protect && !seenProtected.Add(cat + "|" + dedupeName)) continue;
            items.Add(new DeviceCandidate { Id=id,
                Name=String.IsNullOrEmpty(name)
                    ? I18n.T("未命名设备") : name,
                Category=cat, Protected=protect, Code=rowCode });
        }
        items.Sort(delegate(DeviceCandidate a, DeviceCandidate b){int ar=DeviceCategoryOrder(a.Category),br=DeviceCategoryOrder(b.Category);if(ar!=br)return ar.CompareTo(br);int categoryCompare=String.Compare(a.Category,b.Category,StringComparison.CurrentCultureIgnoreCase);return categoryCompare!=0?categoryCompare:String.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase);});
        return items;
    }

    private static int DeviceCategoryOrder(string category)
    {
        switch(category){case "触控板":return 0;case "鼠标":return 1;case "麦克风":return 2;case "扬声器":return 3;case "摄像头":return 4;case "音频设备":return 5;case "键盘（受保护）":return 6;case "系统/存储（受保护）":return 7;default:return 8;}
    }

    private static string CleanDeviceName(string value)
    {
        if (String.IsNullOrEmpty(value)) return "";
        StringBuilder clean = new StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char ch in value)
        {
            if (Char.IsControl(ch) || Char.IsWhiteSpace(ch)) { pendingSpace = clean.Length > 0; continue; }
            if (pendingSpace) clean.Append(' ');
            clean.Append(ch); pendingSpace = false;
        }
        return clean.ToString().Trim();
    }

    // Windows 命令行参数加引号（CommandLineToArgvW 规则）：
    // 引号前的反斜杠串翻倍、双引号本身用反斜杠转义、尾部反斜杠
    // 翻倍免得转义闭合引号。设备 ID 含空格/引号/尾部反斜杠时
    // 管理员子进程收到的参数才与原 ID 一字不差
    private static string QuoteCommandLineArgument(string value)
    {
        StringBuilder quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char ch in value)
        {
            if (ch == '\\') { backslashes++; continue; }
            if (ch == '"')
                quoted.Append('\\', backslashes * 2 + 1).Append('"');
            else
                quoted.Append('\\', backslashes).Append(ch);
            backslashes = 0;
        }
        quoted.Append('\\', backslashes * 2).Append('"');
        return quoted.ToString();
    }

    // 设备 ID 形态校验（内部入口参数/批量载荷共用）：PnP 实例 ID
    // 恒含反斜杠、长度有界、无控制字符、无首尾空白。含分号/引号/
    // 等号的 ID 本身合法（靠参数引用与载荷编码原样传递），不在此
    // 拒绝；真正的身份判定靠扫描复查分类，不靠形态猜测。
    private static bool IsPlausibleDeviceId(string id)
    {
        if (String.IsNullOrEmpty(id) || id.Length > 512) return false;
        if (id.IndexOf('\\') < 0 || id.Trim() != id) return false;
        foreach (char ch in id)
            if (Char.IsControl(ch)) return false;
        return true;
    }

    // 批量启用载荷：Base64(UTF-8，每行一个设备 ID)。用换行分隔
    // 而非分号——ID 本身可含分号，分号分隔会把一个 ID 拆成两段、
    // 误启用恰好等于后段的另一台设备。单批上限 64 台，父进程
    // 超量时分批下发（见 EnableDevicesBatch），载荷长度与子进程
    // 等待时间都有界，绝不无限批量/无限等待。
    private const int MaxBatchDevices = 64;

    private static string EncodeBatchPayload(List<string> ids)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(
            String.Join("\n", ids.ToArray())));
    }

    // 严格解码：长度/台数/每台形态/重复 ID 任一不合规整批拒绝，
    // 不部分执行来历不明的载荷。严格 UTF-8，坏字节不产生替换符
    // 垃圾 ID 拿去匹配设备。
    private static bool TryDecodeBatchPayload(string payload,
        out List<string> ids)
    {
        ids = null;
        if (String.IsNullOrEmpty(payload) || payload.Length > 32768)
            return false;
        try
        {
            string decoded = new UTF8Encoding(false, true).GetString(
                Convert.FromBase64String(payload));
            string[] parts = decoded.Split('\n');
            if (parts.Length == 0 || parts.Length > MaxBatchDevices)
                return false;
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string part in parts)
            {
                if (!IsPlausibleDeviceId(part) || !seen.Add(part))
                    return false;
                result.Add(part);
            }
            ids = result;
            return true;
        }
        catch { return false; }
    }

    // 按 ID 在全量扫描中定位设备。同一 ID 出现多行且分类/保护
    // 标记/状态不一致时 ambiguous=true（身份说不清，调用方拒绝
    // 操作）；多行完全一致视为同一设备。受保护行优先返回，
    // 保证拒绝口径不被先出现的同 ID 可操作行掩盖。
    private static DeviceCandidate FindScannedDevice(string id,
        out bool ambiguous)
    {
        ambiguous = false;
        DeviceCandidate found = null;
        foreach (DeviceCandidate d in ScanAllDevices("全部设备"))
        {
            if (!String.Equals(d.Id, id,
                    StringComparison.OrdinalIgnoreCase)) continue;
            if (found == null) { found = d; continue; }
            if (found.Protected != d.Protected
                || found.Category != d.Category
                || found.Code != d.Code)
            {
                ambiguous = true;
                if (d.Protected && !found.Protected) found = d;
            }
        }
        return found;
    }

    // 设备操作预检（父进程与管理员子进程共用同一口径）：返回 -1
    // 表示可继续执行，其余为最终结果码（0=已达目标无需操作，
    // 1=状态异常/身份不明确，2=未找到，4=受保护拒绝）。父进程
    // 预检不过时直接拒绝、不弹 UAC；子进程执行前再预检一遍，
    // 不信任父进程结论（等待 UAC 期间设备可能被拔掉/换分类）。
    private static int PrecheckDeviceOperation(string id, bool enabled,
        out DeviceCandidate target, out int before)
    {
        bool ambiguous;
        target = FindScannedDevice(id, out ambiguous);
        before = target == null ? -1 : GetDeviceCode(id);
        if (target == null) return 2;
        if (ambiguous) return target.Protected ? 4 : 1;
        if (target.Protected) return 4;
        int expected = enabled ? 0 : 22;
        if (before == expected) return 0;
        if (before != 0 && before != 22) return 1;
        return -1;
    }

    // 通用设备启停。安全规则与触控板主路径一致：
    // 父进程先预检（受保护/未找到/状态异常/已达目标不弹 UAC 直接
    // 定结果），管理员子进程内按 ID 重新扫描复查分类，受保护/
    // 查不到/身份不明确一律拒绝，绝不信任调用方传入的 ID；
    // WMI 只调用唯一匹配实例（多实例匹配整批拒绝，不逐个启停）；
    // 操作后轮询实际状态验证（有界），不报假成功；WMI 调用带
    // 超时等待。返回 0 成功，1 失败，2 未找到，3 权限被拒绝，
    // 4 受保护拒绝。
    public static int SetPnpDeviceState(string id, bool enabled)
    {
        if (!IsPlausibleDeviceId(id)) return 2;
        if (!IsAdmin())
        {
            DeviceCandidate preTarget; int preBefore;
            int pre = PrecheckDeviceOperation(id, enabled,
                out preTarget, out preBefore);
            if (pre >= 0)
            {
                Log("设备启停预检拒绝/跳过（未申请管理员权限）："
                    + (enabled ? "启用 " : "禁用 ") + id
                    + "，结果码=" + pre
                    + "，当前状态=" + StateText(preBefore));
                return pre;
            }
            // 普通权限请求与权限结果都入日志（子进程内还会记操作开始/结果）
            Log("设备启停请求（普通权限，申请管理员子进程）："
                + (enabled ? "启用 " : "禁用 ") + id);
            int elevatedCode = RelaunchElevated("--device-"
                + (enabled ? "enable" : "disable") + " "
                + QuoteCommandLineArgument(id));
            if (elevatedCode == 3)
                LogWarn("设备启停权限申请结果：用户拒绝或申请失败");
            else
                Log("设备启停权限申请结果：子进程退出码 " + elevatedCode);
            return elevatedCode;
        }
        DeviceCandidate target; int before;
        int check = PrecheckDeviceOperation(id, enabled,
            out target, out before);
        if (check == 2) { LogWarn("设备启停拒绝：未找到设备 " + id); return 2; }
        if (check == 4)
        {
            LogWarn("设备启停拒绝：受保护或身份不明确设备 "
                + target.Name + "（" + target.Category + "）");
            return 4;
        }
        int expected = enabled ? 0 : 22;
        Log("设备启停开始：" + (enabled ? "启用 " : "禁用 ") + target.Name
            + "（" + target.Category + "），操作前状态=" + StateText(before));
        if (check == 0)
        {
            Log("设备启停跳过：" + target.Name + " 已经是" + StateText(before));
            return 0;
        }
        if (check == 1)
        {
            LogWarn("设备启停取消：状态异常或身份不明确 ProblemCode="
                + before + " " + target.Name);
            return 1;
        }
        uint returnValue = UInt32.MaxValue; Exception invokeError = null;
        int matchCount = 0;
        Thread worker = new Thread(delegate()
        {
            List<ManagementObject> matches =
                new List<ManagementObject>();
            try {
                string escaped=EscapeWqlString(id);
                using (ManagementObjectSearcher s=NewWmiSearcher("SELECT * FROM Win32_PnPEntity WHERE DeviceID='"+escaped+"'", 10))
                using (ManagementObjectCollection results=s.Get())
                foreach (ManagementObject d in results)
                {
                    // 匹配行异常多时有界收集：超过 1 即整批拒绝，
                    // 不必把海量实例全攒进内存
                    matches.Add(d);
                    if (matches.Count > 64) break;
                }
                matchCount = matches.Count;
                // 只调用唯一匹配实例：多实例同 ID 时逐个启停会
                // 误伤非目标设备，整批拒绝交设备管理器处理
                if (matches.Count == 1)
                    returnValue = InvokePnpMethod(matches[0],
                        enabled ? "Enable" : "Disable");
            } catch(Exception ex) { invokeError = ex; }
            finally
            {
                foreach (ManagementObject d in matches)
                    try { d.Dispose(); } catch { }
            }
        });
        worker.IsBackground = true;
        if (!TryStartThread(worker, "设备启停")) return 1;
        if (!worker.Join(OperationTimeoutMs) && !worker.Join(50000))
        {
            // WMI 调用无法中途取消：超时如实报失败并注明可能仍在
            // 后台完成，绝不报成功；调用方历史按失败记，实际状态
            // 以设备管理器/重新扫描为准
            LogWarn("设备启停超时（可能仍在后台处理），当前状态="
                + StateText(GetDeviceCode(id)) + " " + target.Name);
            return 1;
        }
        int after = GetDeviceCode(id);
        // 状态变化可能滞后于 API 返回：有界轮询确认（约 5 秒），
        // 不因单次早读把已生效操作误报失败、诱导用户重复操作
        for (int i = 0; i < 10 && after != expected
                && invokeError == null && returnValue == 0
                && matchCount == 1; i++)
        {
            Thread.Sleep(500);
            after = GetDeviceCode(id);
        }
        if (matchCount != 1 || invokeError != null
            || returnValue != 0 || after != expected)
        {
            LogError("设备启停失败：" + target.Name
                + " 匹配实例数=" + matchCount
                + " ReturnValue=" + returnValue
                + (invokeError != null ? " " + invokeError.Message : "")
                + " 操作前状态=" + StateText(before)
                + "，操作后状态=" + StateText(after));
            return 1;
        }
        Log("设备启停成功：" + target.Name + " 状态=" + StateText(before)
            + " -> " + StateText(after) + "，ReturnValue=" + returnValue);
        return 0;
    }

    // 批量恢复等待上限按单批设备数缩放：单台 WMI 操作最长约
    // 60 秒加扫描/验证余量按 70 秒计，另加 30 秒启动与 UAC
    // 等待。固定 120 秒会在设备多时误杀正在正常执行的管理员
    // 子进程；单批封顶 64 台，等待上限随之有界。
    private static int BatchRestoreTimeoutMs(int deviceCount)
    {
        return 30000 + Math.Min(Math.Max(1, deviceCount),
            MaxBatchDevices) * 70000;
    }

    // 恢复汇总统一口径（托盘/CLI 共用）：逐台以操作后实际
    // ProblemCode 复查计数，0=成功，其余（含读不到）=失败，
    // 不只看批量子进程的返回值，避免汇总与历史记录对不上。
    private static void SummarizeRestoreCodes(List<int> codes,
        out int succeeded, out int failed)
    {
        succeeded = 0;
        failed = 0;
        if (codes == null) return;
        foreach (int code in codes)
            if (code == 0) succeeded++; else failed++;
    }

    // 恢复名单按 ID 去重：同一设备重复行只处理/计数一次，
    // 避免汇总与历史把一台算成多台。保留首次出现行。
    private static List<DeviceCandidate> DedupeDevicesById(
        List<DeviceCandidate> devices)
    {
        List<DeviceCandidate> result = new List<DeviceCandidate>();
        HashSet<string> seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (DeviceCandidate d in devices)
        {
            if (seen.Add(d.Id)) result.Add(d);
            else LogWarn("恢复名单含重复设备行，已去重：" + d.Name);
        }
        return result;
    }

    // 批量启用多个设备：管理员子进程内逐个按 ID 复查分类后启用，
    // 一次 UAC 处理一批（单批上限 64 台，超量分批、每批一次 UAC）。
    // 父进程先单次扫描预检：受保护/未找到/状态异常计失败且不下发，
    // 已启用直接算成功不下发，全部无需下发时不弹 UAC。返回失败
    // 个数（纯计数，失败 3 台就返回 3）；权限被拒绝单独经
    // permissionDenied 传出，与计数绝不共用同一个返回值——
    // 旧口径用 3 表示被拒，恰好失败 3 台时会被误判为权限被拒。
    // permissionDenied=true 表示某批 UAC 被拒、其后设备未处理
    // （已计入失败数），调用方据此中止且不再弹第二次 UAC。
    public static int EnableDevicesBatch(List<string> ids,
        out bool permissionDenied)
    {
        permissionDenied = false;
        if (ids == null || ids.Count == 0) return 0;
        // 去重 + 形态校验：重复 ID 只处理一次，形态不合法计失败
        List<string> valid = new List<string>();
        HashSet<string> seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        int failed = 0;
        foreach (string id in ids)
        {
            if (!IsPlausibleDeviceId(id)) { failed++; continue; }
            if (seen.Add(id)) valid.Add(id);
        }
        if (IsAdmin())
        {
            foreach (string id in valid)
                if (SetPnpDeviceState(id, true) != 0) failed++;
            if (failed > 0)
                LogWarn("批量启用完成：共 " + ids.Count + " 个，失败 "
                    + failed + " 个");
            else
                Log("批量启用完成：共 " + ids.Count + " 个，失败 0 个");
            return failed;
        }
        // 父进程预检（单次全量扫描）：只把确需启用的可操作设备
        // 下发给管理员子进程，子进程内仍逐台复查
        Dictionary<string, DeviceCandidate> scanned =
            new Dictionary<string, DeviceCandidate>(
                StringComparer.OrdinalIgnoreCase);
        HashSet<string> ambiguousIds = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (DeviceCandidate d in ScanAllDevices("全部设备"))
        {
            DeviceCandidate existing;
            if (!scanned.TryGetValue(d.Id, out existing))
                scanned[d.Id] = d;
            else if (existing.Protected != d.Protected
                || existing.Category != d.Category
                || existing.Code != d.Code)
            {
                ambiguousIds.Add(d.Id);
                if (d.Protected && !existing.Protected)
                    scanned[d.Id] = d;
            }
        }
        List<string> need = new List<string>();
        foreach (string id in valid)
        {
            DeviceCandidate target;
            if (!scanned.TryGetValue(id, out target)
                || ambiguousIds.Contains(id) || target.Protected)
            { failed++; continue; }
            int code = GetDeviceCode(id);
            if (code == 0) continue;        // 已启用，无需下发
            if (code != 22) { failed++; continue; }
            need.Add(id);
        }
        if (need.Count == 0)
        {
            Log("批量启用预检完成：无需下发管理员子进程，失败 "
                + failed + " 个");
            return failed;
        }
        Log("批量启用请求（普通权限，申请管理员子进程）：共 "
            + need.Count + " 个设备");
        for (int offset = 0; offset < need.Count;
                offset += MaxBatchDevices)
        {
            int count = Math.Min(MaxBatchDevices, need.Count - offset);
            List<string> chunk = need.GetRange(offset, count);
            int code = RelaunchElevated(
                "--device-enable-batch " + EncodeBatchPayload(chunk),
                BatchRestoreTimeoutMs(count));
            // 子进程退出码 10+失败个数，避免与 UAC 拒绝码 3 撞车
            if (code == 3)
            {
                LogWarn("批量启用权限申请结果：用户拒绝或申请失败");
                permissionDenied = true;
                failed += need.Count - offset;
                break;
            }
            failed += code >= 10
                ? Math.Min(code - 10, count) : count;
        }
        if (failed > 0)
            LogWarn("批量启用完成：共 " + ids.Count + " 个，失败 "
                + failed + " 个");
        else
            Log("批量启用完成：共 " + ids.Count + " 个，失败 0 个");
        return failed;
    }

    // 一键恢复全部被禁用的可操作设备（托盘菜单入口）。
    // 触控板走既有权限通道（计划任务/UAC 按设置），其余设备一次 UAC 批量处理；
    // 结果以实际状态验证为准汇总气泡，绝不假报成功。
    // 全程持有全局操作锁（触控板段走同一通道，不再单独抢锁），
    // 与托盘切换/通用设备操作互斥；排队的触控板请求在释放时自动执行。
    public static void RestoreAllDevices()
    {
        if (!TryAcquireOperation(OperationGeneric))
        {
            ShowBalloon(3000, I18n.T("操作进行中，请稍候。"), ToolTipIcon.Info);
            return;
        }
        StampManualAction(); // 恢复全部是手动意图，压过在途自动化边沿
        Thread worker = new Thread(delegate()
        {
            int succeeded = 0, failed = 0;
            bool permissionDenied = false;
            Mutex crossMutex = null;
            try
            {
                // 跨进程操作锁：CLI 持锁时等待串行，不并发操作
                if (!TryAcquireCrossProcessOperation(out crossMutex, 180000))
                {
                    ShowBalloon(4000,
                        I18n.T("另一个 DevicePilot 进程正在操作设备，请稍候再试。"),
                        ToolTipIcon.Warning);
                    return;
                }
                List<DeviceCandidate> disabled = new List<DeviceCandidate>();
                foreach (DeviceCandidate d in ScanAllDevices("全部设备"))
                    if (!d.Protected && d.Code == 22) disabled.Add(d);
                disabled = DedupeDevicesById(disabled);
                if (disabled.Count == 0)
                {
                    ShowBalloon(2500, I18n.T("没有被禁用的设备，无需恢复。"), ToolTipIcon.Info);
                    return;
                }
                string error;
                DeviceCandidate touchpad = ResolveDevice(out error);
                // 先分区：触控板单独走既有权限通道，其余进批量名单，
                // 这样触控板段权限被拒时能明确中止且知道未处理数量
                DeviceCandidate disabledTouchpad = null;
                List<string> batchIds = new List<string>();
                List<DeviceCandidate> batchDevices = new List<DeviceCandidate>();
                foreach (DeviceCandidate d in disabled)
                {
                    if (touchpad != null && String.Equals(d.Id, touchpad.Id,
                        StringComparison.OrdinalIgnoreCase))
                        disabledTouchpad = d;
                    else { batchIds.Add(d.Id); batchDevices.Add(d); }
                }
                if (disabledTouchpad != null)
                {
                    int code = RequestSetState(true, true, disabledTouchpad.Id);
                    if (code == 3)
                    {
                        // 权限被拒绝（UAC 点否/计划任务不可用）：中止整个恢复，
                        // 不再处理批量名单，避免紧接着再弹第二次 UAC
                        failed += 1 + batchIds.Count;
                        RecordOperationHistory(disabledTouchpad.Name, "触控板",
                            true, false, "restore");
                        foreach (DeviceCandidate d in batchDevices)
                            RecordOperationHistory(d.Name, d.Category,
                                true, false, "restore");
                        permissionDenied = true;
                        ClearPendingTouchpadRequest();
                        LogWarn("恢复全部设备中止：权限被拒绝，未处理其余 "
                            + batchIds.Count + " 个设备");
                        ShowBalloon(4000, String.Format(
                            I18n.T("权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。"),
                            UiStateText(GetDeviceCode(disabledTouchpad.Id))),
                            ToolTipIcon.Warning);
                        return;
                    }
                    bool ok = false;
                    if (code == 0)
                    {
                        // 计划任务异步执行，轮询实际状态确认
                        for (int i = 0; i < 40 && !ok; i++)
                        {
                            if (GetDeviceCode(disabledTouchpad.Id) == 0) ok = true;
                            else Thread.Sleep(500);
                        }
                        ok = ok || GetDeviceCode(disabledTouchpad.Id) == 0;
                    }
                    if (ok) succeeded++; else failed++;
                    RecordOperationHistory(disabledTouchpad.Name, "触控板",
                        true, ok, "restore");
                }
                if (batchIds.Count > 0)
                {
                    bool batchDenied;
                    int result = EnableDevicesBatch(batchIds,
                        out batchDenied);
                    if (batchDenied)
                    {
                        // 批量段权限被拒同样清排队，不紧接着再弹 UAC；
                        // 失败数以实际状态复查为准逐台计数（result
                        // 只是子进程口径，不与复查重复相加）
                        permissionDenied = true;
                        // 计数与历史同一口径：每台只复查一次，
                        // ok 同值既计数又记历史。旧口径计数按
                        // 复查、历史一律记失败，被拒前已恢复的
                        // 设备会出现汇总成功、历史假失败
                        foreach (DeviceCandidate d in batchDevices)
                        {
                            bool ok = GetDeviceCode(d.Id) == 0;
                            if (ok) succeeded++; else failed++;
                            RecordOperationHistory(d.Name, d.Category,
                                true, ok, "restore");
                        }
                        ClearPendingTouchpadRequest();
                    }
                    else
                    {
                        // 汇总与历史同一口径：逐台 GetDeviceCode 复查
                        // 计数（与 CLI 一致），不只看批量返回值
                        List<int> codes = new List<int>();
                        foreach (DeviceCandidate d in batchDevices)
                        {
                            int deviceCode = GetDeviceCode(d.Id);
                            codes.Add(deviceCode);
                            RecordOperationHistory(d.Name, d.Category, true,
                                deviceCode == 0, "restore");
                        }
                        int batchOk, batchFailed;
                        SummarizeRestoreCodes(codes,
                            out batchOk, out batchFailed);
                        succeeded += batchOk;
                        failed += batchFailed;
                        if (batchFailed != result)
                            LogWarn("批量恢复汇总按实际状态复查：子进程报告失败 "
                                + result + " 个，复查失败 "
                                + batchFailed + " 个");
                    }
                }
                if (failed > 0)
                    LogWarn("恢复全部设备：成功 " + succeeded + " 个，失败 "
                        + failed + " 个");
                else
                    Log("恢复全部设备：成功 " + succeeded + " 个，失败 0 个");
                // 有失败时汇总气泡带下一步，不只报个数
                ShowBalloon(failed == 0 ? 4000 : 6000, String.Format(
                    I18n.T(failed == 0
                        ? "恢复完成：成功 {0} 个，失败 {1} 个。"
                        : "恢复完成：成功 {0} 个，失败 {1} 个。建议：查看日志，或在设备管理器中手动启用失败的设备。"),
                    succeeded, failed),
                    failed == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
            }
            catch (Exception ex)
            {
                LogError("恢复全部设备异常：" + ex.Message);
                ShowBalloon(4000, I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"), ToolTipIcon.Warning);
            }
            finally
            {
                ReleaseCrossProcessOperation(crossMutex);
                RefreshCategoryDeviceCacheAsync(null);
                UiPost(delegate
                {
                    currentStateKey = null;
                    UpdateTrayState();
                    SettingsForm.RefreshIfOpen();
                });
                // 释放全局锁；恢复期间排队的触控板请求随即自动执行，
                // 权限被拒时排队请求丢弃提示，不连环弹 UAC
                ReleaseOperationAndDrainPending(permissionDenied);
            }
        });
        worker.IsBackground = true;
        if (!TryStartThread(worker, "恢复全部设备"))
        {
            // worker 没起来：释放操作锁并排空排队请求，气泡
            // 明确失败，不留 operationState 卡死挡后续操作
            ReleaseOperationAndDrainPending(false);
            ShowBalloon(4000,
                I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"),
                ToolTipIcon.Warning);
        }
    }

    // ---------- 检查更新（GitHub Releases，手动触发，异步，失败说人话不假报） ----------
    // 隐私：只有用户点「检查更新」才联网；请求只带 User-Agent
    // DevicePilot/<版本>，不带任何设备/用户标识，无遥测、无后台自动检查。
    // 解析不出来（tag 缺失/版本号不合法/响应过大）一律按检查失败处理，
    // 绝不误报「已是最新版本」。
    private const int UpdateResponseLimitBytes = 2 * 1024 * 1024;
    private const int UpdateNotesLimitChars = 20000;
    private const string UpdateApiUrl =
        "https://api.github.com/repos/coconutbobo/DevicePilot/releases/latest";
    private const string UpdateFallbackUrl =
        "https://github.com/coconutbobo/DevicePilot/releases";
    private static int updateCheckRunning;

    // done(错误信息或null, 最新版本号, 发行说明, 下载页URL)。
    // 已有检查在跑时返回 false 且不调用 done，防重复点击/多窗口并发。
    public static bool CheckForUpdateAsync(Action<string, string, string, string> done)
    {
        return CheckForUpdateAsync(done, UpdateApiUrl);
    }

    private static bool CheckForUpdateAsync(
        Action<string, string, string, string> done, string apiUrl)
    {
        if (Interlocked.CompareExchange(ref updateCheckRunning, 1, 0) != 0)
            return false;
        if (!TryQueueWorkItem(delegate
        {
            string error = null, version = null, notes = null, url = null;
            try
            {
                string json = FetchUpdateJson(apiUrl);
                if (!TryParseRelease(json, out version, out notes, out url))
                    throw new Exception("发行版信息无法解析（tag 缺失或版本号不合法）");
                Log("检查更新：最新版本 " + version + "，当前 " + CurrentVersion);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogWarn("检查更新失败：" + ex.Message);
            }
            Interlocked.Exchange(ref updateCheckRunning, 0);
            // 回调抛异常不能崩掉进程（线程池未捕获异常会终止程序）
            try { done(error, version, notes, url); }
            catch (Exception ex) { LogError("检查更新回调失败：" + ex.Message); }
        }, "检查更新"))
        {
            // 投递失败：复位单飞并回调错误，按钮状态能恢复，
            // 不假报已是最新、也不让后续检查永久被单飞挡住
            Interlocked.Exchange(ref updateCheckRunning, 0);
            try { done("检查更新启动失败", null, null, null); }
            catch (Exception ex)
            { LogError("检查更新回调失败：" + ex.Message); }
        }
        return true;
    }

    // 请求 GitHub API 并返回响应文本；重定向手动跟随并校验同源，
    // 响应限 2 MB，整轮（含重定向与读 body）限 20 秒。
    private static string FetchUpdateJson(string apiUrl)
    {
        // TLS：GitHub 要求 TLS 1.2+。系统默认（SystemDefault=0，
        // .NET 4.7+）已包含新协议，不要改写成显式集合把 TLS 1.3
        // 挤掉；只有旧框架的显式默认集才补上 TLS 1.2（枚举值 3072）。
        // 证书校验保持系统默认，不做任何放宽。
        try
        {
            SecurityProtocolType protocol = ServicePointManager.SecurityProtocol;
            if ((int)protocol != 0)
                ServicePointManager.SecurityProtocol =
                    protocol | (SecurityProtocolType)3072;
        }
        catch { }
        Uri uri = new Uri(apiUrl);
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        for (int redirect = 0; ; redirect++)
        {
            int remainingMs = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            if (remainingMs <= 0) throw new Exception("检查更新超时");
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "DevicePilot/" + CurrentVersion;
            request.Accept = "application/vnd.github+json";
            request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            request.Timeout = Math.Min(10000, remainingMs);
            request.ReadWriteTimeout = Math.Min(10000, remainingMs);
            request.KeepAlive = false;
            // 手动跟随重定向：自动跟随会无条件跳去任意站点
            request.AllowAutoRedirect = false;
            // 不用缓存：缓存里的旧响应会把新版误报成已是最新
            try
            {
                request.CachePolicy = new System.Net.Cache.RequestCachePolicy(
                    System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            }
            catch { }
            ApplyEnvironmentProxyIfNeeded(request, uri);
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex)
            {
                // 403/429 多为未登录请求触发 GitHub 频率限制，404/5xx
                // 同理：把状态码写进日志，界面统一提示检查失败
                HttpWebResponse errorResponse = ex.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    int code = (int)errorResponse.StatusCode;
                    errorResponse.Close();
                    throw new Exception("GitHub 返回 HTTP " + code
                        + (code == 403 || code == 429
                            ? "（可能触发了未登录请求的频率限制）" : ""));
                }
                throw;
            }
            using (response)
            {
                int status = (int)response.StatusCode;
                if (status == 301 || status == 302
                    || status == 307 || status == 308)
                {
                    string location = response.Headers["Location"];
                    Uri next;
                    // 重定向只允许同源（生产即 https://api.github.com）：
                    // 仓库改名时 GitHub 在同域名内跳转；跳去别处一律拒绝，
                    // 避免响应被劫持时把请求带到任意站点
                    if (redirect >= 3 || String.IsNullOrEmpty(location)
                        || !Uri.TryCreate(uri, location, out next)
                        || next.Scheme != uri.Scheme
                        || !String.Equals(next.Host, uri.Host,
                            StringComparison.OrdinalIgnoreCase)
                        || next.Port != uri.Port)
                        throw new Exception("GitHub 重定向目标不合法");
                    uri = next;
                    continue;
                }
                if (status != 200)
                    throw new Exception("GitHub 返回 HTTP " + status);
                if (response.ContentLength > UpdateResponseLimitBytes)
                    throw new Exception("响应过大（超过 2 MB），已放弃解析");
                using (Stream stream = response.GetResponseStream())
                using (MemoryStream buffer = new MemoryStream())
                {
                    try { stream.ReadTimeout = 10000; } catch { }
                    byte[] chunk = new byte[8192];
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        // 正常 Release JSON 只有几十 KB；超限直接判失败，
                        // 不截断后拿半截 JSON 猜版本
                        if (buffer.Length + read > UpdateResponseLimitBytes)
                            throw new Exception("响应过大（超过 2 MB），已放弃解析");
                        buffer.Write(chunk, 0, read);
                        // 总时限：单次读超时防不住慢速滴漏式响应
                        if (DateTime.UtcNow > deadline)
                            throw new Exception("读取响应超时");
                    }
                    return Encoding.UTF8.GetString(buffer.ToArray());
                }
            }
        }
    }

    // 代理：HttpWebRequest 默认读系统（IE/WinINet）代理，代理软件开
    // 「系统代理」或 TUN 模式时直接生效；但 .NET Framework 不读
    // HTTPS_PROXY 等环境变量。系统代理未生效（直连）时才用环境变量
    // 兜底，避免过期的环境变量盖掉正在用的系统代理。代理地址可能
    // 含账号密码，绝不写进日志。SOCKS 代理 WebProxy 不支持，忽略。
    private static void ApplyEnvironmentProxyIfNeeded(
        HttpWebRequest request, Uri uri)
    {
        try
        {
            IWebProxy systemProxy = WebRequest.DefaultWebProxy;
            if (systemProxy != null)
            {
                Uri viaSystem = systemProxy.GetProxy(uri);
                if (viaSystem != null && viaSystem != uri) return;
            }
            if (NoProxyMatches(uri.Host)) return;
            string value = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            if (String.IsNullOrEmpty(value))
                value = Environment.GetEnvironmentVariable("https_proxy");
            if (String.IsNullOrEmpty(value))
                value = Environment.GetEnvironmentVariable("ALL_PROXY");
            if (String.IsNullOrEmpty(value))
                value = Environment.GetEnvironmentVariable("all_proxy");
            if (String.IsNullOrEmpty(value)) return;
            value = value.Trim();
            if (value.IndexOf("://", StringComparison.Ordinal) < 0)
                value = "http://" + value;
            Uri proxyUri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out proxyUri)
                || String.IsNullOrEmpty(proxyUri.Host)) return;
            if (proxyUri.Scheme != Uri.UriSchemeHttp
                && proxyUri.Scheme != Uri.UriSchemeHttps)
            {
                LogWarn("检查更新：环境变量代理不是 HTTP 代理"
                    + "（.NET Framework 不支持 SOCKS），已忽略");
                return;
            }
            WebProxy proxy = new WebProxy(proxyUri);
            proxy.BypassProxyOnLocal = true;
            if (!String.IsNullOrEmpty(proxyUri.UserInfo))
            {
                string userInfo = proxyUri.UserInfo;
                int colon = userInfo.IndexOf(':');
                string user = colon < 0 ? userInfo
                    : userInfo.Substring(0, colon);
                string password = colon < 0 ? ""
                    : userInfo.Substring(colon + 1);
                proxy.Credentials = new NetworkCredential(
                    Uri.UnescapeDataString(user),
                    Uri.UnescapeDataString(password));
            }
            request.Proxy = proxy;
            Log("检查更新：系统代理未生效，改用环境变量里的代理（地址不记录）");
        }
        catch (Exception ex)
        {
            LogWarn("检查更新：读取代理设置失败，按直连处理：" + ex.Message);
        }
    }

    // NO_PROXY/no_proxy 里命中目标主机时不走环境变量代理
    private static bool NoProxyMatches(string host)
    {
        string value = Environment.GetEnvironmentVariable("NO_PROXY");
        if (String.IsNullOrEmpty(value))
            value = Environment.GetEnvironmentVariable("no_proxy");
        if (String.IsNullOrEmpty(value)) return false;
        foreach (string raw in value.Split(','))
        {
            string entry = raw.Trim().ToLowerInvariant();
            int colon = entry.LastIndexOf(':');
            if (colon > 0) entry = entry.Substring(0, colon);
            entry = entry.TrimStart('.');
            if (entry.Length == 0) continue;
            if (entry == "*"
                || String.Equals(host, entry,
                    StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + entry,
                    StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // 解析 GitHub Release JSON：tag 必须存在且版本号合法，否则返回
    // false（上层按检查失败提示）；下载页 URL 不在白名单时回退固定
    // 仓库地址；发行说明可空、超长截断。
    internal static bool TryParseRelease(string json,
        out string version, out string notes, out string url)
    {
        version = null;
        notes = "";
        url = UpdateFallbackUrl;
        if (String.IsNullOrEmpty(json)) return false;
        Dictionary<string, string> fields = TopLevelStringFields(json);
        string tag;
        if (!fields.TryGetValue("tag_name", out tag)) return false;
        version = NormalizeVersionTag(tag);
        if (version == null) return false;
        string htmlUrl;
        if (fields.TryGetValue("html_url", out htmlUrl)
            && IsAllowedDownloadUrl(htmlUrl))
            url = htmlUrl;
        string body;
        if (fields.TryGetValue("body", out body) && body != null)
            notes = CleanReleaseNotes(body);
        return true;
    }

    // 下载页 URL 白名单：只允许 https 的 github.com 本仓库路径，
    // 避免响应被篡改时把用户带到任意站点（含 github.com 上别人的仓库）
    internal static bool IsAllowedDownloadUrl(string url)
    {
        Uri uri;
        return !String.IsNullOrEmpty(url)
            && Uri.TryCreate(url, UriKind.Absolute, out uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && String.Equals(uri.Host, "github.com",
                StringComparison.OrdinalIgnoreCase)
            && String.IsNullOrEmpty(uri.UserInfo)
            && uri.AbsolutePath.StartsWith("/coconutbobo/DevicePilot/",
                StringComparison.OrdinalIgnoreCase);
    }

    // 发行说明清洗：统一换行（TextBox 只认 \r\n）、去掉会截断显示的
    // 控制符、超长截断（弹窗里滚动查看，完整说明在下载页）
    private static string CleanReleaseNotes(string body)
    {
        StringBuilder builder = new StringBuilder(body.Length);
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c == '\r')
            {
                builder.Append("\r\n");
                if (i + 1 < body.Length && body[i + 1] == '\n') i++;
            }
            else if (c == '\n') builder.Append("\r\n");
            else if (c == '\t' || c >= ' ') builder.Append(c);
        }
        string text = builder.ToString().Trim();
        if (text.Length > UpdateNotesLimitChars)
        {
            text = text.Substring(0, UpdateNotesLimitChars);
            // 别把代理对（emoji 等）从中间切开
            if (Char.IsHighSurrogate(text[text.Length - 1]))
                text = text.Substring(0, text.Length - 1);
            text += "\r\n…";
        }
        return text;
    }

    // 只取 JSON 顶层对象的字符串字段（tag_name/html_url/body）。
    // 不引入 JSON 库，也不用正则全文搜索：正则会把发行说明正文里
    // 出现的 "tag_name": "..." 当成真字段，且处理不好转义与空白。
    // 结构异常时返回已取到的字段，上层按缺字段判失败。
    private static Dictionary<string, string> TopLevelStringFields(string json)
    {
        Dictionary<string, string> fields = new Dictionary<string, string>();
        int i = 0;
        SkipJsonWhitespace(json, ref i);
        if (i >= json.Length || json[i] != '{') return fields;
        i++;
        while (i < json.Length)
        {
            SkipJsonWhitespace(json, ref i);
            if (i >= json.Length) break;
            if (json[i] == '}') break;
            if (json[i] == ',') { i++; continue; }
            if (json[i] != '"') break;
            string key = ReadJsonString(json, ref i);
            if (key == null) break;
            SkipJsonWhitespace(json, ref i);
            if (i >= json.Length || json[i] != ':') break;
            i++;
            SkipJsonWhitespace(json, ref i);
            if (i < json.Length && json[i] == '"')
            {
                string value = ReadJsonString(json, ref i);
                if (value == null) break;
                if (!fields.ContainsKey(key)) fields[key] = value;
            }
            else if (!SkipJsonValue(json, ref i)) break;
        }
        return fields;
    }

    private static void SkipJsonWhitespace(string json, ref int i)
    {
        while (i < json.Length
            && (json[i] == ' ' || json[i] == '\t'
                || json[i] == '\r' || json[i] == '\n'))
            i++;
    }

    // 读一个 JSON 字符串并按 JSON 规则反转义；非法转义/裸控制符/
    // 未闭合都返回 null（整串不可信，不猜）
    private static string ReadJsonString(string json, ref int i)
    {
        // 调用前保证 json[i] == '"'
        i++;
        StringBuilder builder = new StringBuilder();
        while (i < json.Length)
        {
            char c = json[i++];
            if (c == '"') return builder.ToString();
            if (c < ' ') return null;
            if (c != '\\') { builder.Append(c); continue; }
            if (i >= json.Length) return null;
            char escape = json[i++];
            switch (escape)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    if (i + 4 > json.Length) return null;
                    int code = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int digit = HexDigit(json[i + k]);
                        if (digit < 0) return null;
                        code = code * 16 + digit;
                    }
                    i += 4;
                    // 代理对两段 \uXXXX 依次拼上即还原 emoji 等字符
                    builder.Append((char)code);
                    break;
                default: return null;
            }
        }
        return null;
    }

    private static int HexDigit(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    // 跳过一个非字符串 JSON 值（对象/数组/数字/true/false/null），
    // 嵌套结构里的字符串按字符串规则跳过，不会被里面的括号干扰
    private static bool SkipJsonValue(string json, ref int i)
    {
        SkipJsonWhitespace(json, ref i);
        if (i >= json.Length) return false;
        if (json[i] == '"') return ReadJsonString(json, ref i) != null;
        if (json[i] == '{' || json[i] == '[')
        {
            int depth = 0;
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '"')
                {
                    if (ReadJsonString(json, ref i) == null) return false;
                    continue;
                }
                i++;
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']')
                {
                    depth--;
                    if (depth == 0) return true;
                    if (depth < 0) return false;
                }
            }
            return false;
        }
        // 数字/true/false/null：读到分隔符为止
        int start = i;
        while (i < json.Length && json[i] != ',' && json[i] != '}'
            && json[i] != ']' && json[i] != ' ' && json[i] != '\t'
            && json[i] != '\r' && json[i] != '\n')
            i++;
        return i > start;
    }

    // tag 归一化：去掉单个 v/V 前缀（v1.2.0 -> 1.2.0），并校验
    // 版本号合法性；不合法返回 null（上层按检查失败处理）。
    // 注意 /releases/latest 本身不返回预发布版，但 tag 仍可能带
    // -beta 后缀，比较时按语义化版本规则处理（见 IsNewerVersion）。
    private static string NormalizeVersionTag(string tag)
    {
        if (tag == null) return null;
        string version = tag.Trim();
        if (version.Length >= 2
            && (version[0] == 'v' || version[0] == 'V')
            && Char.IsDigit(version[1]))
            version = version.Substring(1);
        int[] parts;
        string prerelease;
        return TryParseVersion(version, out parts, out prerelease)
            ? version : null;
    }

    // 解析版本号：1~4 段数字核心 + 可选 -预发布 + 可选 +构建号，
    // 核心段缺位按 0 算（2.0 与 2.0.0 等价）。长度设上限，
    // 避免超长 tag 撑爆弹窗标题与日志。
    private static bool TryParseVersion(string text,
        out int[] parts, out string prerelease)
    {
        parts = new int[4];
        prerelease = null;
        if (String.IsNullOrEmpty(text) || text.Length > 32) return false;
        string core = text;
        int plus = core.IndexOf('+');
        if (plus >= 0)
        {
            if (!IsVersionSuffix(core.Substring(plus + 1))) return false;
            core = core.Substring(0, plus);
        }
        int dash = core.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = core.Substring(dash + 1);
            if (!IsVersionSuffix(prerelease)) return false;
            core = core.Substring(0, dash);
        }
        string[] segments = core.Split('.');
        if (segments.Length < 1 || segments.Length > 4) return false;
        for (int i = 0; i < segments.Length; i++)
        {
            string segment = segments[i];
            if (segment.Length == 0 || segment.Length > 9) return false;
            foreach (char c in segment)
                if (!Char.IsDigit(c)) return false;
            if (!int.TryParse(segment, out parts[i])) return false;
        }
        return true;
    }

    // 预发布/构建号后缀：点分标识符，每段非空且只含字母数字与连字符
    private static bool IsVersionSuffix(string suffix)
    {
        if (String.IsNullOrEmpty(suffix)) return false;
        foreach (string identifier in suffix.Split('.'))
        {
            if (identifier.Length == 0) return false;
            foreach (char c in identifier)
                if (!Char.IsLetterOrDigit(c) && c != '-') return false;
        }
        return true;
    }

    // 版本号比较：latest 是否比 current 新。数字段按数值比
    // （1.10.0 > 1.1.0）；核心相同则正式版 > 预发布版
    // （1.1.0 > 1.1.0-beta），核心更高则预发布也算新版
    // （1.2.0-beta > 1.1.0）。任一版本号不合法返回 false，
    // 但检查更新流程会先校验 tag，不合法走失败提示而非「已是最新」。
    public static bool IsNewerVersion(string latest, string current)
    {
        string latestText = NormalizeVersionTag(latest);
        string currentText = NormalizeVersionTag(current);
        if (latestText == null || currentText == null) return false;
        int[] a, b;
        string prereleaseA, prereleaseB;
        TryParseVersion(latestText, out a, out prereleaseA);
        TryParseVersion(currentText, out b, out prereleaseB);
        for (int i = 0; i < 4; i++)
        {
            if (a[i] != b[i]) return a[i] > b[i];
        }
        if (prereleaseA == null && prereleaseB == null) return false;
        if (prereleaseA == null) return true;
        if (prereleaseB == null) return false;
        return ComparePrerelease(prereleaseA, prereleaseB) > 0;
    }

    // 预发布标识符比较（语义化版本规则）：数字段按数值比且小于
    // 字母段，前缀相同时段数少的更小（beta < beta.1 < beta.2
    // < rc.1 < 正式版）
    private static int ComparePrerelease(string a, string b)
    {
        string[] left = a.Split('.');
        string[] right = b.Split('.');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            if (left[i] == right[i]) continue;
            bool leftNumeric = IsAllDigits(left[i]);
            bool rightNumeric = IsAllDigits(right[i]);
            if (leftNumeric && rightNumeric)
            {
                // 去前导零后先比长度再比字典序，避免大数字溢出
                string x = left[i].TrimStart('0');
                string y = right[i].TrimStart('0');
                if (x.Length != y.Length)
                    return x.Length > y.Length ? 1 : -1;
                return String.CompareOrdinal(x, y);
            }
            if (leftNumeric) return -1;
            if (rightNumeric) return 1;
            return String.CompareOrdinal(left[i], right[i]);
        }
        return left.Length.CompareTo(right.Length);
    }

    private static bool IsAllDigits(string text)
    {
        foreach (char c in text)
            if (!Char.IsDigit(c)) return false;
        return text.Length > 0;
    }

    // ---------- 日志（本地文件，自动轮转，写入前脱敏） ----------
    // 每行格式：yyyy-MM-dd HH:mm:ss.fff [级别] [pid=进程号] 内容
    // 级别三档：Log=INFO（正常流程）/ LogWarn=WARN（被拒绝、超时、
    // 取消等需注意但未出错）/ LogError=ERROR（失败、异常）。
    // pid 区分托盘/管理员子进程/命令行进程的交错记录。
    // 进程 ID 缓存：日志每行都要拼 pid，避免每次
    // Process.GetCurrentProcess() 建对象（UI 线程也走日志）
    private static readonly int cachedProcessId =
        Process.GetCurrentProcess().Id;
    public static void Log(string message) { LogCore("INFO", message); }
    public static void LogWarn(string message) { LogCore("WARN", message); }
    public static void LogError(string message) { LogCore("ERROR", message); }

    private static void LogCore(string level, string message)
    {
        try
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                + " [" + level + "] [pid="
                + cachedProcessId + "] "
                + SanitizeLogMessage(message) + "\r\n";
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            lock (logLock)
            {
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    try
                    {
                        bool createdNew;
                        mutex = Program.CreateRestrictedMutex(
                            "DevicePilotLogMutex", false, out createdNew);
                        // UI 线程只等 100ms：日志不能冻住界面；
                        // 超时走无锁单次追加（见下），不丢行。
                        // 后台线程等 2 秒，尽量拿到锁做轮转。
                        int waitMs = uiThreadId != 0
                            && Thread.CurrentThread.ManagedThreadId
                                == uiThreadId ? 100 : 2000;
                        try { acquired = mutex.WaitOne(waitMs); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    catch { acquired = false; }
                    // Mutex 超时/无权创建（其它用户管理员进程先建等）时
                    // 不丢日志：无锁单次 Write 追加（FileShare.ReadWrite
                    // 不与其它写者冲突，整行一次写完不会与别行交错），
                    // 只是本轮不轮转，交给下一个拿到锁的写者。
                    if (!TryAppendLog(LogPath, bytes, acquired))
                    {
                        // 主位置写不进去（目录不可写等）：改写兜底位置，
                        // 本进程后续查看/清空都跟随到兜底，不静默丢日志
                        string fallback = FallbackLogPath;
                        try
                        {
                            Directory.CreateDirectory(
                                Path.GetDirectoryName(fallback));
                        }
                        catch { }
                        if (TryAppendLog(fallback, bytes, acquired))
                            logUseFallback = true;
                    }
                }
                finally
                {
                    if (acquired && mutex != null)
                        try { mutex.ReleaseMutex(); } catch { }
                    if (mutex != null) mutex.Dispose();
                }
            }
        }
        catch { }
    }

    // 追加一行（空文件先写 UTF-8 BOM，记事本等编辑器不乱码）；
    // 持跨进程锁时顺带检查轮转。返回是否写成功。
    private static bool TryAppendLog(string path, byte[] bytes, bool rotate)
    {
        // 共享冲突（旧版本进程正用 FileShare.Read 写同一文件等）
        // 是瞬时的：短重试几次再判定写不进去，避免误判目录不可写
        // 而把日志分流到兜底位置、与其它进程的记录分家
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                using (FileStream stream = new FileStream(path,
                    FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    if (stream.Length == 0)
                    {
                        // BOM 与首行合并成一次 Write：无锁兜底追加时
                        // 也不会与其它进程的首行交错出双 BOM/半行
                        byte[] bom = Encoding.UTF8.GetPreamble();
                        byte[] first = new byte[bom.Length + bytes.Length];
                        Array.Copy(bom, first, bom.Length);
                        Array.Copy(bytes, 0, first, bom.Length, bytes.Length);
                        stream.Write(first, 0, first.Length);
                    }
                    else stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                if (rotate) TryRotateLog(path);
                return true;
            }
            catch (IOException)
            {
                if (attempt < 7) Thread.Sleep(25);
            }
            catch { return false; }
        }
        return false;
    }

    // 轮转：文件超过 128KB 时只保留最近约 64KB。只读尾部 64KB
    // 进内存（旧实现 ReadAllBytes 读全文件，预存的超大日志会把
    // 内存和持锁时间一起拖爆），在原文件上截断重写并在开头留
    // 一行轮转标记，说明更早记录已丢弃、不是日志凭空少了一截。
    // 长期运行文件大小恒定有界（≤128KB+一行）。
    private static void TryRotateLog(string path)
    {
        try
        {
            using (FileStream stream = new FileStream(path, FileMode.Open,
                FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                long length = stream.Length;
                if (length <= LogMaxBytes) return;
                byte[] bom = Encoding.UTF8.GetPreamble();
                byte[] marker = Encoding.UTF8.GetBytes(
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                    + " [INFO] [pid=" + cachedProcessId
                    + "] 日志轮转：文件超过 128 KB，仅保留最近约 64 KB，"
                    + "更早记录已丢弃\r\n");
                int keep = (int)Math.Min(LogKeepBytes, length)
                    - bom.Length - marker.Length;
                if (keep < 0) keep = 0;
                byte[] tail = new byte[keep];
                stream.Seek(length - keep, SeekOrigin.Begin);
                int read = 0;
                while (read < keep)
                {
                    int n = stream.Read(tail, read, keep - read);
                    if (n <= 0) break;
                    read += n;
                }
                // 跳到第一个换行之后，避免保留半行/截断多字节字符。
                // 例外：尾部几乎全是超长单行、换行只在最末尾
                // （旧文件无尾换行，刚追加的最新记录与超长行连成
                // 一行）或根本无换行时，跳过去会把最新记录一起
                // 丢掉——改保留最后 1KB，最新记录在末尾不丢，
                // 前面的超长行残段由查看器截断显示
                int start = 0;
                while (start < read && tail[start] != (byte)'\n') start++;
                if (start < read && read - (start + 1) > 2) start++;
                else if (read > 1024) start = read - 1024;
                else start = 0;
                stream.Seek(0, SeekOrigin.Begin);
                stream.Write(bom, 0, bom.Length);
                stream.Write(marker, 0, marker.Length);
                stream.Write(tail, start, read - start);
                stream.SetLength(stream.Position);
                stream.Flush();
            }
        }
        catch { }
    }

    // 日志脱敏（写入与查看器复制共用）：设备实例 ID 的尾段
    // （含实例序列号）、GUID、用户目录名、UNC 服务器/共享名
    // 一律遮罩，只留厂商/类别段与 4 位哈希——同一设备每次哈希
    // 相同，排查时仍能对上是哪台，分享日志不泄露硬件指纹与
    // Windows 用户名。旧版本已写入的完整 ID 靠复制时再脱敏兜住。
    public static string ScrubLogText(string text)
    {
        if (String.IsNullOrEmpty(text)) return "";
        string s = text;
        // C:\Users\<用户名>\ 与 \Users\<用户名>\（异常消息里的路径）。
        // 用户名可含空格（如 "Zhang San"）：匹配到下一个反斜杠
        // 或行尾/引号为止，空格不再截断脱敏留下后半截真名；
        // 结尾空格不吞（路径后跟空格+其它文字时只遮用户名段，
        // 靠非贪婪+尾部空白回溯：匹配段不以空格结尾）。
        s = Regex.Replace(s,
            @"(?i)([A-Z]:\\Users\\)[^\\""'\r\n]*[^\\""'\s\r\n]",
            "$1***");
        s = Regex.Replace(s,
            @"(?i)(\\Users\\)[^\\""'\r\n]*[^\\""'\s\r\n]",
            "$1***");
        // /home/<用户名>/（非 Windows 环境的路径，同样含空格）
        s = Regex.Replace(s, @"(?i)(/home/)[^/""'\r\n]*[^/""'\s\r\n]",
            "$1***");
        // UNC 路径 \\服务器\共享\…
        s = Regex.Replace(s, @"\\\\[^\\/\s]+\\[^\\/\s]+", @"\\***\***");
        // 设备实例 ID：总线\厂商段\实例段，如
        // HID\VEN_06CB&COL02\5&XXXXXXXX&0&0001（通用示例）只遮罩实例段。
        // 总线在已知名单内才认，避免误伤普通目录路径
        // （如 D:\BACKUP\DATA\file 不动）
        // 总线段大小写不敏感（hid\ven_... 小写形态同样遮罩），
        // 是否设备 ID 靠已知总线名单判定（名单比较忽略大小写），
        // 不再靠厂商段含 &/_ 猜——普通目录路径不误伤。
        s = Regex.Replace(s,
            @"\b([A-Za-z][A-Za-z0-9]{1,15})\\([^\\\s]+)\\([^\\\s，。；：、）)\]""']+)",
            delegate(Match m)
            {
                string bus = m.Groups[1].Value;
                string vendor = m.Groups[2].Value;
                string instance = m.Groups[3].Value;
                bool looksDevice =
                    (" HID USB PCI ACPI SWD BTHENUM BTHLE ROOT DISPLAY "
                        + "MONITOR MEDIA NET SYSTEM SCSI STORAGE HDAUDIO "
                        + "INTELAUDIO UMB WPD PRINTENUM UEFI MF ")
                        .IndexOf(" " + bus.ToUpperInvariant() + " ") >= 0;
                if (!looksDevice) return m.Value;
                string head = instance.Length > 2
                    ? instance.Substring(0, 2) : instance;
                return bus + "\\" + vendor + "\\" + head + "***#"
                    + LogHash4(m.Value);
            });
        // GUID（含音频端点 ID 里的 {xxxxxxxx-…}）
        s = Regex.Replace(s,
            @"\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}"
            + @"-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?",
            delegate(Match m) { return "{***#" + LogHash4(m.Value) + "}"; });
        return s;
    }

    // 脱敏哈希：FNV-1a 取低 16 位，同一原值恒定同哈希供对照
    private static string LogHash4(string value)
    {
        uint hash = 2166136261u;
        foreach (char c in value.ToUpperInvariant())
            hash = (hash ^ c) * 16777619u;
        return (hash & 0xFFFF).ToString("X4");
    }

    // 单条消息整理：脱敏、换行/控制字符压成空格（一行一条记录，
    // 异常消息里的换行不能伪造出假的日志行）、超长截断并注明
    // 原长（超长单行会把轮转保留区整段占满、挤掉有用记录）。
    private static string SanitizeLogMessage(string message)
    {
        if (String.IsNullOrEmpty(message)
            || message.Trim().Length == 0) return "(空消息)";
        int originalLength = message.Length;
        // 先粗截再脱敏，避免拿超大字符串跑正则
        string s = message.Length > 8000
            ? message.Substring(0, 8000) : message;
        s = ScrubLogText(s);
        StringBuilder clean = new StringBuilder(s.Length);
        bool lastSpace = true; // 顺带去掉首部空白
        foreach (char c in s)
        {
            if (Char.IsControl(c) || c == '\uFFFD')
            {
                if (!lastSpace) { clean.Append(' '); lastSpace = true; }
                continue;
            }
            clean.Append(c);
            lastSpace = c == ' ';
        }
        string result = clean.ToString().Trim();
        if (result.Length > LogMessageMaxChars)
            result = result.Substring(0, LogMessageMaxChars)
                + "…（已截断，原长 " + originalLength + " 字符）";
        else if (originalLength > 8000)
            result += "…（已截断，原长 " + originalLength + " 字符）";
        return result.Length == 0 ? "(空消息)" : result;
    }

    // ---------- 设备扫描与识别 ----------
    // 扫描全部 PnP 设备并按 DeviceClassifier.TouchpadScore 打分，只认
    // 触控板，绝不把键盘、鼠标等其他设备当成候选。不再只查 HID 前缀：
    // PS/2 触控板是 ACPI\...、蓝牙触控板是 BTHENUM\...，旧查询会把
    // 它们挡在门外（清单里能看见、主开关却识别不到）。全量扫描与
    // ScanAllDevices 同量级，评分白名单保证不会多认。
    public static List<DeviceCandidate> ScanDevices()
    {
        List<DeviceCandidate> result = new List<DeviceCandidate>();
        string query = "SELECT DeviceID, Name, PNPClass, ConfigManagerErrorCode "
            + "FROM Win32_PnPEntity";
        int rowCount = 0;
        using (ManagementObjectSearcher searcher = NewWmiSearcher(query, 20))
        using (ManagementObjectCollection results = searcher.Get())
        {
            foreach (ManagementObject device in results)
            using (device)
            {
                if (++rowCount > MaxScanRows)
                    throw new InvalidOperationException(
                        "设备扫描返回行数异常（超过 " + MaxScanRows + "），已放弃本次扫描");
                string id, name, pnpClass;
                int code;
                try
                {
                    // 单行读取失败（热插拔/驱动重载中）跳过该行，
                    // 不拖垮整次识别；目标行被跳过时按未识别拒绝
                    id = Convert.ToString(device["DeviceID"]);
                    name = TruncateDeviceName(CleanDeviceName(
                        Convert.ToString(device["Name"])));
                    pnpClass = Convert.ToString(device["PNPClass"]);
                    code = SafeProblemCode(
                        device["ConfigManagerErrorCode"]);
                }
                catch { continue; }
                if (!IsUsableDeviceId(id)) continue;
                int score = DeviceClassifier.TouchpadScore(id, name,
                    pnpClass);
                if (score == 0) continue;
                // ProblemCode 读不到记 -1，绝不能把状态不明冒充
                // 「已开启」；45=未连接的残留实例不作候选，
                // 免得与新实例同分并列、永远拒绝识别。
                if (code == 45) continue;
                DeviceCandidate candidate = new DeviceCandidate();
                candidate.Id = id;
                // 空名称用占位名，绝不拿设备 ID 当显示名（会进
                // 界面/气泡/历史，违反不记 ID 的隐私口径）
                candidate.Name = string.IsNullOrEmpty(name)
                    ? I18n.T("未命名设备") : name;
                // 候选已过评分白名单，类别固定触控板、非受保护；
                // 显式填上，--scan 输出与其它设备清单口径一致
                candidate.Category = "触控板";
                candidate.Protected = false;
                candidate.Code = code;
                candidate.Score = score;
                result.Add(candidate);
            }
        }
        result.Sort(delegate(DeviceCandidate a, DeviceCandidate b)
        {
            int byScore = b.Score.CompareTo(a.Score);
            return byScore != 0 ? byScore
                : String.Compare(a.Id, b.Id,
                    StringComparison.OrdinalIgnoreCase);
        });
        return result;
    }

    // 解析目标设备：决策走 DeviceClassifier.PickTouchpad（纯函数），
    // 这里只做日志/配置/快捷键迁移等副作用。手动指定的设备不可见时
    // 保留原选择绝不改选；自动记住的 ID 失效才改选唯一最高分；
    // 多个并列最高分拒绝猜，绝不随机选其他设备。
    public static DeviceCandidate ResolveDevice(out string error)
    {
        return ResolveDevice(out error, null);
    }

    // previousIdForHotkey：手动重扫先清 DeviceId 再识别时显式
    // 传入原目标 ID，识别换目标后快捷键绑定据此迁移（清掉后
    // Resolve 内部已无从知道原绑定挂在哪台设备上）
    private static DeviceCandidate ResolveDevice(out string error,
        string previousIdForHotkey)
    {
        lock (resolveLock)
        {
            int startGeneration = CachedDeviceGenerationSnapshot();
            DeviceCandidate device = ResolveDeviceCore(
                out error, previousIdForHotkey);
            // 缓存写入与识别同临界区，且校验清缓存代次：扫描
            // 期间缓存被失效（换目标/导入/唤醒）时，迟到结果
            // 只返回给本次调用方，不回填已被清掉的旧目标缓存
            lock (cachedDeviceLock)
            {
                if (cachedDeviceGeneration == startGeneration)
                    cachedDevice = device;
            }
            return device;
        }
    }

    // 失效触控板缓存：代次递增+置空，短锁无 IO。旧口径取
    // resolveLock，UI 线程（导入/换目标/唤醒）会同步等在途
    // 全量扫描结束才返回，界面冻结数秒；代次守卫保证迟到
    // 识别结果不把已清掉的缓存写回来（见 ResolveDevice）
    private static void ClearCachedDevice()
    {
        lock (cachedDeviceLock)
        {
            cachedDeviceGeneration++;
            cachedDevice = null;
        }
    }

    // 重扫失败回滚恢复原缓存：仅当期间缓存未被失效（代次
    // 未变）才恢复，失效过说明目标已变，不复活旧目标缓存
    private static void RestoreCachedDevice(
        DeviceCandidate previous, int generation)
    {
        lock (cachedDeviceLock)
        {
            if (cachedDeviceGeneration == generation)
                cachedDevice = previous;
        }
    }

    private static DeviceCandidate ResolveDeviceCore(out string error,
        string previousIdForHotkey)
    {
        error = null;
        List<DeviceCandidate> candidates = ScanDevices();
        // 周期扫描每分钟都会走到这里：结果没变就不重复写日志，
        // 避免空闲时日志被同一行刷满、把有用记录轮转掉
        string resolveLogKey = candidates.Count + "|"
            + (candidates.Count > 0
                ? candidates[0].Id + "|" + candidates[0].Score : "");
        if (resolveLogKey != lastResolveLogKey)
        {
            lastResolveLogKey = resolveLogKey;
            Log("设备扫描：候选 " + candidates.Count + " 个"
                + (candidates.Count > 0 ? "，最高分 " + candidates[0].Id + "（" + candidates[0].Score + "）" : ""));
        }
        DeviceCandidate chosen;
        int pick = DeviceClassifier.PickTouchpad(candidates,
            Config.DeviceId, Config.DeviceIdManual, out chosen);
        if (pick == DeviceClassifier.PickUseConfigured)
        {
            EnsureLegacyTouchpadHotkey(chosen.Id);
            return chosen;
        }
        if (pick == DeviceClassifier.PickMigrateToTop)
        {
            // 自动记住的 ID 已失效（换驱动/重装后 ID 变化）：改选唯一
            // 最高分候选并写日志，避免永久识别不到
            string oldId = Config.DeviceId;
            LogWarn("配置中的设备 ID 当前不可见，自动改选唯一最高分候选："
                + oldId + " -> " + chosen.Id + "（" + chosen.Score + "）");
            Config.DeviceId = chosen.Id;
            Config.DeviceIdManual = false;
            // 旧 ID 的快捷键绑定随之迁移到新 ID（新 ID 已有绑定则不覆盖），
            // 否则改选后原快捷键会指向已消失的设备而失效
            if (Config.MoveDeviceHotkey(oldId, chosen.Id))
            {
                Log("触控板快捷键绑定已随设备 ID 迁移到新设备");
                // 周期扫描在后台线程迁移绑定时，注册表里还指向旧
                // 设备：投递回 UI 线程重注册，否则快捷键按下去
                // 操作的是已消失的旧 ID，直到重启/改设置才恢复
                MarkDeviceHotkeysChanged();
            }
            SaveConfigOrBalloon();
            EnsureLegacyTouchpadHotkey(chosen.Id);
            return chosen;
        }
        if (pick == DeviceClassifier.PickUseTop)
        {
            // 记住识别结果，下次优先用它；标为自动识别，ID 变化时
            // 上面的迁移逻辑会自动重新识别
            if (Config.DeviceId != chosen.Id || Config.DeviceIdManual)
            {
                // 旧目标（非空）的绑定随之迁移：手动重置识别后
                // 换了设备时，原组合键应继续控制新目标触控板。
                // 手动重扫已先清 DeviceId，靠显式传入的原 ID 迁移
                string previousId = String.IsNullOrEmpty(
                    previousIdForHotkey)
                    ? Config.DeviceId : previousIdForHotkey;
                Config.DeviceId = chosen.Id;
                Config.DeviceIdManual = false;
                if (Config.MoveDeviceHotkey(previousId, chosen.Id))
                {
                    Log("触控板快捷键绑定已随目标切换迁移到新设备");
                    MarkDeviceHotkeysChanged();
                }
                SaveConfigOrBalloon();
            }
            EnsureLegacyTouchpadHotkey(chosen.Id);
            return chosen;
        }
        if (pick == DeviceClassifier.PickManualMissing)
        {
            // 手动指定不可见（外接触控板拔掉/驱动重装换 ID）：保留原
            // 选择与快捷键绑定，不自动改选到内置触控板冒充用户意图
            LogWarn("手动指定的触控板当前不可见，保留原选择不改选："
                + Config.DeviceId);
            error = I18n.T("手动指定的触控板当前不可见，已保留原选择，未自动改选。请重新连接该设备，或在设置里重新选择目标触控板。");
            return null;
        }
        if (pick == DeviceClassifier.PickTieRefuse)
        {
            LogWarn("多个候选并列最高分，拒绝识别："
                + candidates[0].Id + "（" + candidates[0].Score + "）");
            error = I18n.T("检测到多个可能的触控板设备，无法确定目标，已取消操作。请在设置里手动选择目标设备。");
            return null;
        }
        error = I18n.T("找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。");
        return null;
    }

    // 旧版单快捷键迁移为目标触控板的设备绑定。只在真正写入或
    // 该设备已有绑定时置迁移标记：与其它已启用绑定同组合、或
    // 绑定已达上限时不写重复/死绑定、不置标记（用户改掉冲突或
    // 清空一个后下次识别自动重试），警告只发一次防周期扫描刷屏。
    private static bool legacyHotkeyMigrationWarned;
    private static void EnsureLegacyTouchpadHotkey(string deviceId)
    {
        if (Config.TouchpadHotkeyMigrated || String.IsNullOrEmpty(deviceId)) return;
        string existing;
        if (Config.TryGetDeviceHotkey(deviceId, out existing))
        {
            // 已有设备绑定优先于旧版组合，迁移视为完成
            Config.TouchpadHotkeyMigrated = true;
            SaveConfigOrBalloon();
            return;
        }
        // 旧版修饰键/主键非法（如 0 修饰）时回退默认 Ctrl+Alt+T，
        // 不写出重读时会被校验丢弃、迁移标记却已置位的死绑定
        int modifiers = Config.HotkeyModifiers >= 1
            && Config.HotkeyModifiers <= 15 ? Config.HotkeyModifiers : 3;
        int key = AppConfig.IsValidHotkeyKey(Config.HotkeyKey)
            ? Config.HotkeyKey : 0x54;
        if (FindEnabledHotkeyConflict(deviceId, modifiers, key) != null)
        {
            if (!legacyHotkeyMigrationWarned)
            {
                legacyHotkeyMigrationWarned = true;
                LogWarn("旧版触控板快捷键 " + FormatHotkey(modifiers, key)
                    + " 与其它已启用绑定冲突，未迁移；请在设置里为触控板另设组合键");
                ShowBalloon(5000,
                    I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),
                    ToolTipIcon.Warning);
            }
            return;
        }
        if (!Config.TryAddDeviceHotkey(deviceId,
                modifiers + "," + key + ",1,1"))
        {
            if (!legacyHotkeyMigrationWarned)
            {
                legacyHotkeyMigrationWarned = true;
                LogWarn("旧版触控板快捷键未迁移：绑定已达上限或设备 ID 不合法");
            }
            return;
        }
        Config.TouchpadHotkeyMigrated = true;
        SaveConfigOrBalloon();
        MarkDeviceHotkeysChanged();
    }

    // 后台路径（周期扫描/识别）改了绑定后通知 UI 线程重注册并
    // 刷新设置页一览；独立设置/CLI 无托盘句柄时 UiPost 自动回退，
    // 无处投递则静默（托盘启动时会按配置注册）
    private static void MarkDeviceHotkeysChanged()
    {
        UiPost(delegate
        {
            RefreshDeviceHotkeys();
            SettingsForm.RefreshIfOpen();
        });
    }

    // WQL 字符串字面量转义：反斜杠与单引号都必须转义，
    // 设备 ID 含单引号时不能截断 WHERE 条件（各 WMI 查询共用，
    // 避免再出现某处只转义反斜杠的漏转义）
    private static string EscapeWqlString(string value)
    {
        return value.Replace(@"\", @"\\").Replace("'", "\\'");
    }

    // 读取指定设备的实际 ProblemCode：0=启用 22=禁用 -1=读不到
    public static int GetDeviceCode(string deviceId)
    {
        if (String.IsNullOrEmpty(deviceId)) return -1;
        try
        {
            string query = "SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID='"
                + EscapeWqlString(deviceId) + "'";
            // 状态查询超时 5 秒：轮询验证/周期刷新都走这里，
            // WMI 卡死时不能把验证循环与托盘查询锁一起拖死；
            // 超时按读不到（-1）处理，绝不冒充明确状态
            using (ManagementObjectSearcher searcher = NewWmiSearcher(query, 5))
            using (ManagementObjectCollection results = searcher.Get())
            {
                int found = -2; // -2=尚未匹配到实例
                int rowCount = 0;
                foreach (ManagementObject device in results)
                using (device)
                {
                    // 同 ID 匹配行异常多同样视为状态说不清
                    if (++rowCount > 64) return -1;
                    int code;
                    try { code = SafeProblemCode(
                        device["ConfigManagerErrorCode"]); }
                    catch { return -1; }
                    if (found == -2) found = code;
                    // 同 ID 多实例状态不一致：身份/状态说不清记未知，
                    // 操作入口据此拒绝，绝不拿第一行冒充整台状态
                    else if (found != code) return -1;
                }
                return found == -2 ? -1 : found;
            }
        }
        catch { }
        return -1;
    }

    // 状态文案统一走 DeviceClassifier.ProblemCodeKey：0/22 是明确
    // 状态，10/28/45 等异常码给出具体释义而非笼统「未知」；
    // 操作口径不变——非 0/22 一律取消操作，只解释不盲动。
    public static string StateText(int code)
    {
        string key = DeviceClassifier.ProblemCodeKey(code);
        return key.IndexOf("{0}", StringComparison.Ordinal) >= 0
            ? String.Format(key, code) : key;
    }

    // 界面显示用状态文案（跟随界面语言）；日志/CLI 仍用上面的中文版
    public static string UiStateText(int code)
    {
        string key = DeviceClassifier.ProblemCodeKey(code);
        return key.IndexOf("{0}", StringComparison.Ordinal) >= 0
            ? String.Format(I18n.T(key), code) : I18n.T(key);
    }

    // ---------- 设备操作（管理员子进程内执行） ----------
    // enabled: true=开启 false=关闭 null=切换。expectedId 非空时
    // 只操作该 ID 且复查其确为触控板候选（UAC 通道父进程已验证
    // 目标，子进程不重新识别改选到另一台）；为空时按配置识别
    // （计划任务通道无参数下发渠道，靠配置目标+手动指定保留
    // 规则防改选）。返回 0 成功，1 失败，2 设备未识别，3 权限
    // 被拒绝。成功以操作后重新读取的实际状态为准，不只看 API
    // 返回值；不无限重试、不无限等待。
    private static int DoSetState(bool? enabled, string expectedId)
    {
        if (!IsAdmin())
        {
            LogWarn("设备操作被拒绝：当前进程无管理员权限");
            ConsoleWrite("权限不足：设备操作需要管理员权限，操作已取消，触控板状态未改变。");
            return 3;
        }
        DeviceCandidate device = null;
        if (!String.IsNullOrEmpty(expectedId))
        {
            bool ambiguous = false;
            foreach (DeviceCandidate candidate in ScanDevices())
            {
                if (!String.Equals(candidate.Id, expectedId,
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (device != null && device.Code != candidate.Code)
                    ambiguous = true;
                if (device == null) device = candidate;
            }
            if (device == null || ambiguous)
            {
                LogError("设备操作拒绝：指定目标不是可识别的触控板"
                    + (ambiguous ? "（同 ID 多实例状态不一致）" : "")
                    + "：" + expectedId);
                ConsoleWrite("找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。"
                    + "\r\n建议：运行 --scan 查看候选设备，或在设置里手动选择。");
                return 2;
            }
        }
        else
        {
            string error;
            device = ResolveDevice(out error);
            if (device == null)
            {
                LogError("设备识别失败：" + error);
                ConsoleWrite(error + "\r\n建议：运行 --scan 查看候选设备，或在设置里手动选择。");
                return 2;
            }
        }
        int before = GetDeviceCode(device.Id);
        bool targetEnabled = enabled.HasValue ? enabled.Value : before == 22;
        int expected = targetEnabled ? 0 : 22;
        string action = targetEnabled ? "开启" : "关闭";
        Log("操作开始：" + action + "触控板 " + device.Id + "，操作前状态=" + StateText(before));
        if (before == expected)
        {
            Log("操作跳过：触控板已经是" + StateText(before));
            ConsoleWrite("触控板已经" + StateText(before) + "，无需操作。");
            return 0;
        }
        if (before != 0 && before != 22)
        {
            string message = "触控板状态异常（ProblemCode=" + before + "），已取消操作。"
                + "建议：检查设备管理器中的设备状态和驱动。";
            LogWarn(message);
            ConsoleWrite(message);
            return 1;
        }

        string method = targetEnabled ? "Enable" : "Disable";
        uint returnValue = UInt32.MaxValue;
        Exception invokeError = null;
        int matchCount = 0;
        Thread worker = new Thread(delegate()
        {
            List<ManagementObject> matches =
                new List<ManagementObject>();
            try
            {
                string query = "SELECT * FROM Win32_PnPEntity WHERE DeviceID='"
                    + EscapeWqlString(device.Id) + "'";
                using (ManagementObjectSearcher searcher = NewWmiSearcher(query, 10))
                using (ManagementObjectCollection results = searcher.Get())
                    foreach (ManagementObject target in results)
                    {
                        matches.Add(target);
                        if (matches.Count > 64) break;
                    }
                matchCount = matches.Count;
                // 只调用唯一匹配实例：多实例同 ID 逐个启停会误伤
                // 非目标设备，整批拒绝交设备管理器处理
                if (matches.Count == 1)
                    returnValue = InvokePnpMethod(matches[0], method);
            }
            catch (Exception ex) { invokeError = ex; }
            finally
            {
                foreach (ManagementObject target in matches)
                    try { target.Dispose(); } catch { }
            }
        });
        worker.IsBackground = true;
        if (!TryStartThread(worker, "触控板启停")) return 1;
        if (!worker.Join(OperationTimeoutMs))
        {
            // WMI 设备操作无法中途取消：超时后先继续等它真正结束，
            // 避免操作悬空、稍后延迟生效导致状态难以判断。
            // 若总等待仍超时则返回报错；本进程是短命管理员子进程，
            // 进程退出即终止后台线程，不会无限悬空。
            string waiting = "触控板" + action + "超过 " + (OperationTimeoutMs / 1000)
                + " 秒仍在处理中，继续等待确认结果，请勿重复操作。";
            LogWarn(waiting);
            ConsoleWrite(waiting);
            if (!worker.Join(50000))
            {
                int now = GetDeviceCode(device.Id);
                string message = "触控板" + action + "长时间无响应，操作可能仍在后台处理。"
                    + "当前实际状态：" + StateText(now)
                    + "。建议：先查看日志和设备管理器状态，确认后再重试。";
                LogError(message);
                ConsoleWrite(message);
                return 1;
            }
            Log("超时等待后操作已结束，继续验证实际状态");
        }
        int after = GetDeviceCode(device.Id);
        // 状态变化可能滞后于 API 返回：有界轮询确认（约 5 秒），
        // 不因单次早读把已生效操作误报失败
        for (int i = 0; i < 10 && after != expected
                && invokeError == null && returnValue == 0
                && matchCount == 1; i++)
        {
            Thread.Sleep(500);
            after = GetDeviceCode(device.Id);
        }
        if (matchCount != 1 || invokeError != null
            || returnValue != 0 || after != expected)
        {
            string reason = invokeError != null ? invokeError.Message
                : matchCount != 1 ? "匹配到 " + matchCount
                    + " 个同 ID 设备实例，已拒绝操作"
                : (returnValue != 0 ? "Windows 拒绝了设备管理操作（ReturnValue=" + returnValue + "）"
                                    : "系统未确认状态变化");
            string message = "触控板" + action + "失败。原因：" + reason
                + "。当前实际状态：" + StateText(after)
                + "。建议：检查管理员权限和设备驱动后重新尝试"
                + (targetEnabled ? "，或在设备管理器中手动启用该设备。" : "。");
            LogError(message);
            ConsoleWrite(message);
            return 1;
        }
        Log("操作成功：" + action + "触控板，状态=" + StateText(before)
            + " -> " + StateText(after) + "，ReturnValue=" + returnValue);
        ConsoleWrite("触控板" + StateText(after) + "。");
        return 0;
    }

    // ---------- 权限申请 ----------
    // 普通权限进程请求一次触控板操作：先在本进程定位并预检目标
    // （未识别/状态未知/已达目标直接定结果，不弹 UAC、不触发
    // 计划任务），再按配置走计划任务（安装时已授权，运行前校验
    // 任务定义未被篡改）或弹 UAC（严格模式，子进程绑定已验证
    // 的目标 ID）。用户拒绝 UAC 时取消操作，不反复弹窗。
    // 返回 0 成功（计划任务通道为已下发，调用方轮询实际状态
    // 定最终成败），1 失败/状态异常，2 设备未识别，3 权限被拒绝。
    public static int RequestSetState(bool? enabled, bool fromTray)
    {
        return RequestSetState(enabled, fromTray, null);
    }

    // expectedId 非空时只操作该触控板（调用方已定位的目标，
    // 本进程复查其确为触控板候选，不重新识别改选）；为空时按
    // 配置识别。计划任务子进程无参数渠道、按配置识别，靠手动
    // 指定保留规则与操作期间禁止改目标（设置页守卫）防漂移。
    public static int RequestSetState(bool? enabled, bool fromTray,
        string expectedId)
    {
        DeviceCandidate device = null;
        if (!String.IsNullOrEmpty(expectedId))
        {
            foreach (DeviceCandidate candidate in ScanDevices())
                if (String.Equals(candidate.Id, expectedId,
                        StringComparison.OrdinalIgnoreCase))
                { device = candidate; break; }
            if (device == null)
            {
                LogWarn("触控板操作拒绝：指定目标不是可识别的触控板："
                    + expectedId);
                if (!fromTray)
                    ConsoleWrite("找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。");
                return 2;
            }
        }
        else
        {
            string error;
            device = ResolveDevice(out error);
            if (device == null)
            {
                LogWarn("触控板操作拒绝：未识别到目标设备");
                if (!fromTray) ConsoleWrite(error);
                return 2;
            }
        }
        int before = GetDeviceCode(device.Id);
        if (before != 0 && before != 22)
        {
            // 状态未知不盲目切换、也不下发：子进程同样会拒绝，
            // 在此定结果避免无谓 UAC/计划任务与长时间轮询
            LogWarn("触控板操作取消：状态异常 ProblemCode=" + before);
            if (!fromTray)
                ConsoleWrite("触控板状态异常（ProblemCode=" + before
                    + "），已取消操作。建议：检查设备管理器中的设备状态和驱动。");
            return 1;
        }
        bool targetEnabled = enabled.HasValue ? enabled.Value
            : before == 22;
        if (before == (targetEnabled ? 0 : 22))
        {
            Log("触控板操作跳过：已经是" + StateText(before)
                + "，未申请权限");
            return 0;
        }
        if (IsAdmin()) return DoSetState(targetEnabled, device.Id);

        if (Config.PermissionMode == "uac")
        {
            string arg = (targetEnabled ? "--do-enable " : "--do-disable ")
                + QuoteCommandLineArgument(device.Id);
            int code = RelaunchElevated(arg);
            if (code == 3)
                LogWarn("UAC 权限申请结果：用户拒绝或申请失败");
            else
                Log("UAC 权限申请结果：子进程退出码 " + code);
            return code;
        }

        // 计划任务模式：任务在安装时经用户同意以最高权限注册。
        // 运行前逐项校验定义（动作路径/参数/工作目录/触发器/
        // 权限/电池与重试策略），被篡改或不存在一律不运行、不
        // 自动重注册（改启动配置须用户重新安装确认），按权限
        // 被拒绝返回，调用方清排队不连环弹 UAC。
        string task = targetEnabled ? TaskEnable : TaskDisable;
        string taskArg = targetEnabled ? "--do-enable" : "--do-disable";
        if (!ValidateTaskDefinition(task, taskArg))
        {
            string message = "权限不足：计划任务 " + task
                + " 不存在或定义与预期不一致，操作已取消，"
                + "触控板状态未改变。建议：重新运行 Install-Exe.cmd 安装，"
                + "或在设置里切换为“每次操作都确认（UAC）”的权限模式。";
            LogWarn(message);
            if (!fromTray) ConsoleWrite(message);
            return 3;
        }
        int exitCode = RunHidden("schtasks.exe", "/Run /TN \"" + task + "\"");
        if (exitCode != 0)
        {
            string message = "权限不足：计划任务 " + task + " 不存在或启动失败，操作已取消，"
                + "触控板状态未改变。建议：重新运行 Install-Exe.cmd 安装，"
                + "或在设置里切换为“每次操作都确认（UAC）”的权限模式。";
            LogWarn(message);
            if (!fromTray) ConsoleWrite(message);
            return 3;
        }
        // 计划任务异步执行：启动成功也要留痕，否则日志里只有
        // 子进程的操作记录，看不出权限通道走的是计划任务
        Log("计划任务已启动：" + task + "（等待管理员子进程执行）");
        return 0;
    }

    private static bool IsAdmin()
    {
        // WindowsIdentity 持有令牌句柄必须释放：本方法在每次
        // 操作/自动化检测时都调用，不释放会随长时间运行累积
        // 句柄。身份读取异常（策略/令牌损坏）按非管理员处理：
        // 内部入口据此拒绝、普通入口走 UAC，失败关闭不误放行。
        try
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                if (identity == null) return false;
                WindowsPrincipal principal =
                    new WindowsPrincipal(identity);
                return principal.IsInRole(
                    WindowsBuiltInRole.Administrator);
            }
        }
        catch { return false; }
    }

    // 等待子进程退出，超时则强制结束，避免子进程卡死时本进程无限等待
    // （操作锁也随之无限占用）。返回 true 表示已正常退出。
    private static bool WaitProcessExit(Process process, int timeoutMs,
        string description)
    {
        try
        {
            if (process.WaitForExit(timeoutMs)) return true;
        }
        catch (Exception ex)
        {
            LogError(description + "等待退出异常：" + ex.Message);
            return false;
        }
        int pid = -1;
        try { pid = process.Id; } catch { }
        LogWarn(description + "超时（" + (timeoutMs / 1000)
            + " 秒），强制结束子进程 PID=" + pid);
        bool killFailed = false;
        try { process.Kill(); }
        catch (Exception ex)
        {
            // 普通权限父进程杀不掉已提权子进程是预期情形：此时
            // 不能立即返回释放操作锁，否则子进程仍在操作设备、
            // 下一操作并发下发且历史已记失败。有界多等其自然
            // 退出（子进程自身操作等待有上限），仍不退才返回。
            killFailed = true;
            LogError("强制结束子进程失败（可能为已提权子进程），"
                + "有界等待其自然退出：" + ex.Message);
        }
        try { process.WaitForExit(killFailed ? 60000 : 5000); }
        catch { }
        return false;
    }

    // 以管理员权限重新运行自己并等待；UAC 被拒绝返回 3，不反复弹窗。
    // 单设备管理员子进程自身最长约 60 秒（WMI 操作等待上限），
    // 默认给 120 秒；批量恢复按设备数缩放传入更长上限（见
    // BatchRestoreTimeoutMs）。超时杀子进程并返回 1，不无限挂起。
    private static int RelaunchElevated(string arguments)
    {
        return RelaunchElevated(arguments, 120000);
    }

    private static int RelaunchElevated(string arguments, int timeoutMs)
    {
        try
        {
            ProcessStartInfo info = new ProcessStartInfo(ExePath, arguments);
            info.Verb = "runas";
            info.UseShellExecute = true;
            using (Process process = Process.Start(info))
            {
                if (process == null)
                {
                    LogError("UAC 申请失败：无子进程对象");
                    return 3;
                }
                if (!WaitProcessExit(process, timeoutMs, "管理员子进程"))
                    return 1;
                return process.ExitCode;
            }
        }
        catch (Exception ex)
        {
            LogError("UAC 申请失败：" + ex.Message);
            return 3;
        }
    }

    private static int RunHidden(string fileName, string arguments)
    {
        // schtasks 在管理员子进程里运行：用 System32 全路径，
        // 不让 PATH/exe 同目录的同名程序被借道执行
        if (String.Equals(fileName, "schtasks.exe",
                StringComparison.OrdinalIgnoreCase))
        {
            string systemDir = Environment.GetFolderPath(
                Environment.SpecialFolder.System);
            if (!String.IsNullOrEmpty(systemDir))
                fileName = Path.Combine(systemDir, "schtasks.exe");
        }
        try
        {
            ProcessStartInfo info = new ProcessStartInfo(fileName, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process process = Process.Start(info))
            {
                if (process == null)
                {
                    LogError("启动子进程失败（无进程对象）：" + fileName);
                    return 1;
                }
                // schtasks 正常 1 秒内返回；30 秒未退视为卡死，
                // 杀掉并报失败。启动本身被策略禁止/schtasks 缺失
                // 时同样返回 1，调用方按失败处理，不抛异常崩托盘
                if (!WaitProcessExit(process, 30000, fileName))
                    return 1;
                return process.ExitCode;
            }
        }
        catch (Exception ex)
        {
            LogError("启动子进程失败：" + fileName + "：" + ex.Message);
            return 1;
        }
    }

    // ---------- 命令行 ----------
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll")]
    private static extern bool AllocConsole();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int stdHandle);

    private static bool consoleAttached;
    // stdout 是否已有有效句柄（重定向到文件/管道，或已有控制台）：
    // 有则直写，绝不 Attach/Alloc 抢走重定向输出（脚本捕获
    // CLI 输出靠它）。句柄无效（双击 winexe 无控制台）才挂载。
    private static bool HasUsableStdout()
    {
        try
        {
            IntPtr handle = GetStdHandle(-11); // STD_OUTPUT_HANDLE
            if (handle == IntPtr.Zero
                || handle == new IntPtr(-1)) return false;
            // 句柄存在即直写（控制台/文件/管道都一样），
            // 写失败再由调用方放弃，不抢重定向
            return true;
        }
        catch { return false; }
    }
    public static void ConsoleWrite(string text)
    {
        // winexe 无自带控制台：stdout 已重定向/已有句柄时直写；
        // 无句柄才挂到父进程控制台，挂不上就新建一个。
        // 挂载失败（例如非 Windows 环境下 kernel32 不存在）不能吞掉输出，
        // 仍尝试直接写标准输出，写不出去再放弃
        if (!consoleAttached)
        {
            consoleAttached = true;
            if (!HasUsableStdout())
            {
                try { if (!AttachConsole(-1)) AllocConsole(); }
                catch { }
            }
        }
        try { Console.WriteLine(text); }
        catch { }
    }

    // 参数用法错误：中文说明 + 帮助提示，退出码 2（与设备未识别同类，
    // 都表示「没执行」；操作执行后失败是 1，权限被拒绝是 3）
    private static int CliUsageError(string message)
    {
        LogWarn("命令行参数错误：" + message);
        ConsoleWrite("参数错误：" + message);
        ConsoleWrite("运行 --help 查看用法。");
        return 2;
    }

    private static int CliVersion()
    {
        ConsoleWrite("DevicePilot " + CurrentVersion);
        return 0;
    }

    // 命令行触控板操作：先抢跨进程操作锁（托盘/独立设置/另一
    // CLI 持锁时明确报错退出码 1，不静默并发），执行结果以实际
    // 状态验证为准并记最近操作（来源 cli）。锁抢不到视为未执行，
    // 不记历史（与托盘忙时拒绝口径一致）。
    private static int CliSetState(bool? enabled)
    {
        Mutex crossMutex;
        if (!TryAcquireCliOperation(out crossMutex)) return 1;
        try
        {
            string error;
            DeviceCandidate device;
            try { device = ResolveDevice(out error); }
            catch (Exception ex)
            {
                // 识别异常（如 WMI 故障）同样记失败历史，不裸抛崩溃
                LogError("命令行识别触控板异常：" + ex.Message);
                RecordOperationHistory("", "触控板",
                    enabled.HasValue ? enabled.Value : true, false, "cli");
                ConsoleWrite(I18n.T("找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。"));
                return 2;
            }
            if (device == null)
            {
                // 识别不到就不下发操作：计划任务是异步的，下发了也无法
                // 验证结果，容易报假成功；与管理员子进程口径一致返回 2
                RecordOperationHistory("", "触控板",
                    enabled.HasValue ? enabled.Value : true, false, "cli");
                ConsoleWrite(error);
                ConsoleWrite("建议：运行 --scan 查看候选设备，或在设置里手动选择。");
                return 2;
            }
            int before = GetDeviceCode(device.Id);
            if (before != 0 && before != 22)
            {
                // 状态未知不盲目切换、也不下发操作：toggle 方向
                // 无从判定（旧实现误定为关闭再靠子进程拒绝，历史
                // 目标随之记反）。历史按托盘口径记开启方向失败。
                RecordOperationHistory(device.Name, "触控板",
                    enabled.HasValue ? enabled.Value : true,
                    false, "cli");
                ConsoleWrite("触控板状态异常（ProblemCode=" + before
                    + "），已取消操作。建议：检查设备管理器中的设备状态和驱动。");
                return 1;
            }
            // toggle 在父进程按当前实际状态定显式目标，下发 enable/disable：
            // 计划任务通道有现成的 Enable/Disable 任务，不必用 --do-toggle
            // 在管理员子进程里再翻转，避免等待期间外部改状态导致目标漂移。
            bool targetEnabled = enabled.HasValue ? enabled.Value : before == 22;
            int expected = targetEnabled ? 0 : 22;
            int code = RequestSetState(targetEnabled, false, device.Id);
            bool success;
            if (code == 0 && Config.PermissionMode != "uac" && !IsAdmin())
            {
                // 计划任务是异步的，等状态变化后按实际结果定退出码，
                // 不报假成功；历史同样以复查到的实际状态为准
                bool done = before == expected;
                for (int i = 0; i < 40 && !done; i++)
                {
                    Thread.Sleep(500);
                    done = GetDeviceCode(device.Id) == expected;
                }
                int now = GetDeviceCode(device.Id);
                ConsoleWrite("触控板当前状态：" + StateText(now));
                success = done && now == expected;
                RecordOperationHistory(device.Name, "触控板",
                    targetEnabled, success, "cli");
                if (!success)
                {
                    ConsoleWrite("操作未确认：状态未变为目标值。");
                    return 1;
                }
                return 0;
            }
            // 同步通道（UAC 子进程/管理员直跑）已在子进程内验证，
            // 这里再复查一次实际状态定历史成败，不只看退出码。
            // 子进程报成功但复查不符时短暂轮询（状态落盘可能
            // 滞后），仍不符则退出码与历史/文案统一报失败，
            // 绝不 code==0 假成功。
            bool verified = GetDeviceCode(device.Id) == expected;
            if (code == 0 && !verified)
            {
                for (int i = 0; i < 10 && !verified; i++)
                {
                    Thread.Sleep(300);
                    verified = GetDeviceCode(device.Id) == expected;
                }
            }
            success = code == 0 && verified;
            RecordOperationHistory(device.Name, "触控板",
                targetEnabled, success, "cli");
            if (code == 3)
                ConsoleWrite("操作已取消，触控板保持原状态。");
            else if (code == 0 && !verified)
            {
                ConsoleWrite("操作未确认：状态未变为目标值。");
                return 1;
            }
            return code;
        }
        finally { ReleaseCrossProcessOperation(crossMutex); }
    }

    private static int CliStatus()
    {
        string error;
        DeviceCandidate device;
        try { device = ResolveDevice(out error); }
        catch (Exception ex)
        {
            // WMI 服务异常/超时：明确报扫描失败退出码 1，
            // 不裸抛堆栈、更不把未知状态报成开启/关闭
            LogError("命令行状态查询扫描失败：" + ex.Message);
            ConsoleWrite("设备扫描失败，无法确认触控板状态。原因："
                + ex.Message
                + "。建议：稍后重试，或在设备管理器中检查。");
            return 1;
        }
        if (device == null)
        {
            ConsoleWrite(error);
            return 2;
        }
        int code = GetDeviceCode(device.Id);
        ConsoleWrite("设备：" + device.Name);
        ConsoleWrite("设备 ID：" + device.Id);
        ConsoleWrite("状态：" + StateText(code));
        // 退出码归一化：0=开启 22=关闭 1=状态异常（与 README 约定一致）
        return code == 0 || code == 22 ? code : 1;
    }

    private static int CliScan()
    {
        List<DeviceCandidate> candidates;
        try { candidates = ScanDevices(); }
        catch (Exception ex)
        {
            LogError("命令行设备扫描失败：" + ex.Message);
            ConsoleWrite("设备扫描失败。原因：" + ex.Message
                + "。建议：稍后重试，或在设备管理器中检查。");
            return 1;
        }
        if (candidates.Count == 0)
        {
            ConsoleWrite("未扫描到候选触控板设备。");
            return 2;
        }
        foreach (DeviceCandidate c in candidates)
            ConsoleWrite("[" + c.Score + "] " + c.Name + " | " + c.Id
                + " | 类别：" + (String.IsNullOrEmpty(c.Category) ? "触控板" : c.Category)
                + " | 受保护：" + (c.Protected ? "是" : "否")
                + " | " + StateText(c.Code));
        return 0;
    }

    // 命令行恢复全部被禁用的可操作设备：与托盘「恢复全部设备」
    // 同一套分区逻辑（触控板走既有权限通道，其余一次 UAC 批量处理，
    // 受保护设备绝不动），只是同步执行并逐台打印结果。
    // 退出码：0=全部成功（或无可恢复设备），1=部分/全部操作失败，
    // 3=权限被拒绝（UAC 点否/计划任务不可用），此时未处理设备一并列明。
    private static int CliRestoreAll()
    {
        // 跨进程操作锁：托盘/独立设置/另一 CLI 正在操作时
        // 明确报错退出码 1，不静默并发（长操作持锁期间报错是预期）
        Mutex crossMutex;
        if (!TryAcquireCliOperation(out crossMutex)) return 1;
        try { return CliRestoreAllCore(); }
        finally { ReleaseCrossProcessOperation(crossMutex); }
    }

    private static int CliRestoreAllCore()
    {
        List<DeviceCandidate> disabled = new List<DeviceCandidate>();
        try
        {
            foreach (DeviceCandidate d in ScanAllDevices("全部设备"))
                if (!d.Protected && d.Code == 22) disabled.Add(d);
        }
        catch (Exception ex)
        {
            LogError("命令行恢复全部扫描失败：" + ex.Message);
            ConsoleWrite("设备扫描失败，未做任何更改。原因："
                + ex.Message + "。建议：稍后重试。");
            return 1;
        }
        disabled = DedupeDevicesById(disabled);
        if (disabled.Count == 0)
        {
            ConsoleWrite("没有被禁用的可操作设备，无需恢复。");
            ConsoleWrite("汇总：成功 0 个，失败 0 个，共 0 个。");
            return 0;
        }
        ConsoleWrite("发现 " + disabled.Count
            + " 个被禁用的可操作设备，正在恢复（受保护设备不会被操作）……");
        string error;
        DeviceCandidate touchpad;
        try { touchpad = ResolveDevice(out error); }
        catch (Exception ex)
        {
            // 触控板识别失败不拖垮其余设备恢复：按无触控板分区，
            // 被禁用的触控板会进批量名单走通用通道复查
            LogWarn("命令行恢复全部时触控板识别失败："
                + ex.Message);
            touchpad = null;
        }
        // 先分区：触控板单独走既有权限通道，其余进批量名单，
        // 触控板段权限被拒时明确中止，不紧接着再弹第二次 UAC
        DeviceCandidate disabledTouchpad = null;
        List<string> batchIds = new List<string>();
        List<DeviceCandidate> batchDevices = new List<DeviceCandidate>();
        foreach (DeviceCandidate d in disabled)
        {
            if (touchpad != null && String.Equals(d.Id, touchpad.Id,
                StringComparison.OrdinalIgnoreCase))
                disabledTouchpad = d;
            else { batchIds.Add(d.Id); batchDevices.Add(d); }
        }
        // 逐台结果先收集，最后按扫描顺序统一打印
        Dictionary<string, bool> resultOk =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> resultNote =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool permissionDenied = false;
        if (disabledTouchpad != null)
        {
            int code = RequestSetState(true, false, disabledTouchpad.Id);
            if (code == 3)
            {
                permissionDenied = true;
                resultOk[disabledTouchpad.Id] = false;
                resultNote[disabledTouchpad.Id] = "权限被拒绝，操作已取消";
                RecordOperationHistory(disabledTouchpad.Name, "触控板",
                    true, false, "restore");
                foreach (DeviceCandidate d in batchDevices)
                {
                    resultOk[d.Id] = false;
                    resultNote[d.Id] = "权限被拒绝，未处理";
                    RecordOperationHistory(d.Name, d.Category,
                        true, false, "restore");
                }
                LogWarn("命令行恢复全部设备中止：权限被拒绝，未处理其余 "
                    + batchIds.Count + " 个设备");
            }
            else
            {
                bool ok = false;
                if (code == 0)
                {
                    // 计划任务异步执行，轮询实际状态确认，不报假成功
                    for (int i = 0; i < 40 && !ok; i++)
                    {
                        if (GetDeviceCode(disabledTouchpad.Id) == 0) ok = true;
                        else Thread.Sleep(500);
                    }
                    ok = ok || GetDeviceCode(disabledTouchpad.Id) == 0;
                }
                resultOk[disabledTouchpad.Id] = ok;
                if (!ok)
                    resultNote[disabledTouchpad.Id] = code == 2
                        ? "设备未识别" : "当前状态：" + StateText(
                            GetDeviceCode(disabledTouchpad.Id));
                RecordOperationHistory(disabledTouchpad.Name, "触控板",
                    true, ok, "restore");
            }
        }
        if (!permissionDenied && batchIds.Count > 0)
        {
            bool batchDenied;
            EnableDevicesBatch(batchIds, out batchDenied);
            if (batchDenied)
            {
                permissionDenied = true;
                foreach (DeviceCandidate d in batchDevices)
                {
                    // 后续批次被拒时先前批次可能已启用：逐台按实际
                    // 状态定结果，未启用的才记权限被拒绝
                    bool ok = GetDeviceCode(d.Id) == 0;
                    resultOk[d.Id] = ok;
                    if (!ok) resultNote[d.Id] = "权限被拒绝，操作已取消";
                    RecordOperationHistory(d.Name, d.Category,
                        true, ok, "restore");
                }
            }
            else
            {
                // 逐台以操作后实际状态为准，不只看批量返回值
                foreach (DeviceCandidate d in batchDevices)
                {
                    bool ok = GetDeviceCode(d.Id) == 0;
                    resultOk[d.Id] = ok;
                    if (!ok) resultNote[d.Id] = "当前状态："
                        + StateText(GetDeviceCode(d.Id));
                    RecordOperationHistory(d.Name, d.Category,
                        true, ok, "restore");
                }
            }
        }
        // 汇总与托盘同一口径：逐台实际状态复查结果统一计数
        List<int> summaryCodes = new List<int>();
        foreach (DeviceCandidate d in disabled)
        {
            bool ok;
            if (!resultOk.TryGetValue(d.Id, out ok)) ok = false;
            summaryCodes.Add(ok ? 0 : 22);
        }
        int succeeded, failed;
        SummarizeRestoreCodes(summaryCodes, out succeeded, out failed);
        foreach (DeviceCandidate d in disabled)
        {
            bool ok;
            if (!resultOk.TryGetValue(d.Id, out ok)) ok = false;
            string note;
            resultNote.TryGetValue(d.Id, out note);
            ConsoleWrite((ok ? "[成功] " : "[失败] ") + d.Name
                + "（类别：" + d.Category + "，受保护：否）"
                + (String.IsNullOrEmpty(note) ? "" : " - " + note));
        }
        ConsoleWrite("汇总：成功 " + succeeded + " 个，失败 " + failed
            + " 个，共 " + disabled.Count + " 个。");
        if (permissionDenied)
            ConsoleWrite("权限不足，操作已取消。建议：重新运行 Install-Exe.cmd，"
                + "或在设置里切换权限模式后重试。");
        if (failed > 0 || permissionDenied)
            LogWarn("命令行恢复全部设备：成功 " + succeeded + " 个，失败 "
                + failed + " 个" + (permissionDenied ? "（权限被拒绝）" : ""));
        else
            Log("命令行恢复全部设备：成功 " + succeeded + " 个，失败 0 个");
        if (permissionDenied) return 3;
        return failed == 0 ? 0 : 1;
    }

    // 打印最近操作记录（最新在前）。countText 为空默认 8 条；
    // 记录文件最多保留 200 条，请求更多时按 200 条显示并说明。
    // 无记录也是正常结果（退出码 0），参数写错才返回 2。
    private static int CliHistory(string countText)
    {
        int count = 8;
        if (!String.IsNullOrEmpty(countText))
        {
            int parsed;
            if (!Int32.TryParse(countText, out parsed) || parsed <= 0)
                return CliUsageError("--history 的条数必须是正整数，收到："
                    + countText);
            count = parsed;
        }
        bool clamped = count > 200;
        if (clamped) count = 200;
        List<OperationHistoryEntry> recent = OperationHistory.Recent(count);
        if (recent.Count == 0)
        {
            ConsoleWrite("暂无操作记录。设备启用或禁用后会记录在这里。"
                + "（TouchpadTray.history）。");
            return 0;
        }
        ConsoleWrite("最近 " + recent.Count + " 条操作记录（最新在前）"
            + (clamped ? "；记录最多保留 200 条，已按 200 条显示" : "")
            + "：");
        foreach (OperationHistoryEntry e in recent)
        {
            string displayName = String.IsNullOrEmpty(e.Name)
                ? (String.IsNullOrEmpty(e.Category) ? "未知设备" : e.Category)
                : e.Name;
            ConsoleWrite(e.Time.ToString("yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture)
                + " | " + displayName
                + " | 类别：" + (String.IsNullOrEmpty(e.Category)
                    ? "未知" : e.Category)
                + " | " + (e.Enabled ? "启用" : "禁用")
                + " · " + (e.Success ? "成功" : "失败")
                + " | 来源：" + CliHistorySourceText(e.Source));
        }
        return 0;
    }

    // 操作记录来源的中文名（CLI 固定中文，与设置页文案一致）
    private static string CliHistorySourceText(string source)
    {
        switch (source)
        {
            case "hotkey": return "快捷键";
            case "settings": return "设置页";
            case "restore": return "恢复全部";
            case "automouse": return "外接鼠标";
            case "startup": return "开机默认";
            case "powerscene": return "电源";
            case "cli": return "命令行";
            default: return "托盘";
        }
    }

    private static int CliHelp()
    {
        ConsoleWrite("DevicePilot " + CurrentVersion + " 设备开关工具");
        ConsoleWrite("用法：");
        ConsoleWrite("  (无参数)       启动托盘并打开设置窗口");
        ConsoleWrite("  --settings     打开设置窗口（已有托盘时通知现有实例）");
        ConsoleWrite("  --silent       后台静默启动托盘（开机自启使用）");
        ConsoleWrite("  --toggle       切换触控板");
        ConsoleWrite("  --enable       开启触控板（恢复入口，--recover 同义）");
        ConsoleWrite("  --disable      关闭触控板");
        ConsoleWrite("  --restore-all  恢复全部被禁用的可操作设备（受保护设备不动）");
        ConsoleWrite("  --status       查看触控板状态");
        ConsoleWrite("  --scan         列出候选触控板设备（含类别与受保护标记）");
        ConsoleWrite("  --history [n]  最近 n 条操作记录（默认 8，最多 200）");
        ConsoleWrite("  --install      安装（开机自启 + 计划任务）");
        ConsoleWrite("  --uninstall    卸载");
        ConsoleWrite("  --version      显示版本");
        ConsoleWrite("  --help         显示本帮助（-h、/? 同义）");
        ConsoleWrite("退出码：0=成功（--status 时为已开启），1=操作失败/部分失败/状态异常，");
        ConsoleWrite("        2=参数错误或设备未识别/无候选，3=权限被拒绝，");
        ConsoleWrite("        22=仅 --status 表示已关闭。");
        return 0;
    }

    // ---------- 安装 / 卸载 ----------
    public static bool IsAutostartEnabled()
    {
        // 注册表被组策略锁住/键损坏时读取会抛异常：按「未开启」
        // 返回并留日志，设置页/安装校验据此如实显示，不崩界面
        try
        {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            object value = key == null ? null : key.GetValue(RunKeyName);
            if (value == null) return false;
            // 精确匹配本 exe 的自启命令（兼容旧版无 --silent 的写法）：
            // 子串匹配会把指向别的路径/带后缀的值误判为已开启，
            // 设置页开关与安装校验都会被误导
            string current = Convert.ToString(value).Trim();
            string quotedExe = "\"" + ExePath + "\"";
            return String.Equals(current, quotedExe + " --silent",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(current, quotedExe,
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(current, ExePath,
                    StringComparison.OrdinalIgnoreCase);
        }
        }
        catch (Exception ex)
        {
            LogError("读取开机自启状态失败（按未开启处理）："
                + ex.Message);
            return false;
        }
    }

    // 写/删开机自启并读回校验，返回实际结果。注册表被策略锁住等
    // 失败不能吞掉，否则安装/卸载会报假成功
    public static bool SetAutostart(bool enabled)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (key == null)
                {
                    Log("开机自启" + (enabled ? "开启" : "关闭")
                        + "失败：无法打开注册表 Run 键");
                    return false;
                }
                if (enabled) key.SetValue(RunKeyName, "\"" + ExePath + "\" --silent");
                else key.DeleteValue(RunKeyName, false);
            }
        }
        catch (Exception ex)
        {
            LogError("开机自启" + (enabled ? "开启" : "关闭") + "失败：" + ex.Message);
            return false;
        }
        // 读回实际状态定成败，不只看写入没抛异常
        bool ok = enabled ? IsAutostartEnabled() : !AutostartValueExists();
        Log("开机自启已" + (enabled ? "开启" : "关闭")
            + (ok ? "" : "（读回校验未通过）"));
        return ok;
    }

    private static bool AutostartValueExists()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                return key != null && key.GetValue(RunKeyName) != null;
            }
        }
        catch { return true; } // 读不到按「还在」处理，删除不报假成功
    }

    private static void EnsureSilentAutostartCommand()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (key == null) return;
                string current = Convert.ToString(key.GetValue(RunKeyName));
                if (String.IsNullOrEmpty(current)) return;
                string trimmed = current.Trim();
                string quotedExe = "\"" + ExePath + "\"";
                if (String.Equals(trimmed, quotedExe, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(trimmed, ExePath, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(RunKeyName, quotedExe + " --silent");
                    Log("已更新开机自启参数为后台静默启动（--silent）");
                }
            }
        }
        catch { }
    }

    // 同路径托盘进程是否存活（安装后确认启动用）：只认完整
    // exe 路径一致的其它进程，路径确认不了的不算
    private static bool IsTrayProcessAlive()
    {
        int selfPid = Process.GetCurrentProcess().Id;
        foreach (string processName in new string[] {
            "DevicePilot", "TouchpadTray" })
        {
            // 整组数组 finally 统一释放：命中早返回时，数组里
            // 还没遍历到的 Process 对象也不能漏 Dispose
            Process[] processes = null;
            try
            {
                processes = Process.GetProcessesByName(processName);
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.Id == selfPid) continue;
                        string path = process.MainModule.FileName;
                        if (String.Equals(path, ExePath,
                                StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                if (processes != null)
                    foreach (Process process in processes)
                        try { process.Dispose(); } catch { }
            }
        }
        return false;
    }

    private static int Install()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
        catch { }
        bool iconSelectionOk = true;
        using (InstallTrayForm dialog = new InstallTrayForm())
        {
            DialogResult result = dialog.ShowDialog();
            if (result == DialogResult.OK)
            {
                bool oldTouchpad = Config.ShowTrayIcon;
                bool oldMouse = Config.ShowMouseTrayIcon;
                bool oldMicrophone = Config.ShowMicrophoneTrayIcon;
                bool oldSpeaker = Config.ShowSpeakerTrayIcon;
                bool oldCamera = Config.ShowCameraTrayIcon;
                Config.ShowTrayIcon = dialog.SelectedTouchpad;
                Config.ShowMouseTrayIcon = dialog.SelectedMouse;
                Config.ShowMicrophoneTrayIcon = dialog.SelectedMicrophone;
                Config.ShowSpeakerTrayIcon = dialog.SelectedSpeaker;
                Config.ShowCameraTrayIcon = dialog.SelectedCamera;
                if (!Config.Save())
                {
                    // 图标选择没落盘：回滚内存并纳入安装结果，
                    // 不报安装成功让用户以为选择已生效
                    Config.ShowTrayIcon = oldTouchpad;
                    Config.ShowMouseTrayIcon = oldMouse;
                    Config.ShowMicrophoneTrayIcon = oldMicrophone;
                    Config.ShowSpeakerTrayIcon = oldSpeaker;
                    Config.ShowCameraTrayIcon = oldCamera;
                    iconSelectionOk = false;
                    LogError("安装时托盘图标选择保存失败，已回滚原选择");
                }
            }
            else if (!dialog.SkipRequested)
            {
                // 点 X/Esc 关闭对话框视为取消安装：不杀旧托盘、
                // 不改开机自启与计划任务。明确点「保持当前配置」
                // 才表示跳过图标选择、继续安装。
                Log("安装已取消（关闭选择对话框），未做任何更改");
                return 1;
            }
        }
        KillOldTrayProcesses();
        bool autostartOk = SetAutostart(true);
        RemoveOldStartupShortcut();
        int taskResult;
        if (TasksAlreadyCurrent()) taskResult = 0;
        else if (IsAdmin()) taskResult = InstallTasks();
        else taskResult = RelaunchElevated("--install-task");
        // 先把托盘/设置窗口真正启动起来再报结果：启动失败时
        // 不能先弹「安装成功」再抛错。之后每次开机由 --silent 静默启动
        bool trayStarted = false;
        try
        {
            using (Process trayProcess = Process.Start(ExePath))
            {
                if (trayProcess == null)
                    LogError("安装后启动托盘失败：无进程对象");
                else if (!trayProcess.WaitForExit(1500))
                    trayStarted = true; // 1.5 秒后仍存活，确认真启动
                else
                {
                    // 立即退出可能是崩溃，也可能是已有托盘在跑、
                    // 本进程只发了打开设置信号：查同路径进程存活
                    LogWarn("安装后启动的托盘进程立即退出，退出码="
                        + trayProcess.ExitCode);
                    trayStarted = IsTrayProcessAlive();
                }
            }
        }
        catch (Exception ex)
        {
            trayStarted = false;
            LogError("安装后启动托盘失败：" + ex.Message);
        }
        Log("安装完成，计划任务结果=" + taskResult
            + "，开机自启=" + autostartOk + "，托盘启动=" + trayStarted
            + "，图标选择保存=" + iconSelectionOk);
        if (taskResult == 0 && autostartOk && trayStarted
            && iconSelectionOk)
        {
            MessageBox.Show(I18n.T("安装成功"),
                I18n.T("DevicePilot"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        // 部分失败：逐条列明哪一步没成，不报假成功
        List<string> warnings = new List<string>();
        if (!autostartOk)
            warnings.Add(I18n.T("开机自启没写上，重启后托盘图标不会自动启动。\r\n请检查注册表权限后重新运行安装，或在设置里手动开启开机自启。"));
        if (taskResult != 0)
            warnings.Add(I18n.T("计划任务没注册上（UAC 被取消？）。\r\n在计划任务模式下切换会报错；请重新运行安装并在 UAC 点“是”，或在设置里改成“每次操作都确认（UAC）”模式。"));
        if (!trayStarted)
            warnings.Add(I18n.T("安装已完成，但托盘程序没能启动。\r\n请手动双击 DevicePilot.exe 启动。"));
        if (!iconSelectionOk)
            warnings.Add(I18n.T("托盘图标选择没保存上，重启后会恢复原来的图标显示。\r\n请检查程序所在文件夹的写入权限后重新运行安装，或在设置里调整。"));
        MessageBox.Show(String.Join("\r\n\r\n", warnings.ToArray()),
            I18n.T("DevicePilot"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return taskResult != 0 ? taskResult : 1;
    }

    // 注册三个按需运行的计划任务（toggle/enable/disable），
    // 无触发器，只由托盘/命令行触发，以最高权限运行本 exe。
    private static int InstallTasks()
    {
        if (!IsAdmin()) return 3;
        WarnIfExeDirectoryWritableByNonAdmins();
        try
        {
            RegisterTask(TaskToggle, "--do-toggle");
            RegisterTask(TaskEnable, "--do-enable");
            RegisterTask(TaskDisable, "--do-disable");
        }
        catch (Exception ex) { LogError("计划任务注册失败：" + ex.Message); return 1; }
        // 注册后读回校验：RegisterTaskDefinition 没抛异常不等于
        // 三个任务的配置都如预期，复检不过如实报失败
        if (!TasksAlreadyCurrent())
        {
            LogError("计划任务注册后校验未通过（读回配置与预期不一致）");
            return 1;
        }
        Log("计划任务已注册（toggle/enable/disable）");
        return 0;
    }

    // 计划任务以最高权限运行本 exe：若 exe 所在目录非管理员也可写，
    // 普通权限进程就能替换 exe 再借计划任务提权。按既定体验不改安装
    // 流程、也不拦截，只在注册任务时写一条日志警告，提醒把 exe 放到
    // 仅管理员可写的目录（如 Program Files）。README 已有相关说明。
    private static void WarnIfExeDirectoryWritableByNonAdmins()
    {
        try
        {
            string dir = Path.GetDirectoryName(ExePath);
            DirectorySecurity security = new DirectoryInfo(dir).GetAccessControl();
            FileSystemRights writeRights = FileSystemRights.WriteData
                | FileSystemRights.CreateFiles | FileSystemRights.AppendData
                | FileSystemRights.DeleteSubdirectoriesAndFiles;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(
                true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if ((rule.FileSystemRights & writeRights) == 0) continue;
                // 仅继承给子项、不作用于目录本身的规则不能替换本 exe
                if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                    continue;
                SecurityIdentifier sid = rule.IdentityReference as SecurityIdentifier;
                if (sid == null) continue;
                // 管理员组 / SYSTEM / TrustedInstaller 可写属于正常
                if (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                    || sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                    || sid.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")
                    continue;
                LogWarn("警告：计划任务将以最高权限运行 " + ExePath
                    + "，但其所在目录对非管理员可写（" + sid.Value
                    + "），普通权限进程可替换该 exe 借计划任务提权。"
                    + "建议把 DevicePilot 放到仅管理员可写的目录（如 Program Files）后重新安装。");
                return;
            }
        }
        catch (Exception ex)
        {
            LogWarn("检查 exe 目录权限失败（不影响安装）：" + ex.Message);
        }
    }

    // 注册单个按需计划任务：无触发器、只允许按需启动、不重试、
    // 不唤醒、不因电池/空闲/网络策略改行为，执行上限 2 分钟
    // （子进程自身等待上限约 60 秒，2 分钟是系统侧兜底终止）。
    // 全部策略显式写明，不依赖系统默认值，校验时逐项对照。
    // COM 对象显式释放：计划任务校验在每次操作前都调用，
    // RCW 只靠 GC 回收会随长时间运行累积句柄与内存
    private static void ReleaseCom(object comObject)
    {
        if (comObject == null) return;
        try
        {
            if (Marshal.IsComObject(comObject))
                Marshal.ReleaseComObject(comObject);
        }
        catch { }
    }

    private static string CurrentUserName()
    {
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            return identity == null ? "" : identity.Name;
    }

    private static void RegisterTask(string name, string arguments)
    {
        // 任务计划服务被策略禁用/组件缺失时 ProgID 解析为空：
        // 明确抛错由 InstallTasks 记日志报失败，不报假成功
        Type serviceType = Type.GetTypeFromProgID("Schedule.Service");
        if (serviceType == null)
            throw new InvalidOperationException(
                "任务计划服务不可用（Schedule.Service 未注册）");
        // 中间 COM 对象（RegistrationInfo/Principal/Settings/
        // Actions）逐个持有并在 finally 逆序释放，只释放顶层
        // 对象会让中间 RCW 靠 GC 回收、句柄随重装累积
        dynamic service = null, root = null, task = null, action = null;
        dynamic registrationInfo = null, principal = null;
        dynamic settings = null, actions = null;
        try
        {
            service = Activator.CreateInstance(serviceType);
            service.Connect();
            root = service.GetFolder("\\");
            task = service.NewTask(0);
            registrationInfo = task.RegistrationInfo;
            registrationInfo.Description = "触控板快捷开关工具（供托盘图标调用，免 UAC）";
            // 主体显式绑定当前（管理员）用户：交互令牌+最高权限。
            // 不写 UserId 时主体由注册上下文隐式决定，校验无从对照。
            string userName = CurrentUserName();
            principal = task.Principal;
            principal.UserId = userName;
            principal.LogonType = 3;   // TASK_LOGON_INTERACTIVE_TOKEN
            principal.RunLevel = 1;    // TASK_RUNLEVEL_HIGHEST
            settings = task.Settings;
            settings.Enabled = true;
            settings.Hidden = false;
            settings.AllowDemandStart = true;
            settings.StartWhenAvailable = false;
            settings.WakeToRun = false;
            settings.RunOnlyIfNetworkAvailable = false;
            settings.RunOnlyIfIdle = false;
            settings.RestartCount = 0; // 失败绝不自动重试
            settings.MultipleInstances = 2;  // TASK_INSTANCES_IGNORE_NEW
            settings.ExecutionTimeLimit = "PT2M";
            settings.AllowHardTerminate = true;
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            actions = task.Actions;
            action = actions.Create(0);  // TASK_ACTION_EXEC
            action.Path = ExePath;
            action.Arguments = arguments;
            action.WorkingDirectory = Path.GetDirectoryName(ExePath);
            // 6=TASK_CREATE_OR_UPDATE，3=TASK_LOGON_INTERACTIVE_TOKEN：
            // 重装时整表替换旧定义，被改出的触发器/动作一并清掉
            root.RegisterTaskDefinition(name, task, 6,
                userName, null, 3, null);
        }
        finally
        {
            ReleaseCom(action);
            ReleaseCom(actions);
            ReleaseCom(settings);
            ReleaseCom(principal);
            ReleaseCom(registrationInfo);
            ReleaseCom(task);
            ReleaseCom(root);
            ReleaseCom(service);
        }
    }

    // 校验单个计划任务定义与预期完全一致（安装后读回、每次
    // 运行前防篡改共用）：主体/登录类型/权限、触发器为空、
    // 全部策略、唯一动作的路径/参数/工作目录逐项对照，任一
    // 不符或读不到都返回 false，调用方拒绝运行且不自动修复
    // （改启动配置须用户重新安装确认）。服务被策略禁用时
    // 同样返回 false，按权限被拒绝处理并提示重装/改 UAC 模式。
    private static bool ValidateTaskDefinition(string name,
        string expectedArguments)
    {
        dynamic service = null, folder = null, task = null;
        dynamic definition = null, triggers = null, actions = null;
        dynamic principal = null, settings = null, action = null;
        try
        {
            Type serviceType =
                Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType == null) return false;
            service = Activator.CreateInstance(serviceType);
            service.Connect();
            folder = service.GetFolder("\\");
            task = folder.GetTask(name);
            if (!(bool)task.Enabled) return false;
            definition = task.Definition;
            principal = definition.Principal;
            if ((int)principal.RunLevel != 1) return false;
            // 登录类型必须是交互令牌（3），否则任务在别的会话里跑、
            // 托盘触发了也看不到效果
            if ((int)principal.LogonType != 3) return false;
            // 主体必须是具名用户（安装时的管理员），不能被改成
            // SYSTEM/服务账号或组主体借道以更高身份运行
            string userId = Convert.ToString(principal.UserId);
            if (String.IsNullOrEmpty(userId)) return false;
            string userUpper = userId.ToUpperInvariant();
            if (userUpper == "SYSTEM" || userUpper == "LOCAL SERVICE"
                || userUpper == "NETWORK SERVICE"
                || userUpper.EndsWith("\\SYSTEM")
                || userId == "S-1-5-18" || userId == "S-1-5-19"
                || userId == "S-1-5-20")
                return false;
            if (!String.IsNullOrEmpty(
                    Convert.ToString(principal.GroupId)))
                return false;
            // 必须无触发器：被改出触发器的任务会自己定时/登录时
            // 开关触控板，绝不能运行或当「已最新」跳过重注册
            triggers = definition.Triggers;
            if ((int)triggers.Count != 0) return false;
            settings = definition.Settings;
            if (!(bool)settings.Enabled) return false;
            if ((bool)settings.Hidden) return false;
            if (!(bool)settings.AllowDemandStart) return false;
            if ((bool)settings.StartWhenAvailable) return false;
            if ((bool)settings.WakeToRun) return false;
            if ((bool)settings.RunOnlyIfNetworkAvailable) return false;
            if ((bool)settings.RunOnlyIfIdle) return false;
            // 失败自动重试会连环下发设备操作，绝不允许
            if ((int)settings.RestartCount != 0) return false;
            if ((int)settings.MultipleInstances != 2) return false;
            if (!string.Equals(Convert.ToString(settings.ExecutionTimeLimit),
                    "PT2M", StringComparison.OrdinalIgnoreCase)) return false;
            if (!(bool)settings.AllowHardTerminate) return false;
            if ((bool)settings.DisallowStartIfOnBatteries) return false;
            if ((bool)settings.StopIfGoingOnBatteries) return false;
            actions = definition.Actions;
            if ((int)actions.Count != 1) return false;
            action = actions.Item(1);
            if ((int)action.Type != 0) return false; // TASK_ACTION_EXEC
            if (!string.Equals(Convert.ToString(action.Path), ExePath,
                    StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(Convert.ToString(action.Arguments).Trim(),
                    expectedArguments,
                    StringComparison.OrdinalIgnoreCase)) return false;
            string workDir = Path.GetDirectoryName(ExePath).TrimEnd('\\');
            if (!string.Equals(
                    Convert.ToString(action.WorkingDirectory).TrimEnd('\\'),
                    workDir, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        catch { return false; }
        finally
        {
            ReleaseCom(action);
            ReleaseCom(actions);
            ReleaseCom(settings);
            ReleaseCom(triggers);
            ReleaseCom(principal);
            ReleaseCom(definition);
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static bool TasksAlreadyCurrent()
    {
        return ValidateTaskDefinition(TaskToggle, "--do-toggle")
            && ValidateTaskDefinition(TaskEnable, "--do-enable")
            && ValidateTaskDefinition(TaskDisable, "--do-disable");
    }

    private static int Uninstall()
    {
        // 只停托盘、删自启、删计划任务；exe/配置/日志/history
        // 全部保留（与 README 口径一致），彻底移除由用户删文件夹
        KillOldTrayProcesses();
        bool autostartOk = SetAutostart(false);
        RemoveOldStartupShortcut();
        int taskResult = IsAdmin() ? UninstallTasks() : RelaunchElevated("--uninstall-task");
        Log("卸载完成，计划任务结果=" + taskResult + "，开机自启已删=" + autostartOk);
        if (taskResult == 0 && autostartOk)
        {
            MessageBox.Show(I18n.T("卸载成功"),
                I18n.T("DevicePilot"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        List<string> warnings = new List<string>();
        if (!autostartOk)
            warnings.Add(I18n.T("开机自启没删掉，重启后托盘图标还会自动启动。\r\n请在设置里关闭开机自启，或在任务管理器的“启动”页禁用 TouchpadTray。"));
        if (taskResult != 0)
            warnings.Add(I18n.T("计划任务没删掉（UAC 被取消？）。\r\n可以在“任务计划程序”里手动删 Dell-G15-Touchpad-* 三个任务。"));
        MessageBox.Show(String.Join("\r\n\r\n", warnings.ToArray()),
            I18n.T("DevicePilot"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return taskResult != 0 ? taskResult : 1;
    }

    // 查计划任务是否存在：返回 false 表示查询本身失败（服务
    // 不可用/权限等），与「任务不存在」严格区分——旧口径用
    // schtasks /Query 非零退出一律当不存在，查询失败时会把
    // 还在的任务报成已删除。COM GetTask 不存在抛
    // FileNotFound（0x80070002），其余异常按查询失败处理。
    private static bool TryTaskExists(string name, out bool exists)
    {
        exists = false;
        dynamic service = null, folder = null, task = null;
        try
        {
            Type serviceType =
                Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType == null) return false;
            service = Activator.CreateInstance(serviceType);
            service.Connect();
            folder = service.GetFolder("\\");
            task = folder.GetTask(name);
            exists = task != null;
            return true;
        }
        catch (Exception ex)
        {
            if (ex is FileNotFoundException
                || ex is DirectoryNotFoundException
                || ex.HResult == unchecked((int)0x80070002))
            {
                exists = false;
                return true;
            }
            LogError("查询计划任务失败：" + name + "：" + ex.Message);
            return false;
        }
        finally
        {
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static int UninstallTasks()
    {
        if (!IsAdmin()) return 3;
        int result = 0;
        foreach (string name in new string[] { TaskToggle, TaskEnable, TaskDisable })
        {
            // 先查是否存在：不存在视为已删除；查询失败如实报
            // 失败，不把查不到当已删除
            bool exists;
            if (!TryTaskExists(name, out exists))
            {
                result = 1;
                continue;
            }
            if (!exists) continue;
            if (RunHidden("schtasks.exe", "/Delete /TN \"" + name + "\" /F") != 0)
            {
                LogError("删除计划任务失败：" + name);
                result = 1;
                continue;
            }
            // 删除后复查：命令返回 0 但任务还在/复查失败，
            // 同样如实报失败
            bool stillExists;
            if (!TryTaskExists(name, out stillExists) || stillExists)
            {
                LogError("计划任务删除后复查仍存在或复查失败：" + name);
                result = 1;
            }
        }
        return result;
    }

    // Windows 命令行分词（CommandLineToArgvW 口径）：引号内
    // 空格不分词，引号前反斜杠串按规则折叠，路径 token 才能
    // 与脚本完整路径精确比较
    private static List<string> SplitCommandLineTokens(string commandLine)
    {
        List<string> tokens = new List<string>();
        if (String.IsNullOrEmpty(commandLine)) return tokens;
        StringBuilder current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        int i = 0;
        while (i < commandLine.Length)
        {
            char ch = commandLine[i];
            if (ch == '\\')
            {
                int slashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                { slashes++; i++; }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', slashes / 2);
                    if (slashes % 2 == 1) current.Append('"');
                    else inQuotes = !inQuotes;
                    hasToken = true;
                    i++;
                }
                else
                {
                    current.Append('\\', slashes);
                    hasToken = true;
                }
                continue;
            }
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                i++;
                continue;
            }
            if (!inQuotes && (ch == ' ' || ch == '\t'))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Length = 0;
                    hasToken = false;
                }
                i++;
                continue;
            }
            current.Append(ch);
            hasToken = true;
            i++;
        }
        if (hasToken) tokens.Add(current.ToString());
        return tokens;
    }

    private static bool SameScriptPath(string token, string scriptPath)
    {
        if (String.IsNullOrEmpty(token)) return false;
        string candidate = token.Trim().Trim('"');
        try
        {
            if (Path.IsPathRooted(candidate))
                candidate = Path.GetFullPath(candidate);
        }
        catch { return false; }
        return String.Equals(candidate, scriptPath,
            StringComparison.OrdinalIgnoreCase);
    }

    // 旧托盘脚本进程判定（纯逻辑）：PowerShell 只认 -File/-f
    // 后紧跟脚本完整路径（或 -File:路径/-File=路径）；遇到
    // -Command/-EncodedCommand 或位置参数即不是脚本执行，
    // 路径只是被命令文本提到不算。wscript 只认第一个非选项
    // 参数（脚本参数）精确等于脚本路径，后面的参数提到不算。
    private static bool IsOldTrayScriptCommand(string processName,
        string commandLine, string scriptPath)
    {
        List<string> tokens = SplitCommandLineTokens(commandLine);
        if (tokens.Count < 2) return false;
        string exe = String.IsNullOrEmpty(processName)
            ? Path.GetFileName(tokens[0].Trim('"')) : processName;
        if (String.Equals(exe, "wscript.exe",
                StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 1; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (token.StartsWith("//")
                    || token.StartsWith("/")) continue;
                return SameScriptPath(token, scriptPath);
            }
            return false;
        }
        if (!String.Equals(exe, "powershell.exe",
                StringComparison.OrdinalIgnoreCase)
            && !String.Equals(exe, "pwsh.exe",
                StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = 1; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (String.Equals(token, "-File",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-f",
                    StringComparison.OrdinalIgnoreCase))
                return i + 1 < tokens.Count
                    && SameScriptPath(tokens[i + 1], scriptPath);
            if (token.StartsWith("-File:",
                    StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-File=",
                    StringComparison.OrdinalIgnoreCase))
                return SameScriptPath(token.Substring(6), scriptPath);
            // -Command 等后续都是命令文本；位置参数在 PowerShell
            // 里同样按命令执行，路径出现在其中不算脚本进程
            if (String.Equals(token, "-Command",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-c",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-EncodedCommand",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-e",
                    StringComparison.OrdinalIgnoreCase)
                || !token.StartsWith("-"))
                return false;
            // 带值参数（-ExecutionPolicy Bypass 等）的值不是
            // 脚本路径，跳过其值避免把值误当位置参数提前判定；
            // 值恰为 -File 字样时也不误认
            if (String.Equals(token, "-ExecutionPolicy",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-WindowStyle",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-WorkingDirectory",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-InputFormat",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-OutputFormat",
                    StringComparison.OrdinalIgnoreCase)
                || String.Equals(token, "-Version",
                    StringComparison.OrdinalIgnoreCase))
                i++;
        }
        return false;
    }

    // exe 进程是否为托盘模式（纯逻辑）：无参数或仅 --silent
    // 才是托盘；--settings/--toggle/--do-* 等 CLI/独立设置/
    // 提权子进程绝不能在安装/卸载时被误杀。命令行读不到
    // （null）按非托盘处理，宁可漏停也不误杀。
    private static bool IsTrayModeCommandLine(string commandLine)
    {
        if (String.IsNullOrEmpty(commandLine)) return false;
        List<string> tokens = SplitCommandLineTokens(commandLine);
        if (tokens.Count <= 1) return true;
        return tokens.Count == 2
            && String.Equals(tokens[1], "--silent",
                StringComparison.OrdinalIgnoreCase);
    }

    // 经 WMI 读指定 PID 的命令行+进程名+启动时间（杀进程前
    // 复核用）：查不到/异常返回 false，调用方不杀。
    private static bool TryGetProcessIdentity(int pid,
        out string processName, out string commandLine,
        out string creationDate)
    {
        processName = null; commandLine = null; creationDate = null;
        try
        {
            string query = "SELECT Name, CommandLine, CreationDate "
                + "FROM Win32_Process WHERE ProcessId=" + pid;
            using (ManagementObjectSearcher searcher =
                NewWmiSearcher(query, 5))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementObject process in results)
                using (process)
                {
                    // CommandLine 为 null（权限不足读不到）必须
                    // 保留 null，Convert.ToString 会变空串被
                    // 误判成无参托盘模式
                    object nameValue = process["Name"];
                    object commandValue = process["CommandLine"];
                    object creationValue = process["CreationDate"];
                    processName = nameValue == null ? null
                        : Convert.ToString(nameValue);
                    commandLine = commandValue == null ? null
                        : Convert.ToString(commandValue);
                    creationDate = creationValue == null ? null
                        : Convert.ToString(creationValue);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    // 停掉旧托盘进程（PowerShell 版脚本、wscript 启动器、旧 exe）。
    // 只杀完整路径一致的进程：脚本按完整脚本路径匹配命令行，
    // exe 按完整 exe 路径匹配，同名/同目录的无关程序绝不误杀；
    // 杀不掉时写日志说明（安装/卸载弹窗文案不变）。
    private static void KillOldTrayProcesses()
    {
        int selfPid = Process.GetCurrentProcess().Id;
        string scriptPath = Path.Combine(
            Path.GetDirectoryName(ExePath), "Touchpad-Tray.ps1");
        try
        {
            string query = "SELECT ProcessId, Name, CommandLine, CreationDate "
                + "FROM Win32_Process "
                + "WHERE Name='powershell.exe' OR Name='pwsh.exe' "
                + "OR Name='wscript.exe'";
            using (ManagementObjectSearcher searcher = NewWmiSearcher(query, 10))
            using (ManagementObjectCollection results = searcher.Get())
            {
                int rowCount = 0;
                foreach (ManagementObject process in results)
                using (process)
                {
                    if (++rowCount > MaxScanRows) break;
                    string commandLine;
                    string processName;
                    string creationDate;
                    int pid;
                    try
                    {
                        commandLine = Convert.ToString(process["CommandLine"]);
                        processName = Convert.ToString(process["Name"]);
                        creationDate = Convert.ToString(process["CreationDate"]);
                        // PID 异常值（负数/超大/类型不对）跳过该行，
                        // 绝不拿猜的 PID 去杀进程
                        long pidValue = Convert.ToInt64(
                            process["ProcessId"],
                            CultureInfo.InvariantCulture);
                        if (pidValue <= 0 || pidValue > Int32.MaxValue)
                            continue;
                        pid = (int)pidValue;
                    }
                    catch { continue; }
                    // 只认脚本路径作为 -File 参数（PowerShell）或
                    // wscript 脚本参数精确出现：-Command 里提到
                    // 路径（查看/编辑脚本的无关进程）绝不误杀
                    if (!IsOldTrayScriptCommand(processName,
                            commandLine, scriptPath))
                        continue;
                    try
                    {
                        // 杀前复核：查询与 Kill 之间 PID 可能已被
                        // 复用给无关进程。重查进程名+启动时间+
                        // 命令行，三者与查询时一致才杀。
                        string nowName, nowCommand, nowCreation;
                        if (!TryGetProcessIdentity(pid, out nowName,
                                out nowCommand, out nowCreation)
                            || !String.Equals(nowName, processName,
                                StringComparison.OrdinalIgnoreCase)
                            || nowCreation != creationDate
                            || !IsOldTrayScriptCommand(nowName,
                                nowCommand, scriptPath))
                        {
                            LogWarn("旧托盘脚本进程复核不一致，未停止 PID="
                                + pid + "（可能已退出或 PID 已复用）");
                            continue;
                        }
                        using (Process target = Process.GetProcessById(pid))
                        {
                            target.Kill();
                            if (!target.WaitForExit(3000))
                                LogWarn("旧托盘脚本进程未在 3 秒内退出 PID=" + pid
                                    + "，脚本=" + scriptPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogError("停止旧托盘脚本进程失败 PID=" + pid
                            + "，脚本=" + scriptPath + "：" + ex.Message);
                    }
                }
            }
        }
        catch (Exception ex) { LogError("查找旧托盘脚本进程失败：" + ex.Message); }
        // 同目录的旧名 TouchpadTray.exe 托盘也要停：只认当前 exe
        // 路径时，直接跑 --install/--uninstall 会漏掉它，出现双托盘
        // 或卸载后托盘还在。仍按完整路径匹配，别目录的同名程序不误杀
        string exeDir = Path.GetDirectoryName(ExePath);
        string[] knownExePaths = new string[] {
            ExePath,
            Path.Combine(exeDir, "DevicePilot.exe"),
            Path.Combine(exeDir, "TouchpadTray.exe") };
        foreach(string processName in new string[]{"TouchpadTray","DevicePilot"})
        foreach (Process process in Process.GetProcessesByName(processName))
        {
            try
            {
                if (process.Id == selfPid) continue;
                string path;
                try { path = process.MainModule.FileName; }
                catch (Exception ex)
                {
                    // 路径确认不了就不杀，只记日志，避免误杀无关进程
                    LogWarn("无法确认同名进程路径，未停止 PID=" + process.Id
                        + "：" + ex.Message);
                    continue;
                }
                bool knownPath = false;
                foreach (string known in knownExePaths)
                    if (string.Equals(path, known,
                            StringComparison.OrdinalIgnoreCase))
                    { knownPath = true; break; }
                if (!knownPath) continue;
                // 同路径也可能是 CLI/独立设置/提权子进程：
                // 读命令行，只杀托盘模式（无参/--silent）；
                // 读不到命令行宁可漏停记日志，绝不误杀
                string exeName, exeCommand, exeCreation;
                if (!TryGetProcessIdentity(process.Id, out exeName,
                        out exeCommand, out exeCreation)
                    || !IsTrayModeCommandLine(exeCommand))
                {
                    LogWarn("同路径进程非托盘模式或命令行读不到，"
                        + "未停止 PID=" + process.Id + "，路径=" + path);
                    continue;
                }
                try
                {
                    // Kill 前再复核一次身份，防 PID 复用竞态
                    string nowName, nowCommand, nowCreation;
                    if (!TryGetProcessIdentity(process.Id, out nowName,
                            out nowCommand, out nowCreation)
                        || nowCreation != exeCreation
                        || !IsTrayModeCommandLine(nowCommand))
                    {
                        LogWarn("旧托盘进程复核不一致，未停止 PID="
                            + process.Id + "（可能已退出或 PID 已复用）");
                        continue;
                    }
                    process.Kill();
                    if (!process.WaitForExit(3000))
                        LogWarn("旧托盘进程未在 3 秒内退出 PID=" + process.Id
                            + "，路径=" + path);
                }
                catch (Exception ex)
                {
                    LogError("停止旧托盘进程失败 PID=" + process.Id
                        + "，路径=" + path + "：" + ex.Message);
                }
            }
            finally { process.Dispose(); }
        }
    }

    private static void RemoveOldStartupShortcut()
    {
        try
        {
            string shortcut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "触控板托盘图标.lnk");
            if (File.Exists(shortcut)) File.Delete(shortcut);
        }
        catch { }
    }

    // ---------- 全局快捷键 ----------
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int RegisterWindowMessage(string message);

    // Explorer 重启（任务栏重建）后托盘图标恢复：Shell 会广播
    // TaskbarCreated，NotifyIcon 内部虽有处理，但类别图标与
    // 状态键不随之刷新时可能留空白/旧状态。统一重新断言
    // 可见图标（关→开强制 Shell 重新收录）并刷新状态。
    // 只在 UI 线程调用（WndProc/唤醒投递）。
    private static void HandleTaskbarCreated(string reason)
    {
        if (trayExiting) return;
        try
        {
            Log("任务栏重建（" + reason + "），重新断言托盘图标");
            if (notifyIcon != null && Config.ShowTrayIcon)
            {
                notifyIcon.Visible = false;
                notifyIcon.Visible = true;
            }
            foreach (NotifyIcon tray in
                new List<NotifyIcon>(categoryNotifyIcons.Values))
            {
                if (tray.Visible)
                {
                    tray.Visible = false;
                    tray.Visible = true;
                }
            }
            InvalidateTaskbarThemeCache();
            currentStateKey = null;
            UpdateTrayState();
            RefreshCategoryTrayState();
        }
        catch (Exception ex)
        {
            LogError("任务栏重建后恢复托盘图标失败：" + ex.Message);
        }
    }

    private class HotkeyWindow : Form
    {
        private readonly Dictionary<int,string> deviceHotkeys=new Dictionary<int,string>();
        // TaskbarCreated 广播消息 ID（首次取句柄时注册，失败记 0）
        private static int taskbarCreatedMessage = -1;
        private static int TaskbarCreatedMessage
        {
            get
            {
                if (taskbarCreatedMessage < 0)
                {
                    try
                    {
                        taskbarCreatedMessage =
                            RegisterWindowMessage("TaskbarCreated");
                    }
                    catch { taskbarCreatedMessage = 0; }
                }
                return taskbarCreatedMessage;
            }
        }

        public HotkeyWindow()
        {
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            FormBorderStyle = FormBorderStyle.None;
            Opacity = 0;
        }

        // MOD_NOREPEAT(0x4000)：按住不放不连发，与设置窗口内
        // 本地热键的按住防重复口径一致
        public bool RegisterDevice(int id,string deviceId,int modifiers,int key){UnregisterHotKey(Handle,id);deviceHotkeys.Remove(id);if(!RegisterHotKey(Handle,id,(uint)modifiers|0x4000,(uint)key))return false;deviceHotkeys[id]=deviceId;return true;}

        // 注销全部并清 ID->设备映射：只注销不清理时，绑定减少/
        // 改作用域后残留映射会让复用的 ID 指向旧设备
        public void ClearRegistrations()
        {
            if (IsHandleCreated)
                foreach (int id in new List<int>(deviceHotkeys.Keys))
                    UnregisterHotKey(Handle, id);
            deviceHotkeys.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            try
            {
                string deviceId;
                if (m.Msg == 0x0312
                    && deviceHotkeys.TryGetValue(
                        m.WParam.ToInt32(), out deviceId))
                    Program.HandleDeviceHotkey(deviceId);
                else if (TaskbarCreatedMessage != 0
                    && m.Msg == TaskbarCreatedMessage)
                    Program.HandleTaskbarCreated("Explorer 重启");
            }
            catch (Exception ex)
            {
                // 窗口过程异常不能崩托盘：记日志后继续消息循环
                Program.LogError("快捷键窗口消息处理异常："
                    + ex.Message);
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            ClearRegistrations();
            base.Dispose(disposing);
        }
    }

    // ---------- 托盘图标 ----------
    private static NotifyIcon notifyIcon;
    private static Dictionary<string,NotifyIcon> categoryNotifyIcons = new Dictionary<string,NotifyIcon>(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string,Icon> categoryIcons = new Dictionary<string,Icon>(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string,IntPtr> categoryIconHandles = new Dictionary<string,IntPtr>(StringComparer.OrdinalIgnoreCase);
    // 类别图标当前已渲染的「汇总状态/任务栏深浅」键：缓存刷新时
    // 状态没变就不重绘、不换句柄，避免每分钟周期扫描都闪一下图标
    private static Dictionary<string,string> categoryIconStateKeys = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    private static ToolStripMenuItem statusMenuItem;
    private static ToolStripMenuItem enableMenuItem;
    private static ToolStripMenuItem disableMenuItem;
    private static System.Windows.Forms.Timer statusMenuAnimTimer;
    // 托盘周期 Timer 与左键双击等待 Timer 提升为静态字段：
    // ExitTray 才能在退出前停掉它们，不让待触发的左键切换在
    // 图标已释放后又启动一次设备操作
    private static System.Windows.Forms.Timer trayTimer;
    private static System.Windows.Forms.Timer leftClickTimer;
    // 退出进行中标记：第二实例信号、气泡、状态刷新在退出后
    // 一律不再动作，避免 Application.Exit 期间又打开设置窗口
    private static volatile bool trayExiting;
    // 气泡去重（只在 UI 线程读写）：相同标题+正文+图标在上一个
    // 气泡显示窗口内不重复发，自动化抖动/连按快捷键不刷屏
    private static string lastBalloonKey;
    private static int lastBalloonTick;
    private static int lastBalloonWindowMs;
    // 设备操作代次：每次操作释放时递增。类别扫描据此判断
    // 扫描期间是否发生过操作完成，旧扫描结果不覆盖新状态
    private static volatile int deviceOperationGeneration;
    // 当前操作代次（设置页扫描开始时捕获，回填类别缓存时校验）
    public static int DeviceOperationGeneration
    {
        get { return deviceOperationGeneration; }
    }
    private static bool trayOperating; // UI 线程标志：触控板操作中（菜单项禁用）
    private static ContextMenuStrip trayMenu;
    // 菜单 Renderer 深/浅各缓存一个复用：每次打开类别菜单都新建
    // Renderer+ColorTable 且旧的不 Dispose 会累积泄漏
    private static readonly ToolStripProfessionalRenderer menuRendererLight =
        new AnimatedMenuRenderer(new MenuColorTable(true),
            Color.White, Color.FromArgb(238, 240, 243));
    private static readonly ToolStripProfessionalRenderer menuRendererDark =
        new AnimatedMenuRenderer(new MenuColorTable(false),
            Color.FromArgb(44, 46, 50), Color.FromArgb(58, 61, 67));
    // 高对比度：托盘/类别菜单改系统渲染器+系统菜单色，
    // 选中项 Highlight/HighlightText 成对，不自绘低对比底色
    private static readonly ToolStripSystemRenderer menuRendererSystem =
        new ToolStripSystemRenderer();
    private static ToolStripRenderer MenuRenderer(bool light)
    {
        return A11y.HighContrast ? (ToolStripRenderer)menuRendererSystem
            : light ? menuRendererLight : menuRendererDark;
    }
    private static bool? menuIsLight;
    private static bool menuWasHighContrast;
    private static HotkeyWindow hotkeyWindow;
    private static readonly object logLock = new object();
    private static readonly object categoryCacheLock = new object();
    private static Dictionary<string,List<DeviceCandidate>> categoryDeviceCache = new Dictionary<string,List<DeviceCandidate>>(StringComparer.OrdinalIgnoreCase);
    private static bool categoryCacheRefreshRunning;
    private static int lastCategoryScanStartTick; // 上次类别扫描开始时刻（菜单打开节流用）
    private static bool categoryRescanPending; // 扫描中又收到重扫请求，待重跑
    private static string pendingCategoryRescan; // 待重跑时要通知的类别
    public static bool HotkeyRegistered { get; private set; }
    private static Dictionary<string,int> deviceHotkeyIds=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    private static bool hotkeysSuspendedForCapture;
    private static bool startupHotkeyWarned; // 启动已警告快捷键冲突，跳过启动信息气泡
    // 全局操作锁：触控板托盘通道与通用设备通道共用一把，
    // 同一设备（尤其触控板）绝不被两条通道并发操作，也不会连环弹 UAC。
    // 0=空闲 1=触控板操作中 2=通用设备/恢复全部操作中，原子读写。
    // operationState 与全部 pending/当前目标字段统一由 pendingLock
    // 护住：抢锁、入队、释放移交、被拒清队都在同一临界区闭环，
    // 不存在「释放后入队无人执行」或「清队后入队又被执行」的窗口。
    // 锁外只读 operationState 做 busy 判断，故声明 volatile。
    private static volatile int operationState;

    // 是否有设备操作正在执行/排队处理中（设置页换目标触控板、
    // 导入配置前守卫用：操作中途换目标会让计划任务子进程按新
    // 配置识别、操作到非预期设备，导入还会整表替换配置引用）
    public static bool IsOperationInFlight
    {
        get { return operationState != 0; }
    }

    // 配置整表变更守卫（导入配置/切换目标触控板）：原子取得
    // 全局操作锁 + 跨进程操作锁并持有到落盘/换引用完成。
    // 旧口径只在入口查 IsOperationInFlight，文件对话框/确认
    // 弹窗期间新操作可启动，落盘时与在途操作的目标/权限模式
    // 漂移（TOCTOU）。取得失败=正忙，调用方中止且不改配置；
    // 持有期间新触控板请求只排队、通用操作被拒，释放时排队
    // 请求按新配置执行。自动化仲裁须在释放后调用。
    // 同时非阻塞取得 resolveLock 并持有到变更完成：识别在途
    // 时按忙返回（迟到识别会按旧配置改 DeviceId/迁移快捷键
    // 并回写缓存，与整表变更竞态）；持有期间新识别在锁上
    // 等待，变更完成后按新配置识别，不读到半变更状态。
    // 变更路径内部只排队异步刷新、不在 UI 线程同步 Resolve，
    // 清缓存走代次短锁，故持有 resolveLock 不会自死锁。
    private static Mutex configMutationCrossMutex;
    private static bool configMutationResolveHeld;
    public static bool TryBeginConfigMutation()
    {
        if (!TryAcquireOperation(OperationGeneric)) return false;
        Mutex crossMutex;
        if (!TryAcquireCrossProcessOperation(out crossMutex, 0))
        {
            ReleaseOperationAndDrainPending(false);
            return false;
        }
        if (!Monitor.TryEnter(resolveLock, 0))
        {
            ReleaseCrossProcessOperation(crossMutex);
            ReleaseOperationAndDrainPending(false);
            return false;
        }
        configMutationCrossMutex = crossMutex;
        configMutationResolveHeld = true;
        return true;
    }

    public static void EndConfigMutation()
    {
        Mutex crossMutex = configMutationCrossMutex;
        configMutationCrossMutex = null;
        bool resolveHeld = configMutationResolveHeld;
        configMutationResolveHeld = false;
        ReleaseCrossProcessOperation(crossMutex);
        // 先放 resolveLock 再排空排队请求：排队触控板操作与
        // 失效刷新排队的识别都按新配置执行，不被守卫挡住
        if (resolveHeld) Monitor.Exit(resolveLock);
        ReleaseOperationAndDrainPending(false);
    }
    private const int OperationTouchpad = 1;
    private const int OperationGeneric = 2;
    private static readonly object pendingLock = new object();
    private static bool hasPending;           // 操作中收到的下一个请求（只保留最新）
    private static bool pendingTargetEnabled; // 排队请求的显式目标状态（true=开启）
    private static bool pendingToggleDerived; // 排队 toggle 的目标尚未解析（当前操作目标未知）
    private static bool pendingToggleOdd;     // 未解析 toggle 的翻转奇偶（true=奇数次）
    private static string pendingSource = "tray"; // 排队请求的来源（历史记录用）
    private static int pendingPriority;      // 排队优先级：手动 > 自动化
    private static Action<bool> pendingDone; // 排队请求完成回调（设置页设备操作用）
    private static bool pendingBlockedByDenial; // 本轮操作已被拒，后到请求一律丢弃
    private static bool pendingDroppedByDenial; // 有排队请求被拒丢弃，释放时统一提示
    private static readonly List<Action<bool>> pendingDroppedDones =
        new List<Action<bool>>();            // 被拒丢弃请求的回调，释放时通知失败
    private static bool hasOperationTarget;   // 当前触控板操作是否有已知目标
    private static bool operationTargetEnabled; // 当前触控板操作的显式目标状态
    // 自动化 force（设置里刚改选项/导入/切权限模式等明确动作）
    // 被已排队的手动请求仲裁丢弃时记待重跑：队列排空后按最新
    // 物理状态重新仲裁唯一目标。后续手动操作到达即取消该标记
    // （手动意图更新，旧 force 不得在手动执行完后翻回去）；
    // 权限被拒释放时同样清除，绝不紧接着再弹一次 UAC。
    private static volatile bool automationForceRerun;
    private static volatile bool mouseCheckForcePending; // 鼠标检测单飞中收到的 force，待本轮结束重跑
    private static volatile bool mouseCheckApplyPending; // 鼠标限频延后复查单飞中到达，待本轮结束重跑
    private static int mouseCheckApplyEdgeTick; // 待重跑延后复查的边沿时刻（手动优先判定用）
    private static volatile bool powerCheckForcePending; // 电源检测单飞中收到的 force，待本轮结束重跑
    private static bool? powerCheckForceScene;           // 待重跑 force 对应的场景（插电=true）
    private static volatile bool powerCheckRecheckPending; // 电源检测单飞中收到的边沿检测，待本轮结束重跑
    private static volatile bool powerCheckApplyPending;   // 电源限频延后复查单飞中到达，待本轮结束重跑
    private static bool? powerCheckApplyScene;             // 待重跑限频复查对应的场景
    private static int powerCheckApplyEdgeTick;            // 待重跑限频复查的边沿时刻（手动优先判定用）
    private static int powerCheckFlag;                   // 电源检测单飞标志
    // 自动化仲裁单飞：并发仲裁只跑一轮，后到记待重跑，
    // 旧查询不覆盖新边沿基准（lastMousePresent/lastPowerLineStatus）
    private static readonly object arbitrationLock = new object();
    private static bool arbitrationRunning;
    private static bool arbitrationPending;
    private static bool arbitrationPendingManual;
    // 限频延后复查入队失败的待补标记：周期 tick 补查，
    // 边沿基准已更新也不能把最终状态对齐丢掉
    private static volatile bool mouseDeferRecheckPending;
    private static volatile bool powerDeferRecheckPending;
    // 单飞标志与待重跑标记/场景同一把锁，防丢唤醒（同鼠标）
    private static readonly object powerCheckLock = new object();
    // 自动化限频：上次非 force 自动化下发时刻（TickCount），
    // 短时间内反复插拔/电源抖动只延后复查、不连环下发操作
    private static int lastAutomationActionTick;
    private static bool hasAutomationActionTick;
    private const int AutomationMinIntervalMs = 5000;
    // 最近手动操作时刻：自动化边沿确认/限频延后窗口内手动
    // 操作到达时，手动意图更新，自动化提交前据此放弃本轮
    private static int lastManualActionTick;
    private static bool hasManualActionTick;
    // ToggleFromTray 返回状态：启动/已排队/被优先级丢弃/被拒丢弃
    private const int ToggleStarted = 0;
    private const int ToggleQueued = 1;
    private const int ToggleDiscardedByPriority = 2;
    private const int ToggleDiscardedByDenial = 3;
    private const int ToggleDiscardedByExit = 4; // 退出中拒绝入队
    private const int PriorityAutomation = 0;
    private const int PriorityManual = 1;
    private static int scanFailureStreak;     // 周期扫描连续失败次数（指数退避）
    private static string lastResolveLogKey;  // ResolveDevice 上次日志内容（去重）
    private static int uiThreadId;
    private static string currentStateKey;
    // 托盘状态查询序号：异步查询与显式同步刷新可能交错完成，
    // 只应用序号不旧于已应用序号的结果，防旧结果覆盖新状态。
    private static int trayQuerySeq;
    private static int trayAppliedSeq;
    // 托盘查询序号分配锁：三条查询路径都在开始时经此锁分配，
    // 序号顺序=发起顺序，不再有查完才分配的迟到大序号覆盖新状态
    private static readonly object trayQuerySeqLock = new object();
    private static int NextTrayQuerySeq()
    {
        lock (trayQuerySeqLock) return ++trayQuerySeq;
    }
    private static int trayStateRefreshFlag; // 异步刷新单飞标志
    private static readonly object trayQueryLock = new object();
    // ResolveDevice 全入口共用锁：扫描+配置/快捷键迁移副作用+
    // cachedDevice 写入串行化。旧口径只有部分调用方持
    // trayQueryLock，EnsureTouchpadCacheAsync/ToggleCore 等无锁
    // 入口会与周期扫描并发改配置与缓存。锁序恒为
    // trayQueryLock -> resolveLock，Resolve 内部不反取前者。
    private static readonly object resolveLock = new object();
    // 任务栏深浅色缓存：注册表读本身不贵，但空闲每 tick 多处调用
    // （菜单主题+状态键+图标重绘）叠加起来纯属浪费。缓存 60 秒，
    // 主题变化由 SystemEvents.UserPreferenceChanged 立即失效刷新。
    private static bool? taskbarLightCache;
    private static int taskbarLightCacheTick;
    // 主题缓存锁+代次：多线程并发读/失效时旧值不回填覆盖
    // 新失效，AppsUseLightTheme（设置窗）与
    // SystemUsesLightTheme（托盘/任务栏）分开缓存不混用
    private static readonly object themeCacheLock = new object();
    private static int themeCacheGeneration;
    private static bool? appsLightCache;
    private static int appsLightCacheTick;
    private static bool? lastMousePresent;
    // lastMousePresent 的读写锁：周期检测、导入仲裁、设置开关
    // 三条线程都会写，无锁竞态会把已消费的边沿写回去造成误判
    private static readonly object mouseStateLock = new object();
    // 电源场景：上次已知的电源线状态（null=尚未记录）。事件与轮询
    // 共用 powerSceneLock 串行比较+更新，同一变化只触发一次；
    // Unknown 不更新，避免状态抖动被误判为插拔变化。
    private static PowerLineStatus? lastPowerLineStatus;
    private static readonly object powerSceneLock = new object();
    private static volatile DeviceCandidate cachedDevice;
    // 触控板缓存代次：清缓存只递增代次+置空（短锁，无 IO），
    // UI 线程永不等待在途 Resolve 的全量扫描；迟到识别结果
    // 写缓存前校验代次，已失效的结果不回填旧目标
    private static int cachedDeviceGeneration;
    private static readonly object cachedDeviceLock = new object();
    private static int CachedDeviceGenerationSnapshot()
    {
        lock (cachedDeviceLock) return cachedDeviceGeneration;
    }
    private static IntPtr currentIconHandle;
    private static int ticksSinceScan;

    // 来源优先级：手动（托盘/快捷键/设置页/CLI）> 自动化
    // （外接鼠标/电源场景/开机默认）。自动化 force（用户刚在
    // 设置里改选项/导入配置/切权限模式）是明确动作，调用方
    // 按手动优先级传入；周期/事件边沿检测为自动化优先级。
    private static int SourcePriority(string source)
    {
        return source == "automouse" || source == "powerscene"
            || source == "startup"
            ? PriorityAutomation : PriorityManual;
    }

    // 自动化内部等级（纯逻辑）：与导入仲裁同一口径——外接鼠标
    // 在场禁用（物理约束最强）> 电源场景规则 > 开机默认 >
    // 外接鼠标不在场恢复。排队槽位只有一个，异源自动化相撞时
    // 按等级定唯一目标，不按到达先后让弱约束覆盖强约束。
    private static int AutomationRank(string source, bool targetEnabled)
    {
        if (source == "automouse") return targetEnabled ? 0 : 30;
        if (source == "powerscene") return 20;
        if (source == "startup") return 10;
        return -1;
    }

    // 排队槽位替换判定（纯逻辑）：新请求能否覆盖已排队请求。
    // 优先级不同：高者胜（手动覆盖自动化、自动化不覆盖手动）。
    // 同为手动级（含自动化 force）：最新意图胜——force 排队后
    // 用户再手动操作，手动是更新的意图，不得被 force 挡下丢弃；
    // 反之 force 在手动之后到达也覆盖手动排队。
    // 同为自动化级：同源最新边沿胜（插了又拔以拔为准，哪怕
    // 等级变低）；异源按 AutomationRank 定唯一目标，低等级
    // 边沿被丢弃（其物理状态由执行前复验兜底对齐）。
    private static bool ShouldReplacePending(
        int newPriority, string newSource, bool newTargetEnabled,
        int pendingPriority, string pendingSource,
        bool pendingTargetEnabled)
    {
        if (newPriority != pendingPriority)
            return newPriority > pendingPriority;
        if (newPriority == PriorityManual) return true;
        if (newSource == pendingSource) return true;
        return AutomationRank(newSource, newTargetEnabled)
            > AutomationRank(pendingSource, pendingTargetEnabled);
    }

    // 两项自动化仲裁唯一目标（纯逻辑，导入/切权限/force 待
    // 重跑共用）：鼠标在场禁用 > 电源规则 > 鼠标不在场恢复。
    // rule 为当前场景规则 keep/enable/disable，null 表示电源
    // 状态未知或无规则。无任何目标返回 null。
    private static bool? ResolveAutomationTarget(
        bool mouseKnown, bool mousePresent, string rule,
        out string source)
    {
        if (mouseKnown && mousePresent)
        { source = "automouse"; return false; }
        if (rule == "enable" || rule == "disable")
        { source = "powerscene"; return rule == "enable"; }
        if (mouseKnown && !mousePresent)
        { source = "automouse"; return true; }
        source = null;
        return null;
    }

    // 自动化执行前复验（纯逻辑）：排队/等待跨进程锁期间物理
    // 状态可能已变（插了又拔、电源又切回、选项被关掉），下发
    // 前按最新状态确认目标仍成立，不成立则跳过不操作，避免
    // 过期自动化把手动/更新边沿的结果翻回去。异源强约束同样
    // 在此兜底：鼠标在场时电源/开机开启不执行，电源规则关闭
    // 时鼠标拔出恢复不执行。鼠标状态查不到（mouseKnown=false）
    // 时不因未知丢弃自动化本身的目标（设备操作仍实际验证）。
    private static bool AutomationTargetStillValid(
        string source, bool targetEnabled,
        bool autoMouseEnabled, bool mouseKnown, bool mousePresent,
        bool powerKnown, string currentPowerRule,
        string startupState)
    {
        if (source == "automouse")
        {
            if (!autoMouseEnabled) return false;
            if (mouseKnown && mousePresent == targetEnabled)
                return false; // 在场应禁用、不在场应恢复，目标已过期
            if (targetEnabled && currentPowerRule == "disable")
                return false; // 电源规则关闭强于鼠标拔出恢复
            return true;
        }
        if (source == "powerscene")
        {
            if (!powerKnown) return false;
            if (currentPowerRule != (targetEnabled ? "enable" : "disable"))
                return false; // 规则已改/场景已切，目标已过期
            if (targetEnabled && autoMouseEnabled
                && mouseKnown && mousePresent)
                return false; // 鼠标在场禁用强于电源开启
            return true;
        }
        if (source == "startup")
        {
            if (startupState != (targetEnabled ? "enable" : "disable"))
                return false; // 开机默认设置已被改掉
            if (targetEnabled && autoMouseEnabled
                && mouseKnown && mousePresent)
                return false; // 鼠标在场禁用强于开机开启
            return true;
        }
        return true; // 手动来源不复验，意图即目标
    }

    // 自动化限频判定（纯逻辑）：距上次非 force 自动化下发
    // 不足最小间隔时返回需延后的毫秒数，调用方延后复查最新
    // 状态再决定（不丢弃最终状态）；force/手动返回 0 立即执行。
    // TickCount 回绕用无符号差值处理。
    private static int AutomationJitterDelayMs(
        bool hasLast, int lastTick, int nowTick, bool force)
    {
        if (force || !hasLast) return 0;
        int elapsed = unchecked(nowTick - lastTick);
        if (elapsed < 0 || elapsed >= AutomationMinIntervalMs) return 0;
        return AutomationMinIntervalMs - elapsed;
    }

    // 记一次非 force 自动化下发时刻（限频基准）
    private static void StampAutomationAction()
    {
        lock (pendingLock)
        {
            lastAutomationActionTick = Environment.TickCount;
            hasAutomationActionTick = true;
        }
    }

    // 非 force 自动化是否需限频延后；需延后返回延后毫秒数
    private static int AutomationDeferMs()
    {
        lock (pendingLock)
            return AutomationJitterDelayMs(hasAutomationActionTick,
                lastAutomationActionTick, Environment.TickCount, false);
    }

    // 手动操作是否发生在自动化边沿之后（纯逻辑，TickCount
    // 回绕用无符号差值）：是则手动意图更新，自动化应放弃
    private static bool ManualAfterEdge(bool hasManual,
        int manualTick, int edgeTick)
    {
        if (!hasManual) return false;
        return unchecked(manualTick - edgeTick) > 0;
    }

    private static void StampManualAction()
    {
        lock (pendingLock)
        {
            lastManualActionTick = Environment.TickCount;
            hasManualActionTick = true;
        }
    }

    private static bool ManualSupersedesEdge(int edgeTick)
    {
        lock (pendingLock)
            return ManualAfterEdge(hasManualActionTick,
                lastManualActionTick, edgeTick);
    }

    // 登记当前触控板操作目标（调用方已持 pendingLock）：显式目标
    // 直接登记；toggle 的目标由后台 ToggleCore 按新鲜状态决定，
    // 登记前保持未知——拿最近已知状态估目标时，状态已漂移会让
    // 忙时连按的排队目标算反（奇偶错误）。未知期间排队的 toggle
    // 以奇偶形式保存，ToggleCore 定目标时再解析为显式目标。
    private static void RegisterOperationTargetLocked(bool? enabled)
    {
        if (enabled.HasValue)
        {
            operationTargetEnabled = enabled.Value;
            hasOperationTarget = true;
        }
        else hasOperationTarget = false;
    }

    // ToggleCore 按新鲜状态定目标后调用：登记当前目标，并把
    // 未解析的排队 toggle 按奇偶解析为显式目标（奇数次=翻当前
    // 目标，偶数次=回到当前目标对应的原状态；当前操作失败时
    // 显式目标仍是原状态，排队操作执行即无变化，不误翻）
    private static void ResolvePendingToggleTarget(bool currentTargetEnabled)
    {
        lock (pendingLock)
        {
            operationTargetEnabled = currentTargetEnabled;
            hasOperationTarget = true;
            if (hasPending && pendingToggleDerived)
            {
                pendingTargetEnabled = pendingToggleOdd
                    ? !currentTargetEnabled : currentTargetEnabled;
                pendingToggleDerived = false;
                pendingToggleOdd = false;
            }
        }
    }

    // 清空排队槽位（调用方已持 pendingLock；回调由调用方在锁外通知）
    private static void ClearPendingLocked()
    {
        hasPending = false;
        pendingToggleDerived = false;
        pendingToggleOdd = false;
        pendingSource = "tray";
        pendingPriority = PriorityAutomation;
        pendingDone = null;
    }

    // 完成回调统一入口：回调异常只记日志，绝不打断操作锁释放
    private static void InvokeDone(Action<bool> done, bool success)
    {
        if (done == null) return;
        try { done(success); }
        catch (Exception ex) { LogError("设备操作完成回调异常：" + ex.Message); }
    }

    // 启动后台线程：Thread.Start 抛异常（资源耗尽等）时记
    // 日志返回 false。持有操作锁/单飞标志的调用方必须据此
    // 回滚释放，否则锁与标志永久卡死、后续操作全部被拒
    internal static bool TryStartThread(Thread worker, string context)
    {
        try { worker.Start(); return true; }
        catch (Exception ex)
        {
            LogError(context + "线程启动失败：" + ex.Message);
            return false;
        }
    }

    // 投递线程池工作项：QueueUserWorkItem 返回 false 或抛
    // 异常时记日志返回 false，调用方复位单飞标志并通知回调
    internal static bool TryQueueWorkItem(WaitCallback callback,
        string context)
    {
        try
        {
            if (ThreadPool.QueueUserWorkItem(callback)) return true;
            LogError(context + "投递线程池失败");
            return false;
        }
        catch (Exception ex)
        {
            LogError(context + "投递线程池失败：" + ex.Message);
            return false;
        }
    }

    // 尝试取得全局操作锁，owner 为 OperationTouchpad/OperationGeneric。
    // 与入队/释放共用 pendingLock 临界区：要么在释放前看到 busy 被拒，
    // 要么在释放后看到空闲直接抢到，不存在中间窗口。
    private static bool TryAcquireOperation(int owner)
    {
        lock (pendingLock)
        {
            // 退出标记与抢锁同临界区：ExitTray 置位后任何新操作
            // 都抢不到锁，不会在清理期间又启动设备操作
            if (trayExiting || operationState != 0) return false;
            operationState = owner;
            if (owner == OperationGeneric)
            {
                hasOperationTarget = false;
                // 通用通道都是手动操作（恢复全部/设置页/快捷键）：
                // 手动意图更新，取消旧的自动化 force 待重跑，
                // 不在手动执行完后把状态翻回去
                automationForceRerun = false;
            }
            return true;
        }
    }

    // 跨进程操作锁（命名 Mutex）：托盘/独立设置/CLI 共用一把，
    // 设备操作在进程间也串行，绝不静默并发。管理员子进程与计划
    // 任务子进程（--do-*/--device-*）是持锁父进程派生的执行体，
    // 不再抢这把锁，否则父子互等死锁；但内部入口本身只接受
    // 管理员进程直调（见 Main），普通进程不能绕过持锁父进程
    // 直接下发设备操作。ACL 只放行当前用户/管理员组/SYSTEM，
    // 同会话其它用户不能抢占此锁长期阻塞操作；被抢占拒绝时
    // 按取得失败处理，操作不执行（失败关闭）。
    private static bool TryAcquireCrossProcessOperation(
        out Mutex mutex, int timeoutMs)
    {
        mutex = null;
        try
        {
            bool createdNew;
            mutex = Program.CreateRestrictedMutex(
                "DevicePilotOperationMutex", false, out createdNew);
            bool acquired;
            try { acquired = mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                mutex.Dispose();
                mutex = null;
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            LogError("跨进程操作锁取得失败：" + ex.Message);
            if (mutex != null) try { mutex.Dispose(); } catch { }
            mutex = null;
            return false;
        }
    }

    private static void ReleaseCrossProcessOperation(Mutex mutex)
    {
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); } catch { }
        try { mutex.Dispose(); } catch { }
    }

    // CLI 抢跨进程操作锁：拿不到立即明确报错（调用方退出码 1），
    // 托盘长操作持锁期间 CLI 报错是预期行为，不排队、不并发。
    private static bool TryAcquireCliOperation(out Mutex mutex)
    {
        if (TryAcquireCrossProcessOperation(out mutex, 0)) return true;
        ConsoleWrite("操作未执行：另一个 DevicePilot 进程正在操作设备，"
            + "请稍候再试。");
        LogWarn("命令行操作未执行：跨进程操作锁被占用");
        return false;
    }

    // 释放全局操作锁并处理排队中的触控板请求，全部在 pendingLock
    // 临界区内闭环：清当前目标、被拒清队、移交排队请求并登记其
    // 目标、或置空闲，原子完成。permissionDenied=true 时排队请求
    // 一律丢弃并统一提示，绝不紧接着再弹一次 UAC；拒绝之后才
    // 入队的请求已在入队处被丢弃标记，这里一并提示。返回是否
    // 已启动排队操作。调用方绝不能在持有 pendingLock 时调用。
    private static bool ReleaseOperationAndDrainPending()
    {
        return ReleaseOperationAndDrainPending(false);
    }

    private static bool ReleaseOperationAndDrainPending(bool permissionDenied)
    {
        // 循环而非递归排空：移交排队操作时 worker 线程启动
        // 失败，要回滚到释放逻辑继续排空新排队/自动化待重跑，
        // 递归调用会在连环启动失败时叠栈，循环则恒定深度。
        // 全部完成回调（被拒丢弃/偶数 toggle 空操作/启动失败）
        // 收集后在排空结束、锁已释放或移交完成后统一通知，
        // 恰好一次；回调里再发起操作不会被本轮锁挡住。
        List<Action<bool>> callbackDones = new List<Action<bool>>();
        List<bool> callbackResults = new List<bool>();
        bool startedPending = false;
        while (true)
        {
            bool runPending = false;
            bool? nextEnabled = null;
            string nextSource = "tray";
            Action<bool> nextDone = null;
            bool dropped = false;
            bool rerunAutomation = false;
            lock (pendingLock)
            {
                hasOperationTarget = false;
                // 操作完成代次在 pendingLock 内、置空闲/移交前
                // 递增：类别扫描捕获代次与回填校验同此串行，
                // 不存在「状态已空闲、代次还没变」的窗口让
                // 扫描期间的旧结果误判为新鲜（见类别缓存守卫）
                deviceOperationGeneration++;
                if (permissionDenied && hasPending)
                {
                    dropped = true;
                    if (pendingDone != null)
                    {
                        callbackDones.Add(pendingDone);
                        callbackResults.Add(false);
                    }
                    ClearPendingLocked();
                }
                if (pendingDroppedByDenial)
                {
                    dropped = true;
                    foreach (Action<bool> done in pendingDroppedDones)
                    {
                        callbackDones.Add(done);
                        callbackResults.Add(false);
                    }
                    pendingDroppedDones.Clear();
                    pendingDroppedByDenial = false;
                }
                pendingBlockedByDenial = false;
                if (hasPending && pendingToggleDerived && !pendingToggleOdd)
                {
                    // 通用操作/状态未知期间偶数次 toggle：净效果
                    // 为不变，不再下发操作（不弹 UAC），回调成功
                    if (pendingDone != null)
                    {
                        callbackDones.Add(pendingDone);
                        callbackResults.Add(true);
                    }
                    ClearPendingLocked();
                }
                if (hasPending)
                {
                    // 锁不真正释放：所有权直接移交排队操作并登记
                    // 目标，避免释放与重新取得之间被新请求插队。
                    // 未解析的奇数次 toggle 以 null 移交，由
                    // ToggleCore 按操作后的新鲜状态翻转一次
                    runPending = true;
                    nextEnabled = pendingToggleDerived
                        ? (bool?)null : pendingTargetEnabled;
                    nextSource = pendingSource;
                    nextDone = pendingDone;
                    ClearPendingLocked();
                    operationState = OperationTouchpad;
                    if (nextEnabled.HasValue)
                    {
                        operationTargetEnabled = nextEnabled.Value;
                        hasOperationTarget = true;
                    }
                }
                else
                {
                    operationState = 0;
                    if (automationForceRerun)
                    {
                        automationForceRerun = false;
                        // 权限被拒后不重跑 force：重跑会紧接着再
                        // 弹一次 UAC，与被拒清队口径矛盾，直接放弃
                        rerunAutomation = !permissionDenied;
                    }
                }
            }
            if (dropped)
                ShowBalloon(4000,
                    I18n.T("权限被拒绝，排队的操作已取消，不会再次弹出 UAC。"),
                    ToolTipIcon.Warning);
            if (runPending && !trayExiting)
            {
                if (StartToggleWorker(nextEnabled, nextSource, nextDone))
                {
                    startedPending = true;
                    break;
                }
                // 移交的 worker 没起来：操作锁仍归本轮所有，
                // 回调按失败收集，循环回释放逻辑排空期间新到
                // 的排队请求/自动化待重跑，不递归、不卡锁。
                // 启动失败不是权限被拒，后续请求照常处理
                if (nextDone != null)
                {
                    callbackDones.Add(nextDone);
                    callbackResults.Add(false);
                }
                permissionDenied = false;
                continue;
            }
            if (runPending)
            {
                // 退出中：排队操作不启动，回调失败并置空闲，
                // 不留 operationState 卡死挡住退出判定
                lock (pendingLock) operationState = 0;
                if (nextDone != null)
                {
                    callbackDones.Add(nextDone);
                    callbackResults.Add(false);
                }
            }
            else if (rerunAutomation && !trayExiting)
                // force 待重跑：按最新物理状态重新仲裁唯一目标
                // （鼠标/电源都算，不只复查鼠标一项）
                ApplyAutomationArbitration(true);
            // 操作已完全空闲时排空被操作挡住的类别重扫请求；
            // 已移交排队操作时等下一次释放，不并发扫描改缓存
            if (!trayExiting) DrainPendingCategoryRescan();
            break;
        }
        for (int i = 0; i < callbackDones.Count; i++)
            InvokeDone(callbackDones[i], callbackResults[i]);
        return startedPending;
    }

    // 权限被拒绝时调用：清掉排队请求并封锁本轮后续入队，
    // 与释放同临界区原子化——拒绝后、释放前入队的请求在入队处
    // 直接丢弃并标记，释放时统一提示，不连环弹 UAC。
    private static void ClearPendingTouchpadRequest()
    {
        lock (pendingLock)
        {
            pendingBlockedByDenial = true;
            if (hasPending)
            {
                pendingDroppedByDenial = true;
                if (pendingDone != null
                    && pendingDroppedDones.Count < 64)
                    pendingDroppedDones.Add(pendingDone);
                // 超限时丢弃该回调登记：排队槽位只有一个，
                // 实际至多一条，不会真溢出，仅作有界兜底
                ClearPendingLocked();
            }
        }
    }

    // 单实例 mutex / 打开设置信号事件 ACL 与跨进程操作锁同一
    // 口径（当前用户/管理员组/SYSTEM）：已有实例以管理员身份
    // 运行时，同用户普通权限的第二实例仍能打开/发信号；同会话
    // 其它用户不能抢占单实例名让托盘起不来，也不能伪造信号。
    // 名字不带 Global\ 前缀，仍限本会话。被抢占拒绝时抛
    // UnauthorizedAccessException，调用方失败关闭并留日志。
    private static Mutex CreateSingleInstanceMutex(out bool createdNew)
    {
        return CreateRestrictedMutex("DellG15TouchpadTrayExe",
            true, out createdNew);
    }

    private static EventWaitHandle CreateShowSettingsEvent()
    {
        bool createdNew;
        return CreateRestrictedEvent("DevicePilotShowSettings",
            out createdNew);
    }

    // 第二实例「打开设置」信号监听循环（托盘/独立设置共用）：
    // 事件创建失败（同名对象被抢占/权限异常）时退避重试，
    // 不让监听线程一次失败就永久失效、后续双击毫无反应；
    // 退出中停止重试。重试间隔 5 秒，空闲开销可忽略。
    private static void RunShowSettingsSignalLoop()
    {
        bool warned = false;
        while (!trayExiting)
        {
            try
            {
                using (EventWaitHandle signal = CreateShowSettingsEvent())
                {
                    warned = false;
                    while (!trayExiting && signal.WaitOne())
                        UiPost(delegate
                        {
                            if (!trayExiting)
                                SettingsForm.ShowSingleton();
                        });
                }
                return;
            }
            catch (Exception ex)
            {
                if (trayExiting) return;
                if (!warned)
                {
                    warned = true;
                    LogWarn("打开设置信号监听异常，退避重试中："
                        + ex.Message);
                }
                Thread.Sleep(5000);
            }
        }
    }

    private static bool SignalExistingInstance()
    {
        try
        {
            using (EventWaitHandle signal = EventWaitHandle.OpenExisting("DevicePilotShowSettings"))
            { signal.Set(); return true; }
        } catch { return false; }
    }

    // 已有实例刚占单实例 mutex、信号事件可能还没建好：稍等重试
    private static bool SignalExistingInstanceWithRetry()
    {
        for (int i = 0; i < 20; i++)
        {
            if (SignalExistingInstance()) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    // 独立 --settings 进程（无托盘时）：与托盘共用单实例 mutex
    // 与「打开设置」信号事件。已有托盘/独立设置在运行时发信号
    // 让它把设置窗带到前台后退出，绝不双进程各开一份配置互覆；
    // 抢到单实例才真正开窗，并监听信号供后续 --settings/托盘
    // 启动请求唤起。uiThreadId 在任何后台线程启动前赋值，
    // UiPost 无托盘句柄时回退 SettingsForm.BeginInvoke。
    private static int RunStandaloneSettings()
    {
        if (SignalExistingInstance()) return 0;
        bool createdNew;
        Mutex mutex = null;
        try { mutex = CreateSingleInstanceMutex(out createdNew); }
        catch { createdNew = false; }
        if (!createdNew)
        {
            bool signaled = SignalExistingInstanceWithRetry();
            if (!signaled)
                LogWarn("独立设置未启动：已有 DevicePilot 实例在运行，但信号未送达");
            if (mutex != null) mutex.Dispose();
            return 0;
        }
        using (mutex)
        {
            StandaloneSettings = true;
            Log("程序启动（独立设置，版本 " + CurrentVersion + "）");
            uiThreadId = Thread.CurrentThread.ManagedThreadId;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // UI 未处理异常由 Main 的全局兜底统一记录不退出
            Thread signalThread = new Thread(RunShowSettingsSignalLoop);
            signalThread.IsBackground = true;
            TryStartThread(signalThread, "打开设置信号监听");
            SettingsForm.ShowSingleton();
            ShowCorruptConfigWarningIfAny();
            Application.Run();
            Log("程序退出（独立设置）");
            try { mutex.ReleaseMutex(); } catch { }
            return 0;
        }
    }

    // 是否有托盘进程的快捷键窗口（独立设置进程为 false）：
    // 快捷键注册反馈、类别图标开关等据此区分「需托盘」状态
    public static bool HasTrayHotkeyWindow
    {
        get { return hotkeyWindow != null; }
    }

    private static int RunTray(bool showSettings)
    {
        bool createdNew;
        using (Mutex mutex = CreateSingleInstanceMutex(out createdNew))
        {
            if (!createdNew)
            {
                // 已有实例（托盘或独立设置）：手动启动只发信号让它
                // 打开设置；--silent 重复启动静默退出，不抢设置窗口。
                // 信号送不到要留日志，不能让用户双击了毫无反应
                // 还无从排查（已有实例刚退出/权限不一致等）。
                if (showSettings && !SignalExistingInstanceWithRetry())
                    LogWarn("托盘未启动：已有 DevicePilot 实例在运行，"
                        + "但打开设置信号未送达");
                return 0;
            }
            // 性能（冷启动）：托盘图标+菜单+快捷键先就绪再进消息循环，
            // 设备扫描（WMI 全量）、开机默认状态、自启命令修复、启动
            // 日志等慢活全部放后台（见下方 StartTrayBackgroundInit）。
            // 原先 Application.Run 前在 UI 线程连做 3 次 ResolveDevice
            // 全量扫描 + 多次状态查询，图标迟迟不出现/点了没反应。
            // uiThreadId 必须在任何后台线程启动前赋值，否则 UiPost 会误判线程
            uiThreadId = Thread.CurrentThread.ManagedThreadId;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // UI 未处理异常由 Main 的全局兜底统一记录不崩托盘
            // HotkeyWindow 从不 Show，句柄不会自动创建；UiPost 靠它的句柄
            // 把气泡/状态刷新/第二实例开设置投递回 UI 线程。必须在启动
            // 后台线程前创建并立即强制取 Handle 创建句柄，否则没有全局
            // 快捷键（HotkeyEnabled=0 或无全局绑定）时句柄永不创建，
            // 所有 UiPost 都会被丢弃。
            hotkeyWindow = new HotkeyWindow();
            if (hotkeyWindow.Handle == IntPtr.Zero)
                LogError("快捷键窗口句柄创建失败，气泡与状态刷新可能丢失");
            // 监听第二实例的“打开设置”信号
            Thread signalThread = new Thread(RunShowSettingsSignalLoop);
            signalThread.IsBackground = true;
            TryStartThread(signalThread, "打开设置信号监听");

            notifyIcon = new NotifyIcon();
            // 先给占位图标（状态未知问号）与文字，Visible 时不空白；
            // 后台查到真实状态后 ApplyTrayState 换正式图标
            IntPtr placeholderHandle;
            notifyIcon.Icon = NewStateIcon(-1, out placeholderHandle);
            currentIconHandle = placeholderHandle;
            notifyIcon.Text = SafeTrayText(I18n.T("触控板状态：检测中"));
            BuildMenu();
            InitializeCategoryTrayIcons();

            leftClickTimer = new System.Windows.Forms.Timer();
            leftClickTimer.Interval = SystemInformation.DoubleClickTime;
            leftClickTimer.Tick += delegate
            {
                leftClickTimer.Stop();
                if (!trayExiting) ToggleFromTray(null);
            };
            // 点气泡打开设置：通知本身只报状态，点进去能直接处理
            notifyIcon.BalloonTipClicked += delegate
            {
                if (!trayExiting) SettingsForm.ShowSingleton();
            };
            notifyIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                MouseButtons toggleButton = Config.ClickButton == "left"
                    ? MouseButtons.Left : MouseButtons.Middle;
                if (e.Button == toggleButton)
                {
                    // 左键切换时延迟一个双击间隔，双击开设置不会先翻转两次
                    if (e.Button == MouseButtons.Left) { leftClickTimer.Stop(); leftClickTimer.Start(); }
                    else ToggleFromTray(null);
                }
                else if (e.Button == MouseButtons.Left) SettingsForm.ShowSingleton();
            };
            notifyIcon.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) { leftClickTimer.Stop(); SettingsForm.ShowSingleton(); }
            };

            notifyIcon.Visible = Config.ShowTrayIcon;
            // 快捷键只依赖配置绑定，先注册保证响应；旧版绑定迁移
            // （EnsureLegacyTouchpadHotkey）在后台 Resolve 后再补注册一次
            RefreshDeviceHotkeys();
            // 开机自启走 --silent 后台静默启动；手动双击或刚安装完则弹出设置窗口
            if (showSettings) SettingsForm.ShowSingleton();

            trayTimer = new System.Windows.Forms.Timer();
            trayTimer.Interval = 4000;
            int tickCount = 0;
            int lastMouseTick = 0, lastPowerTick = 0, lastCategoryTick = 0;
            trayTimer.Tick += delegate
            {
              try
              {
                // busy 时也刷新主题和图标状态（操作可能长达一分钟，
                // 图标不能一直停在旧状态）；只跳过会与操作冲突的
                // 外接鼠标检测与类别全量扫描。状态查询走异步版：
                // WMI 在后台查、UI 只应用结果，不堵快捷键/点击；
                // 主题读走 60 秒缓存+变化事件，tick 本身近乎零成本。
                if (trayExiting) return;
                bool busy = operationState != 0;
                ApplyMenuTheme();
                UpdateTrayStateAsync();
                tickCount++;
                if (busy) return;
                // 到期即执行（外接鼠标/电源约 12 秒、类别约 60 秒）：
                // 操作忙错过到期点时，空闲后下一 tick 立即补跑，
                // 不像取模判断那样再等一整个周期
                if (tickCount - lastMouseTick >= 3)
                { lastMouseTick = tickCount; CheckExternalMouseAsync(false, false); }
                if (tickCount - lastPowerTick >= 3)
                { lastPowerTick = tickCount; CheckPowerSceneAsync(false, null, false); }
                // 限频延后复查曾入队失败：tick 补查对齐最终状态
                // （applyNow 按当前物理状态执行，不依赖边沿基准）
                if (mouseDeferRecheckPending)
                {
                    mouseDeferRecheckPending = false;
                    CheckExternalMouseAsync(true, false);
                }
                if (powerDeferRecheckPending)
                {
                    powerDeferRecheckPending = false;
                    CheckPowerSceneAsync(true, null, false);
                }
                if (tickCount - lastCategoryTick >= 15)
                { lastCategoryTick = tickCount; RefreshCategoryDeviceCacheAsync(null); }
              }
              catch (Exception ex)
              {
                  // 周期刷新单轮异常只记日志，Timer 继续下一轮，
                  // 不让一次抖动停掉全部周期检测
                  LogError("托盘周期刷新异常（下个周期重试）："
                      + ex.Message);
              }
            };
            trayTimer.Start();
            // 启动即记录当前电源状态：之后的变化才算「真变化」触发，
            // 启动本身不按电源场景动作（开机状态归 StartupState 管）
            try
            {
                PowerLineStatus initial = SystemInformation.PowerStatus.PowerLineStatus;
                if (initial != PowerLineStatus.Unknown)
                    lock (powerSceneLock) lastPowerLineStatus = initial;
            }
            catch { }
            PowerModeChangedEventHandler powerModeHandler =
                delegate(object sender, PowerModeChangedEventArgs e)
            {
              try
              {
                // StatusChange 含电量百分比等无关变化，CheckPowerScene
                // 内按 PowerLineStatus 真变化过滤，不重复触发
                if (e.Mode == PowerModes.StatusChange)
                    CheckPowerSceneAsync(false, null, false);
                if (e.Mode == PowerModes.Resume)
                {
                    Log("系统从睡眠唤醒，重新检测设备状态");
                    UiPost(delegate
                    {
                        InvalidateTaskbarThemeCache();
                        currentStateKey = null;
                        ClearCachedDevice();
                        UpdateTrayStateAsync();
                        int registeredBefore = RegisteredHotkeyCount;
                        ReregisterHotkey();
                        if (Config.HotkeyEnabled && registeredBefore > 0
                            && RegisteredHotkeyCount == 0
                            && EnabledGlobalHotkeyCount() > 0)
                            ShowBalloon(4000,
                                I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),
                                ToolTipIcon.Warning);
                        CheckPowerSceneAsync(false, null, false);
                        // 睡眠期间鼠标插拔同样是边沿：立即复查，
                        // 不等周期检测；无边沿时不动作，不覆盖
                        // 睡前手动状态
                        CheckExternalMouseAsync(false, false);
                        // 睡眠期间 Explorer 可能已重启：顺带断言
                        // 托盘图标，不等 TaskbarCreated 广播
                        HandleTaskbarCreated("睡眠唤醒");
                    });
                }
              }
              catch (Exception ex)
              {
                  LogError("电源模式变化处理异常：" + ex.Message);
              }
            };

            SystemEvents.PowerModeChanged += powerModeHandler;
            UserPreferenceChangedEventHandler preferenceHandler = delegate
            {
                try
                {
                    InvalidateTaskbarThemeCache();
                    UiPost(delegate
                    {
                        if (trayExiting) return;
                        ApplyMenuTheme(); UpdateTrayStateAsync();
                    });
                }
                catch (Exception ex)
                {
                    LogError("系统偏好变化处理异常：" + ex.Message);
                }
            };
            SystemEvents.UserPreferenceChanged += preferenceHandler;

            StartTrayBackgroundInit(showSettings);
            Application.Run();
            // 退出清理：停 Timer、退订系统事件、显式释放单实例
            // mutex（只 Dispose 不 Release 会让紧接着启动的实例
            // 误判已有实例在运行）
            if (trayTimer != null) { trayTimer.Stop(); trayTimer.Dispose(); trayTimer = null; }
            if (leftClickTimer != null) { leftClickTimer.Stop(); leftClickTimer.Dispose(); leftClickTimer = null; }
            SystemEvents.PowerModeChanged -= powerModeHandler;
            SystemEvents.UserPreferenceChanged -= preferenceHandler;
            Log("程序退出（不改变触控板状态）");
            try { mutex.ReleaseMutex(); } catch { }
            return 0;
        }
    }

    // 启动慢活后台初始化：托盘图标/菜单/快捷键已就绪、消息循环
    // 即将运行后才执行。只做一次 ResolveDevice 全量扫描（原先启动
    // 路径连做 3 次），结果同时供图标状态、开机默认状态与启动
    // 气泡复用；自启命令修复与启动日志（注册表/文件 IO）也放这里，
    // 不挡图标出现。失败只记日志，周期刷新会继续重试识别。
    private static void StartTrayBackgroundInit(bool showSettings)
    {
        int seq = NextTrayQuerySeq();
        TryQueueWorkItem(delegate
        {
            try
            {
                EnsureSilentAutostartCommand();
                ShowCorruptConfigWarningIfAny();
                Log("程序启动（版本 " + CurrentVersion + "，"
                    + (showSettings ? "托盘+设置" : "静默托盘")
                    + "，普通权限=" + !IsAdmin()
                    + "，触控板快捷键=" + Config.TouchpadHotkeyText() + "）");
                string error;
                DeviceCandidate device;
                lock (trayQueryLock)
                    device = ResolveDevice(out error);
                int code = device == null ? -1 : GetDeviceCode(device.Id);
                UiPost(delegate
                {
                    // Resolve 可能刚完成旧版快捷键绑定迁移，补注册一次
                    RefreshDeviceHotkeys();
                    ApplyTrayState(device, code, seq);
                    // 配置里重复组合/被其它程序占用导致部分绑定
                    // 未注册：启动时明确警告，不让冲突静默失效；
                    // 警告气泡优先，后面的启动信息气泡据此跳过
                    if (Config.HotkeyEnabled
                        && EnabledGlobalHotkeyCount()
                            > RegisteredHotkeyCount)
                    {
                        startupHotkeyWarned = true;
                        List<string> duplicates =
                            FindDuplicateHotkeyCombos(Config);
                        ShowBalloon(6000, duplicates.Count > 0
                            ? String.Format(I18n.T(
                                "⚠ 配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。"),
                                String.Join("、", duplicates.ToArray()))
                            : I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),
                            ToolTipIcon.Warning);
                    }
                });
                ApplyStartupState(device, error);
                // 重读最新状态：开机默认状态可能刚把触控板开启/
                // 关闭，拿执行前的旧状态发气泡会误报。进程被杀
                // 后重启且触控板处于禁用时，这条恢复提示是用户
                // 找回触控板的主要入口，不能被快捷键警告吞掉。
                int freshCode = device == null ? -1
                    : GetDeviceCode(device.Id);
                bool anyTrayIcon = Config.ShowTrayIcon
                    || Config.ShowMouseTrayIcon
                    || Config.ShowMicrophoneTrayIcon
                    || Config.ShowSpeakerTrayIcon
                    || Config.ShowCameraTrayIcon;
                if (anyTrayIcon)
                {
                    bool leftClick = Config.ClickButton == "left";
                    bool disabled = device != null && freshCode == 22;
                    bool deviceMissing = device == null;
                    string resolveError = error;
                    int balloonCode = freshCode;
                    UiPost(delegate
                    {
                        // 开机默认操作还在进行：完成气泡会报最终
                        // 结果，这里不发可能过期的状态提示
                        if (operationState != 0) return;
                        if (ChooseBalloonIcon(null) == null) return;
                        if (disabled && !Config.ShowTrayIcon)
                        {
                            // 主图标隐藏：点击切换无从谈起，提示
                            // 经类别图标发出，指向设置/恢复全部
                            ShowBalloon(6000,
                                I18n.T("触控板当前处于关闭状态。打开设置或使用“恢复全部设备”可以开启。"),
                                ToolTipIcon.Warning);
                            return;
                        }
                        if (deviceMissing)
                        {
                            // 未识别到触控板：绝不提示中键/快捷键
                            // 切换（点了也不会生效），直接给可操作
                            // 的恢复路径。开机默认状态已发过同一
                            // 错误气泡时不重复发
                            if (Config.StartupState == "keep")
                                ShowBalloon(6000,
                                    String.IsNullOrEmpty(resolveError)
                                        ? I18n.T("找不到触控板。可能驱动还没加载，或设备已被系统移除。建议：右键图标重新扫描，在设置的“设备”页手动选择目标触控板，或在设备管理器中检查驱动。")
                                        : resolveError,
                                    ToolTipIcon.Warning);
                            return;
                        }
                        if (startupHotkeyWarned && !disabled) return;
                        if (balloonCode != 0 && balloonCode != 22)
                        {
                            // 状态未知（驱动异常等）：不冒充已开启
                            // 提示切换方式，先说清状态与下一步；
                            // 开机默认状态已提示过时不重复
                            if (Config.StartupState == "keep")
                                ShowBalloon(6000,
                                    I18n.T("触控板当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。"),
                                    ToolTipIcon.Warning);
                            return;
                        }
                        if (!Config.ShowTrayIcon && balloonCode == 0)
                        {
                            // 主图标隐藏且已开启：类别图标中键不
                            // 切换触控板，只提真正可用的方式
                            ShowBalloon(3000, TouchpadHotkeyActive()
                                ? String.Format(I18n.T(
                                    "触控板当前已开启。按 {0} 可以关闭，右键图标可恢复全部设备。"),
                                    Config.TouchpadHotkeyText())
                                : String.Format(I18n.T("触控板状态：{0}"),
                                    UiStateText(balloonCode)),
                                ToolTipIcon.Info);
                            return;
                        }
                        if (!TouchpadHotkeyActive())
                        {
                            // 快捷键非真可用（总开关关/停用/仅设置
                            // 窗口内/未绑定）：气泡只提点击方式
                            ShowBalloon(3000,
                                String.Format(I18n.T(leftClick
                                    ? "触控板：{0}（左键单击切换）"
                                    : "触控板：{0}（中键单击切换）"),
                                    UiStateText(balloonCode)),
                                ToolTipIcon.Info);
                            return;
                        }
                        if (disabled)
                            ShowBalloon(4000,
                                String.Format(I18n.T(leftClick
                                    ? "触控板当前处于关闭状态。左键单击图标或按 {0} 可以开启。"
                                    : "触控板当前处于关闭状态。中键单击图标或按 {0} 可以开启。"),
                                    Config.TouchpadHotkeyText()), ToolTipIcon.Info);
                        else
                            ShowBalloon(2000,
                                String.Format(I18n.T(leftClick
                                    ? "触控板当前已开启。左键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。"
                                    : "触控板当前已开启。中键单击图标或按 {0} 可以关闭，右键图标可恢复全部设备。"),
                                    Config.TouchpadHotkeyText()), ToolTipIcon.Info);
                    });
                }
            }
            catch (Exception ex) { LogError("启动后台初始化失败：" + ex.Message); }
        }, "启动后台初始化");
    }

    // 菜单统一样式（主菜单/类别菜单共用）：字体、内边距、无图标/勾选边距。
    // 键盘导航走 ContextMenuStrip 原生上下键+Enter，状态行禁用会被跳过。
    private static void StyleMenu(ContextMenuStrip menu)
    {
        menu.Font = Design.UiFont(9.5f,false);
        menu.Padding = new Padding(6, 6, 6, 6);
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        foreach (ToolStripItem item in menu.Items)
            item.Padding = new Padding(10, 5, 18, 5);
    }

    // 菜单展开淡入（微交互档 140ms ease-out）；减少动画时直接显示。
    // Timer 由闭包持有：快速关闭/重开时先停旧动画再从 0 开始，
    // 不会出现两个 Timer 抢 Opacity；关闭即停并复位，不残留。
    private static void AttachMenuFade(ContextMenuStrip menu)
    {
        System.Windows.Forms.Timer fadeTimer = null;
        menu.Opening += delegate
        {
            Anim.Stop(ref fadeTimer);
            if (!Anim.ReducedMotion) menu.Opacity = 0.0;
        };
        menu.Opened += delegate
        {
            if (Anim.ReducedMotion) { menu.Opacity = 1.0; return; }
            Anim.Stop(ref fadeTimer);
            fadeTimer = Anim.Run(Anim.DurationMicro, delegate(double t)
            {
                if (!menu.IsDisposed) menu.Opacity = Anim.EaseOut(t);
            }, delegate
            {
                fadeTimer = null;
                if (!menu.IsDisposed) menu.Opacity = 1.0;
            });
        };
        menu.Closed += delegate
        {
            Anim.Stop(ref fadeTimer);
            if (!menu.IsDisposed) menu.Opacity = 1.0;
            AnimatedMenuRenderer renderer =
                menu.Renderer as AnimatedMenuRenderer;
            if (renderer != null) renderer.Reset();
        };
    }

    // 按上限截断并加省略号：截断点落在代理对中间时退一位，
    // 不把半个字符（乱码）送进 tooltip/气泡/菜单
    private static string TruncateText(string text, int maxLength)
    {
        if (text == null) return "";
        if (text.Length <= maxLength) return text;
        int length = Math.Max(0, maxLength - 1);
        if (length > 0 && Char.IsHighSurrogate(text[length - 1]))
            length--;
        return text.Substring(0, length) + "…";
    }

    // 托盘 tooltip 上限 63 字符（超长 NotifyIcon.Text 会抛异常），
    // 自定义快捷键很长时截断，保证状态部分始终完整显示在前面
    private static string SafeTrayText(string text)
    {
        return TruncateText(text, 63);
    }

    // 托盘状态行文字更新：菜单正打开时文字颜色从主题色过渡回常色
    // （180ms），让操作中/完成的变化可感知；菜单关闭时直接换字，
    // 不空跑动画。颜色终点实时读菜单前景色，主题中途切换不留旧色。
    private static void SetStatusMenuText(string text)
    {
        if (statusMenuItem == null) return;
        if (statusMenuItem.Text == text) return;
        statusMenuItem.Text = text;
        Anim.Stop(ref statusMenuAnimTimer);
        if (trayMenu == null || !trayMenu.Visible || Anim.ReducedMotion)
        {
            if (trayMenu != null) statusMenuItem.ForeColor = trayMenu.ForeColor;
            return;
        }
        Color from = SystemAccentColor();
        statusMenuItem.ForeColor = from;
        statusMenuAnimTimer = Anim.Run(Anim.DurationStatus, delegate(double t)
        {
            if (statusMenuItem != null && !statusMenuItem.IsDisposed
                && trayMenu != null && !trayMenu.IsDisposed)
                statusMenuItem.ForeColor = Anim.Blend(from,
                    trayMenu.ForeColor, Anim.EaseOut(t));
        }, delegate
        {
            statusMenuAnimTimer = null;
            if (statusMenuItem != null && !statusMenuItem.IsDisposed
                && trayMenu != null && !trayMenu.IsDisposed)
                statusMenuItem.ForeColor = trayMenu.ForeColor;
        });
    }

    private static void BuildMenu()
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        AttachMenuFade(menu);
        // 打开菜单时异步刷新状态与主题：状态行/开启关闭禁用态
        // 不停留在上一个周期 tick 的旧值，查询在后台不堵菜单展开
        menu.Opening += delegate
        {
            ApplyMenuTheme();
            UpdateTrayStateAsync();
        };
        trayMenu = menu;
        // 语言切换在操作中重建菜单时，状态行与开启/关闭禁用态
        // 必须延续「正在操作」，不能重置成检测中且两项可点
        statusMenuItem = new ToolStripMenuItem(I18n.T(trayOperating
            ? "触控板状态：正在操作…" : "触控板状态：检测中"));
        statusMenuItem.Enabled = false;
        menu.Items.Add(statusMenuItem);
        menu.Items.Add(new ToolStripSeparator());

        enableMenuItem = new ToolStripMenuItem(I18n.T("开启触控板"));
        enableMenuItem.Enabled = !trayOperating;
        enableMenuItem.Click += delegate { ToggleFromTray(true); };
        menu.Items.Add(enableMenuItem);
        disableMenuItem = new ToolStripMenuItem(I18n.T("关闭触控板"));
        disableMenuItem.Enabled = !trayOperating;
        disableMenuItem.Click += delegate { ToggleFromTray(false); };
        menu.Items.Add(disableMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        AddCommonMenuItems(menu,null);
        StyleMenu(menu);
        if (statusMenuItem != null)
            statusMenuItem.Font = Design.UiFont(9.5f,true);
        notifyIcon.ContextMenuStrip = menu;
        ApplyMenuTheme();
    }

    // 通用菜单段（主菜单/类别菜单共用，层级一致）：
    // 常用操作（设置/恢复全部）置顶 → 工具组（扫描/日志/设备管理器）
    // → 隐藏托盘图标、退出沉底，中间用分隔线分组。
    private static void AddCommonMenuItems(ContextMenuStrip menu,string category)
    {
        ToolStripMenuItem settingsItem=new ToolStripMenuItem(I18n.T("设置…"));
        settingsItem.Click+=delegate{SettingsForm.ShowSingleton();};menu.Items.Add(settingsItem);
        ToolStripMenuItem restoreItem=new ToolStripMenuItem(I18n.T("恢复全部设备"));
        restoreItem.Click+=delegate{RestoreAllDevices();};menu.Items.Add(restoreItem);
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem rescanItem=new ToolStripMenuItem(I18n.T("重新扫描设备"));
        rescanItem.Click+=delegate
        {
            if(String.IsNullOrEmpty(category)) RescanTouchpadAsync();
            else RefreshCategoryDeviceCacheAsync(category);
        };
        menu.Items.Add(rescanItem);
        ToolStripMenuItem logItem=new ToolStripMenuItem(I18n.T("查看日志"));
        logItem.Click+=delegate{LogViewerForm.ShowSingleton();};menu.Items.Add(logItem);
        ToolStripMenuItem managerItem=new ToolStripMenuItem(I18n.T("打开设备管理器"));
        managerItem.Click+=delegate
        {
            // 打开失败明确气泡，不只留一条未处理异常日志
            try { using(Process.Start("devmgmt.msc")){} }
            catch (Exception ex)
            {
                LogError("打开设备管理器失败：" + ex.Message);
                ShowBalloon(4000, String.Format(
                    I18n.T("出错：{0}。建议：查看日志后重试。"), ex.Message),
                    ToolTipIcon.Warning);
            }
        };menu.Items.Add(managerItem);
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem closeIcon=new ToolStripMenuItem(I18n.T("隐藏托盘图标"));
        closeIcon.Click+=delegate{CloseTrayIcon(category);};menu.Items.Add(closeIcon);
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem exitItem=new ToolStripMenuItem(I18n.T("退出"));exitItem.Click+=delegate{ExitTray();};menu.Items.Add(exitItem);
    }

    // 主菜单「重新扫描设备」：全量扫描放后台并持有全局操作锁，
    // 与触控板切换/恢复全部互斥，不在 UI 线程同步查 WMI 冻住
    // 菜单，也不与正在执行的操作并发改目标设备/快捷键绑定。
    // 重新识别失败时恢复原目标 ID 与手动标记：清掉后识别不到
    // 就把用户手动选择丢了、之后任意一次保存还会落盘。
    private static void RescanTouchpadAsync()
    {
        if (!TryAcquireOperation(OperationGeneric))
        {
            ShowBalloon(3000, I18n.T("操作进行中，请稍候。"),
                ToolTipIcon.Info);
            return;
        }
        Thread worker = new Thread(delegate()
        {
            string previousId = Config.DeviceId;
            bool previousManual = Config.DeviceIdManual;
            // 原缓存与代次：重扫失败回滚配置时一并恢复缓存，
            // 否则 Resolve 已把 cachedDevice 写成 null/尝试
            // 目标，托盘与设置页会误报未识别直到下次周期扫描
            DeviceCandidate previousCached = cachedDevice;
            int previousCacheGeneration =
                CachedDeviceGenerationSnapshot();
            bool resolved = false;
            try
            {
                DeviceCandidate device;
                string error;
                lock (trayQueryLock)
                {
                    Config.DeviceId = "";
                    Config.DeviceIdManual = false;
                    // 显式把原目标 ID 传进去：识别换了目标时快捷键
                    // 绑定据此迁移并在下方重注册，不再因先清 ID
                    // 而把绑定留在已消失的旧设备上
                    device = ResolveDevice(out error, previousId);
                }
                if (device == null)
                {
                    // 恢复原选择并落盘对齐：重扫期间其它保存可能
                    // 已把清空的 DeviceId 写进文件，只恢复内存
                    // 会与磁盘不一致
                    Config.DeviceId = previousId;
                    Config.DeviceIdManual = previousManual;
                    RestoreCachedDevice(previousCached,
                        previousCacheGeneration);
                    SaveConfigOrBalloon();
                    LogWarn("重新扫描未识别到触控板，已恢复原目标选择");
                }
                else resolved = true;
                // 识别换了目标时快捷键绑定已在 ResolveDevice 内
                // 随迁，这里回 UI 线程重注册并刷新图标状态
                UiPost(delegate
                {
                    RefreshDeviceHotkeys();
                    currentStateKey = null;
                    UpdateTrayState();
                });
                ShowCategoryBalloon("触控板", 2500,
                    device != null
                        ? String.Format(I18n.T("已识别设备：{0}"),
                            ShortDeviceName(device.Name))
                        : error,
                    device != null ? ToolTipIcon.Info
                        : ToolTipIcon.Warning);
            }
            catch (Exception ex)
            {
                if (!resolved)
                {
                    // 识别中途异常：绑定可能已迁移、DeviceId 可能
                    // 已改选。整体回滚到原目标（绑定迁回）并落盘，
                    // 内存/磁盘/注册表三处对齐，不留半迁移状态
                    string attemptedId = Config.DeviceId;
                    if (!String.IsNullOrEmpty(attemptedId)
                        && !String.Equals(attemptedId, previousId,
                            StringComparison.OrdinalIgnoreCase))
                        Config.MoveDeviceHotkey(attemptedId, previousId);
                    Config.DeviceId = previousId;
                    Config.DeviceIdManual = previousManual;
                    RestoreCachedDevice(previousCached,
                        previousCacheGeneration);
                    SaveConfigOrBalloon();
                    UiPost(delegate { RefreshDeviceHotkeys(); });
                }
                LogError("重新扫描设备异常：" + ex.Message);
                ShowBalloon(4000, String.Format(
                    I18n.T("出错：{0}。建议：查看日志后重试。"), ex.Message),
                    ToolTipIcon.Warning);
            }
            finally { ReleaseOperationAndDrainPending(false); }
        });
        worker.IsBackground = true;
        if (!TryStartThread(worker, "重新扫描设备"))
        {
            // worker 没起来：配置与缓存都还没动，只需释放
            // 操作锁排空排队请求并明确提示，不卡死后续操作
            ReleaseOperationAndDrainPending(false);
            ShowBalloon(4000,
                I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"),
                ToolTipIcon.Warning);
        }
    }

    private static void CloseTrayIcon(string category)
    {
        // 先落盘再隐藏：保存失败回滚配置且图标保持显示，
        // 不出现「这次隐藏了、重启又回来还以为设置生效」
        bool oldValue;
        if (String.IsNullOrEmpty(category)) oldValue = Config.ShowTrayIcon;
        else if (category == "鼠标") oldValue = Config.ShowMouseTrayIcon;
        else if (category == "麦克风") oldValue = Config.ShowMicrophoneTrayIcon;
        else if (category == "扬声器") oldValue = Config.ShowSpeakerTrayIcon;
        else oldValue = Config.ShowCameraTrayIcon;
        if (String.IsNullOrEmpty(category)) Config.ShowTrayIcon = false;
        else if (category == "鼠标") Config.ShowMouseTrayIcon = false;
        else if (category == "麦克风") Config.ShowMicrophoneTrayIcon = false;
        else if (category == "扬声器") Config.ShowSpeakerTrayIcon = false;
        else if (category == "摄像头") Config.ShowCameraTrayIcon = false;
        if (!Config.Save())
        {
            if (String.IsNullOrEmpty(category)) Config.ShowTrayIcon = oldValue;
            else if (category == "鼠标") Config.ShowMouseTrayIcon = oldValue;
            else if (category == "麦克风") Config.ShowMicrophoneTrayIcon = oldValue;
            else if (category == "扬声器") Config.ShowSpeakerTrayIcon = oldValue;
            else if (category == "摄像头") Config.ShowCameraTrayIcon = oldValue;
            NotifyConfigSaveFailure();
            SettingsForm.RefreshIfOpen();
            return;
        }
        if (String.IsNullOrEmpty(category)) SetTrayIconVisible(false);
        else SetCategoryTrayIconVisible(category, false);
        SettingsForm.RefreshIfOpen();
    }

    private static void ExitTray()
    {
        // 检查空闲与置退出标记在 pendingLock 内原子完成：与
        // TryAcquireOperation/ToggleFromTray 入队同一临界区，
        // 不存在「查到空闲、置位前新操作抢锁启动」的窗口；
        // 有排队请求同样视为忙，不丢弃排队操作强行退出
        bool busy;
        lock (pendingLock)
        {
            if (trayExiting) return;
            busy = operationState != 0 || hasPending;
            // 先置退出标记再清理：待触发的左键切换、周期刷新、
            // 第二实例信号在清理期间一律不再动作
            if (!busy) trayExiting = true;
        }
        if (busy)
        {
            ShowBalloon(3000, I18n.T("操作进行中，请稍候再退出。"), ToolTipIcon.Warning);
            return;
        }
        Anim.Stop(ref statusMenuAnimTimer);
        if (leftClickTimer != null) leftClickTimer.Stop();
        if (trayTimer != null) trayTimer.Stop();
        if (notifyIcon != null)
        {
            notifyIcon.Visible = false;
            notifyIcon.ContextMenuStrip = null;
            notifyIcon.Dispose();
            notifyIcon = null;
        }
        if (trayMenu != null) { trayMenu.Dispose(); trayMenu = null; }
        statusMenuItem = null;
        enableMenuItem = null;
        disableMenuItem = null;
        if(currentIconHandle!=IntPtr.Zero){DestroyIcon(currentIconHandle);currentIconHandle=IntPtr.Zero;}
        DisposeCategoryTrayIcons();
        if (hotkeyWindow != null)
        {
            // 注销全部全局快捷键并释放窗口；置 null 后设置窗关闭
            // 回调再调 RefreshDeviceHotkeys 也不会在已释放窗口上
            // 重新注册出僵尸快捷键
            hotkeyWindow.ClearRegistrations();
            hotkeyWindow.Dispose();
            hotkeyWindow = null;
        }
        Application.Exit();
    }

    private static void InitializeCategoryTrayIcons()
    {
        SetCategoryTrayIconVisible("鼠标", Config.ShowMouseTrayIcon);
        SetCategoryTrayIconVisible("麦克风", Config.ShowMicrophoneTrayIcon);
        SetCategoryTrayIconVisible("扬声器", Config.ShowSpeakerTrayIcon);
        SetCategoryTrayIconVisible("摄像头", Config.ShowCameraTrayIcon);
    }

    public static void SetCategoryTrayIconVisible(string category, bool visible)
    {
        // 独立设置进程没有托盘：类别图标只能由托盘进程持有，
        // 这里绝不创建归属设置进程的图标（关窗即消失、还会与
        // 之后启动的托盘重复）。配置已由调用方保存，托盘启动
        // 时按配置创建；设置页开关在独立模式下禁用并提示需托盘。
        if (StandaloneSettings) return;
        NotifyIcon existing;
        if (!visible)
        {
            if (categoryNotifyIcons.TryGetValue(category, out existing))
            {
                existing.Visible = false;
                if (existing.ContextMenuStrip != null) existing.ContextMenuStrip.Dispose();
                existing.Dispose(); categoryNotifyIcons.Remove(category);
            }
            // 关闭即失效图标缓存三件套并销毁句柄：NotifyIcon.Dispose
            // 可能连带释放 Icon 对象，留着缓存再打开会复用已释放
            // 图标（空白/异常），状态键留着还会误判无需重绘。
            Icon cachedIcon;
            if (categoryIcons.TryGetValue(category, out cachedIcon))
            {
                categoryIcons.Remove(category);
                try { cachedIcon.Dispose(); } catch { }
            }
            IntPtr cachedHandle;
            if (categoryIconHandles.TryGetValue(category, out cachedHandle))
            {
                categoryIconHandles.Remove(category);
                if (cachedHandle != IntPtr.Zero) DestroyIcon(cachedHandle);
            }
            categoryIconStateKeys.Remove(category);
            return;
        }
        if (categoryNotifyIcons.ContainsKey(category))
        {
            // 已显示时重复开启（设置开关/导入同步）：刷新状态与
            // 缓存，不留旧 tooltip/旧汇总图标
            RefreshCategoryTrayState();
            RefreshCategoryDeviceCacheAsync(null);
            return;
        }
        NotifyIcon tray = new NotifyIcon();
        // 左键单击打开设置（与主图标默认一致），右键菜单开关设备；
        // 点气泡同样打开设置。类别多台设备不做左键盲切换。
        tray.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !trayExiting)
                SettingsForm.ShowSingleton();
        };
        tray.BalloonTipClicked += delegate
        {
            if (!trayExiting) SettingsForm.ShowSingleton();
        };
        // 赋值成功后才提交图标缓存/状态键并释放旧句柄，
        // 托盘任何时刻不指着已销毁句柄；创建失败记日志，
        // 图标先以空图标显示，下轮刷新重试
        try { AssignCategoryIcon(category, tray); }
        catch (Exception ex)
        {
            LogError("类别托盘图标创建失败：" + category
                + "：" + ex.Message);
        }
        bool loaded;
        List<DeviceCandidate> devices =
            GetCategoryDeviceSnapshot(category, out loaded);
        tray.Text = SafeTrayText(String.Format(I18n.T("{0}：{1}"),
            I18n.T(category), CategoryStateText(devices, loaded)));
        ContextMenuStrip categoryMenu = CreateCategoryMenu(category);
        tray.ContextMenuStrip = categoryMenu;
        tray.Visible = true;
        categoryNotifyIcons[category] = tray;
        RefreshCategoryDeviceCacheAsync(null);
    }

    private static ContextMenuStrip CreateCategoryMenu(string category)
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        AttachMenuFade(menu);
        menu.Opening += delegate
        {
            PopulateCategoryMenu(menu, category);
            // 菜单先按现有缓存立即展开，后台重扫更新图标/tooltip
            // 与下次打开的设备列表，不让列表停留在最长 60 秒前的
            // 周期扫描结果；操作中扫描结果会被代次守卫丢弃重扫
            // 节流：10 秒内刚扫过就不重复全量扫描，频繁右键
            // 开菜单不连环查 WMI
            RefreshCategoryDeviceCacheAsync(null, 0, 10000);
        };
        return menu;
    }

    // 类别缓存写入（调用方已持 categoryCacheLock）：只收可操作
    // 设备，受保护设备不进托盘菜单与汇总状态
    private static void ApplyCategoryDeviceCacheLocked(
        List<DeviceCandidate> devices)
    {
        string[] categories=new string[]{"鼠标","麦克风","扬声器","摄像头"};
        foreach(string category in categories)
        {
            List<DeviceCandidate> matching=new List<DeviceCandidate>();
            if(devices!=null)foreach(DeviceCandidate device in devices)
                if(!device.Protected&&String.Equals(device.Category,category,StringComparison.OrdinalIgnoreCase))matching.Add(device);
            categoryDeviceCache[category]=matching;
        }
    }

    // 设置页扫描结果回填类别缓存：必须带扫描开始时的操作
    // 代次。校验与写入在 pendingLock+categoryCacheLock 内
    // 原子完成（操作完成代次递增同在 pendingLock 内）：扫描
    // 期间完成过操作、或操作仍在进行时结果已过期，记待
    // 重跑由操作释放后重扫，旧结果不覆盖新状态。旧口径
    // 只查 operationState，操作恰在扫描中完成时旧清单会
    // 把图标/tooltip 写回操作前状态
    public static void SetCategoryDeviceCache(
        List<DeviceCandidate> devices, int startGeneration)
    {
        bool applied = false;
        bool staleButIdle = false;
        lock (pendingLock)
        lock (categoryCacheLock)
        {
            if (operationState != 0
                || deviceOperationGeneration != startGeneration)
            {
                categoryRescanPending = true;
                // 操作已在扫描期间完成并释放时，释放排空已经
                // 过去了：只记待重跑无人触发，要等周期扫描才
                // 自愈。已空闲就由本路径在锁外立即排空
                staleButIdle = operationState == 0;
            }
            else
            {
                ApplyCategoryDeviceCacheLocked(devices);
                applied = true;
            }
        }
        if (applied) RefreshCategoryTrayState();
        else if (staleButIdle) DrainPendingCategoryRescan();
    }

    // 操作释放后排空被挡住的类别重扫（ReleaseOperationAndDrainPending
    // 在完全空闲时调用）；扫描正在跑时不提取，扫描完成处会处理
    private static void DrainPendingCategoryRescan()
    {
        if (trayExiting || operationState != 0) return;
        string category = null;
        bool pending = false;
        lock (categoryCacheLock)
        {
            if (categoryRescanPending && !categoryCacheRefreshRunning)
            {
                pending = true;
                category = pendingCategoryRescan;
                categoryRescanPending = false;
                pendingCategoryRescan = null;
            }
        }
        if (pending) RefreshCategoryDeviceCacheAsync(category);
    }

    // 类别缓存快照；loaded=false 表示启动后还没完成第一次扫描，
    // 此时「无设备」与「还没查」必须分开：图标画问号、文案说状态
    // 未知，不能误报未发现设备。扫描完成后哪怕一台没有也 loaded。
    private static List<DeviceCandidate> GetCategoryDeviceSnapshot(
        string category, out bool loaded)
    {
        lock(categoryCacheLock)
        {
            List<DeviceCandidate> devices;
            loaded = categoryDeviceCache.TryGetValue(category, out devices);
            return loaded ? new List<DeviceCandidate>(devices)
                          : new List<DeviceCandidate>();
        }
    }

    private static void RefreshCategoryDeviceCacheAsync(string requestedCategory)
    {
        RefreshCategoryDeviceCacheAsync(requestedCategory, 0);
    }

    // 后台全量扫描刷新类别缓存。扫描期间有设备操作完成（代次
    // 变化）或操作仍在进行时，本轮结果可能已过期：一律丢弃并
    // 重扫（忙时记待重跑、操作释放后由 DrainPendingCategoryRescan
    // 触发），不让旧扫描覆盖操作完成刚更新的图标/tooltip。
    // 连续过期 3 次后放弃本轮，周期扫描会自愈，避免操作频繁
    // 时扫描无限重跑。
    private static void RefreshCategoryDeviceCacheAsync(
        string requestedCategory, int staleRetries)
    {
        RefreshCategoryDeviceCacheAsync(requestedCategory, staleRetries, 0);
    }

    private static void RefreshCategoryDeviceCacheAsync(
        string requestedCategory, int staleRetries, int minIntervalMs)
    {
        if (trayExiting) return;
        // 四个类别图标全关时没人看缓存，停掉周期全量扫描省空闲开销；
        // 设置窗口打开时会自行扫描并回填缓存，不受影响
        if (!Config.ShowMouseTrayIcon && !Config.ShowMicrophoneTrayIcon
            && !Config.ShowSpeakerTrayIcon && !Config.ShowCameraTrayIcon)
            return;
        int startGeneration = 0;
        lock (categoryCacheLock)
        {
            if (categoryCacheRefreshRunning)
            {
                // 扫描中又收到明确重扫请求：记待重跑标记，本轮
                // 结束后自动再扫一次，不让请求被单飞吞掉
                if (!String.IsNullOrEmpty(requestedCategory))
                {
                    categoryRescanPending = true;
                    pendingCategoryRescan = requestedCategory;
                }
                return;
            }
            if (minIntervalMs > 0 && lastCategoryScanStartTick != 0
                && unchecked(Environment.TickCount
                    - lastCategoryScanStartTick) < minIntervalMs)
                return;
            categoryCacheRefreshRunning = true;
            lastCategoryScanStartTick = Environment.TickCount;
            // 代次与单飞标志同一临界区捕获：扫描开始与代次
            // 读取之间完成的操作不会被误判为扫描前状态
            startGeneration = deviceOperationGeneration;
        }
        if (!TryQueueWorkItem(delegate
        {
          try
          {
            List<DeviceCandidate> scanned = null;
            bool scanOk = false;
            try
            {
                scanned = ScanAllDevices("全部设备");
                scanOk = true;
            }
            catch (Exception ex)
            { LogWarn("后台设备扫描失败：" + ex.Message); }
            bool applied = false;
            bool hasRerun = false;
            string rerunCategory = null;
            int rerunRetries = 0;
            // 代次校验+应用与操作释放的代次递增同在
            // pendingLock 串行：不存在校验通过后、应用前
            // 操作完成递增代次、旧结果仍被写回的窗口
            lock (pendingLock)
            lock (categoryCacheLock)
            {
                categoryCacheRefreshRunning = false;
                string pendingCategory = null;
                bool hasPending = categoryRescanPending;
                if (hasPending)
                {
                    pendingCategory = pendingCategoryRescan;
                    categoryRescanPending = false;
                    pendingCategoryRescan = null;
                }
                bool stale = scanOk && (operationState != 0
                    || deviceOperationGeneration != startGeneration);
                if (scanOk && !stale)
                {
                    ApplyCategoryDeviceCacheLocked(scanned);
                    applied = true;
                }
                if (stale && staleRetries < 3)
                {
                    string keepCategory =
                        !String.IsNullOrEmpty(requestedCategory)
                            ? requestedCategory : pendingCategory;
                    if (operationState != 0)
                    {
                        categoryRescanPending = true;
                        pendingCategoryRescan = keepCategory;
                    }
                    else
                    {
                        hasRerun = true;
                        rerunCategory = keepCategory;
                        rerunRetries = staleRetries + 1;
                    }
                }
                else if (hasPending && operationState == 0)
                {
                    hasRerun = true;
                    rerunCategory = pendingCategory;
                }
                else if (hasPending)
                {
                    categoryRescanPending = true;
                    pendingCategoryRescan = pendingCategory;
                }
            }
            if (applied)
            {
                RefreshCategoryTrayState();
                if (!String.IsNullOrEmpty(requestedCategory))
                    ShowCategoryBalloon(requestedCategory, 1800,
                        I18n.T("设备扫描已完成。"), ToolTipIcon.Info);
            }
            if (hasRerun)
                RefreshCategoryDeviceCacheAsync(rerunCategory, rerunRetries);
          }
          catch (Exception ex)
          {
              // 后台线程异常不能崩进程，也不能把单飞标志留在
              // true 让类别缓存永久停更：复位后周期扫描自愈
              lock (categoryCacheLock)
                  categoryCacheRefreshRunning = false;
              LogError("类别设备扫描后台异常（已复位，下个周期重试）："
                  + ex.Message);
          }
        }, "类别设备扫描"))
        {
            // 投递失败：复位单飞标志，待重跑请求交排空逻辑
            // 再试一次（排空会先清标记，不会无限循环）
            lock (categoryCacheLock)
                categoryCacheRefreshRunning = false;
            DrainPendingCategoryRescan();
        }
    }

    // 类别汇总状态（图标标记、托盘 tooltip、菜单标题共用同一口径）：
    // 全部开启=正常图标；全部关闭=全斜线；有开有关=半斜线；
    // 无设备/还没扫完/状态说不清=问号（与触控板未知一致）。
    // 注意「一台开启+一台状态未知」不算部分开启：没有一台确认关闭，
    // 归未知画问号，免得把驱动异常误报成用户关了一部分。
    private enum CategoryAggregateState
    {
        AllEnabled, AllDisabled, Partial, NoDevices, Unknown
    }

    private static CategoryAggregateState CategoryAggregate(
        List<DeviceCandidate> devices, bool loaded,
        out int enabledCount, out int disabledCount)
    {
        enabledCount = 0; disabledCount = 0;
        foreach (DeviceCandidate device in devices)
        {
            if (device.Code == 0) enabledCount++;
            else if (device.Code == 22) disabledCount++;
        }
        if (!loaded) return CategoryAggregateState.Unknown;
        if (devices.Count == 0) return CategoryAggregateState.NoDevices;
        if (enabledCount == devices.Count)
            return CategoryAggregateState.AllEnabled;
        if (disabledCount == devices.Count)
            return CategoryAggregateState.AllDisabled;
        if (enabledCount > 0 && disabledCount > 0)
            return CategoryAggregateState.Partial;
        return CategoryAggregateState.Unknown;
    }

    // 类别整体状态文案（菜单标题与托盘 tooltip 共用同一口径）；
    // 部分开启带台数（如「部分开启（1/3 台）」），与半斜线图标对应
    private static string CategoryStateText(
        List<DeviceCandidate> devices, bool loaded)
    {
        int enabledCount, disabledCount;
        CategoryAggregateState state = CategoryAggregate(
            devices, loaded, out enabledCount, out disabledCount);
        switch (state)
        {
            case CategoryAggregateState.AllEnabled:
                return I18n.T("已开启");
            case CategoryAggregateState.AllDisabled:
                return I18n.T("已关闭");
            case CategoryAggregateState.Partial:
                return String.Format(I18n.T("部分开启（{0}/{1} 台）"),
                    enabledCount, devices.Count);
            case CategoryAggregateState.NoDevices:
                return I18n.T("未发现设备");
            default:
                return I18n.T("状态未知");
        }
    }

    // 类别托盘图标与 tooltip 同步当前汇总状态（如全关=斜线图标+
    // 「鼠标：已关闭」）。缓存刷新/操作完成/语言切换后调用；可能
    // 来自后台扫描线程，统一投递回 UI 线程。状态键没变时
    // 状态键没变时 AssignCategoryIcon 直接回缓存图标。
    private static void RefreshCategoryTrayState()
    {
        UiPost(delegate
        {
            foreach (KeyValuePair<string,NotifyIcon> pair in categoryNotifyIcons)
            {
                bool loaded;
                List<DeviceCandidate> devices =
                    GetCategoryDeviceSnapshot(pair.Key, out loaded);
                pair.Value.Text = SafeTrayText(String.Format(
                    I18n.T("{0}：{1}"), I18n.T(pair.Key),
                    CategoryStateText(devices, loaded)));
                try { AssignCategoryIcon(pair.Key, pair.Value); }
                catch (Exception ex)
                {
                    LogError("类别托盘图标刷新失败：" + pair.Key
                        + "：" + ex.Message);
                }
            }
        });
    }

    private static void PopulateCategoryMenu(ContextMenuStrip menu, string category)
    {
        // 打开时重建条目；旧条目此时不在使用中，先释放再清空，避免累积
        ToolStripItem[] oldItems = new ToolStripItem[menu.Items.Count];
        menu.Items.CopyTo(oldItems, 0);
        menu.Items.Clear();
        foreach (ToolStripItem oldItem in oldItems) oldItem.Dispose();
        bool light = TaskbarIsLight();
        Color bg = A11y.HighContrast ? SystemColors.Menu
            : light ? Color.White : Color.FromArgb(44,46,50);
        Color text = A11y.HighContrast ? SystemColors.MenuText
            : light ? Color.FromArgb(25,25,27) : Color.FromArgb(245,245,247);
        menu.Renderer = MenuRenderer(light);
        menu.BackColor = bg; menu.ForeColor = text; menu.ShowImageMargin = false;
        bool loaded;
        List<DeviceCandidate> devices=
            GetCategoryDeviceSnapshot(category, out loaded);
        string state=CategoryStateText(devices, loaded);
        ToolStripMenuItem title = new ToolStripMenuItem(String.Format(I18n.T("{0}状态：{1}"),I18n.T(category),state)); title.Enabled = false; menu.Items.Add(title);
        menu.Items.Add(new ToolStripSeparator());
        AddCategoryAction(menu,category,devices,true);
        AddCategoryAction(menu,category,devices,false);
        menu.Items.Add(new ToolStripSeparator());
        AddCommonMenuItems(menu,category);
        StyleMenu(menu);
        title.Font = Design.UiFont(9.5f,true);
        ApplyMenuColors(menu,bg,text);
    }

    private static void AddCategoryAction(ContextMenuStrip menu,string category,List<DeviceCandidate> devices,bool enable)
    {
        ToolStripMenuItem action=new ToolStripMenuItem(String.Format(I18n.T(enable?"开启{0}":"关闭{0}"),I18n.T(category)));
        action.Enabled=devices.Count>0;
        if(devices.Count==1)
        {
            DeviceCandidate device=devices[0];string id=device.Id,name=device.Name;
            // 仅状态明确（0=开启/22=关闭）且未达目标时可点，
            // 状态未知不盲目操作
            action.Enabled=(device.Code==0||device.Code==22)
                &&device.Code!=(enable?0:22);
            action.Click+=delegate{SetCategoryDeviceState(category,id,name,enable);};
        }
        else if(devices.Count>1)
        {
            bool anyOperable=false;
            foreach(DeviceCandidate device in devices)
            {
                string id=device.Id,name=device.Name;int code=device.Code;
                // 设备名进菜单前转义 &，否则会被当成助记键下划线吃掉字符
                ToolStripMenuItem item=new ToolStripMenuItem(ShortDeviceName(name).Replace("&","&&")+" · "+UiStateText(code));
                // 子菜单项与顶层同字体/内边距，不用系统默认小字号
                item.Font=Design.UiFont(9.5f,false);
                item.Padding=new Padding(10,5,18,5);
                item.Enabled=(code==0||code==22)&&code!=(enable?0:22);
                if(item.Enabled)anyOperable=true;
                item.Click+=delegate{SetCategoryDeviceState(category,id,name,enable);};
                action.DropDownItems.Add(item);
            }
            action.Enabled=anyOperable;
        }
        menu.Items.Add(action);
    }

    private static void ApplyMenuColors(ToolStrip menu,Color bg,Color text)
    {
        if(A11y.HighContrast){bg=SystemColors.Menu;text=SystemColors.MenuText;}
        menu.Renderer=MenuRenderer(bg==Color.White);
        menu.BackColor=bg;menu.ForeColor=text;menu.ShowItemToolTips=false;
        // 子菜单下拉同样去掉图标/勾选边距并与顶层同内边距，
        // 否则设备子菜单左侧多一条空白栏、层级看起来不一致
        ToolStripDropDownMenu dropDown=menu as ToolStripDropDownMenu;
        if(dropDown!=null)
        {
            dropDown.ShowImageMargin=false;
            dropDown.ShowCheckMargin=false;
            dropDown.Padding=new Padding(6,6,6,6);
        }
        foreach(ToolStripItem item in menu.Items)
        {
            item.BackColor=bg;item.ForeColor=text;
            ToolStripMenuItem parent=item as ToolStripMenuItem;
            if(parent!=null&&parent.DropDownItems.Count>0)ApplyMenuColors(parent.DropDown,bg,text);
        }
    }

    private static string ShortDeviceName(string name)
    {
        if (String.IsNullOrEmpty(name)) return name;
        return TruncateText(name, 48);
    }

    private static void SetCategoryDeviceState(string category, string id, string name, bool enabled)
    {
        if (!enabled && !ConfirmDialog.Ask(String.Format(I18n.T("确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。"),name),I18n.T("确认设备操作"),true)) return;
        bool started = RunDeviceOperationAsync(id, enabled, delegate(int result)
        {
            // 缓存按验证结果更新、图标/tooltip 刷新由
            // RunDeviceOperationAsync 在回调前中央处理，这里只报气泡。
            // 类别图标在操作中被关闭时气泡回退到其它可见图标，
            // 结果不静默丢失
            ShowCategoryBalloon(category, 2500,
                result==0?String.Format(I18n.T(enabled?"设备已启用：{0}":"设备已禁用：{0}"),ShortDeviceName(name)):I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"),
                result==0?ToolTipIcon.Info:ToolTipIcon.Warning);
        }, "tray", name, category);
        if (!started) ShowCategoryBalloon(category,3000,I18n.T("操作进行中，请稍候。"),ToolTipIcon.Info);
    }

    // 45° 斜线标记（触控板关闭与类别全关/部分共用同一手法）：
    // 先以 6px 透明笔擦出两侧各约 1.8px 留白切口，再以 2.4 实线
    // 描斜线，线宽与全图一致、纯色实线不带灰阶。partial=true 只画
    // 左下到中心的一半（部分开启），16px 时半截斜线与全斜线、
    // 正常图标三者可辨；虚线版在 16px 与全斜线太像、小点像噪点，
    // 原型对比后弃用。
    private static void DrawSlashMark(Graphics graphics, Color lineColor,
        bool partial)
    {
        float endX = partial ? 16f : 26f;
        float endY = partial ? 16f : 6f;
        graphics.CompositingMode = CompositingMode.SourceCopy;
        using (Pen erasePen = new Pen(Color.Transparent, 6f))
        {
            erasePen.StartCap = LineCap.Round;
            erasePen.EndCap = LineCap.Round;
            graphics.DrawLine(erasePen, 6f, 26f, endX, endY);
        }
        graphics.CompositingMode = CompositingMode.SourceOver;
        using (Pen slashPen = new Pen(lineColor, 2.4f))
        {
            slashPen.StartCap = LineCap.Round;
            slashPen.EndCap = LineCap.Round;
            graphics.DrawLine(slashPen, 6f, 26f, endX, endY);
        }
    }

    // 状态未知问号（触控板与类别无设备/未知共用）：矢量描画，
    // 不用字体——透明底上 TextRenderer 走 ClearType，纯色线条会带
    // 彩色毛边。手法与斜线一致：6px 透明笔先擦留白切口，
    // 再以 2.4 实线描问号，点为实心圆。
    private static void DrawQuestionMark(Graphics graphics, Color lineColor)
    {
        using (GraphicsPath mark = new GraphicsPath())
        {
            mark.AddArc(12f, 8.5f, 8f, 8f, 180, 270);
            mark.AddLine(16f, 16.5f, 16f, 18.5f);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using (Pen erasePen = new Pen(Color.Transparent, 6f))
            {
                erasePen.StartCap = LineCap.Round;
                erasePen.EndCap = LineCap.Round;
                erasePen.LineJoin = LineJoin.Round;
                graphics.DrawPath(erasePen, mark);
                using (SolidBrush eraseBrush =
                    new SolidBrush(Color.Transparent))
                    graphics.FillEllipse(eraseBrush, 13.4f, 19.6f, 5.2f, 5.2f);
            }
            graphics.CompositingMode = CompositingMode.SourceOver;
            using (Pen markPen = new Pen(lineColor, 2.4f))
            using (SolidBrush brush = new SolidBrush(lineColor))
            {
                markPen.StartCap = LineCap.Round;
                markPen.EndCap = LineCap.Round;
                markPen.LineJoin = LineJoin.Round;
                graphics.DrawPath(markPen, mark);
                graphics.FillEllipse(brush, 14.4f, 20.6f, 3.2f, 3.2f);
            }
        }
    }

    // 生成（或取缓存）类别图标，按类别缓存的汇总状态叠加标记：
    // 全部开启=正常、全关=全斜线、部分开启=半斜线、无设备/未知=
    // 问号。状态键（汇总状态+任务栏深浅）没变时直接回缓存图标，
    // 主题变化靠键里的深浅触发重绘。重绘时不立即销毁旧句柄，
    // 而是经 replacedHandle 交回调用方：调用方先把新图标赋值给
    // 托盘，再 DestroyIcon 旧句柄，避免托盘还指着已销毁句柄。
    // 只创建/取缓存图标，不提交缓存与状态键：调用方成功赋值
    // 给托盘后才提交（见 AssignCategoryIcon），创建或赋值
    // 异常时旧图标/旧状态键原样保留，下轮刷新重试
    private static Icon CreateCategoryIcon(string category,
        out IntPtr handle, out string stateKey, out bool isCached)
    {
        handle = IntPtr.Zero;
        isCached = false;
        // 状态来源只用类别缓存扫描结果，不为画图标单独查 WMI
        bool loaded;
        List<DeviceCandidate> devices =
            GetCategoryDeviceSnapshot(category, out loaded);
        int enabledCount, disabledCount;
        CategoryAggregateState state = CategoryAggregate(
            devices, loaded, out enabledCount, out disabledCount);
        bool light = TaskbarIsLight();
        // 无设备与未知画的都是问号，状态键合并，免得两者互转时白重绘；
        // 高对比度进状态键：开关 HC 时线条改系统 WindowText 重绘
        stateKey = (state == CategoryAggregateState.NoDevices
                || state == CategoryAggregateState.Unknown
                ? "unknown" : state.ToString()) + "/" + light
                + "/" + A11y.HighContrast;
        Icon cached;
        string cachedKey;
        if (categoryIcons.TryGetValue(category, out cached)
            && categoryIconStateKeys.TryGetValue(category, out cachedKey)
            && cachedKey == stateKey)
        {
            isCached = true;
            categoryIconHandles.TryGetValue(category, out handle);
            return cached;
        }
        using (Bitmap bitmap = new Bitmap(32,32,System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
        Color lineColor = TrayIconLineColor();
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            using (Pen pen = new Pen(lineColor,2.4f))
            {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.Clear(Color.Transparent);
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            // 五类图标统一光学尺寸：32px 画布、2.4 线宽（缩到 16px 为 1.2，
            // 与系统托盘图标一致），图形外框约 20~26px、四边留白不小于约 2px，
            // 内部间隔不小于约 3.5px，免得 16px 时相邻线条糊成一团。
            if (category=="鼠标")
            {
                // 机身加宽到 18（旧 16 在一排图标里显得最瘦），
                // 按键分隔线横贯机身、与轮廓相接，不再是悬空十字
                using(GraphicsPath body=CardPanel.RoundedPath(new Rectangle(7,4,18,24),9))g.DrawPath(pen,body);
                using(Pen divider=new Pen(lineColor,2.4f))
                {
                    // 平头端点落在轮廓上：圆头会探出轮廓外形成小凸起
                    divider.StartCap=LineCap.Flat; divider.EndCap=LineCap.Flat;
                    g.DrawLine(divider,16,4,16,12); g.DrawLine(divider,7.5f,12,24.5f,12);
                }
            }
            else if (category=="麦克风")
            {
                // 支架弧加宽、弧底上移，支柱拉长到 4px：
                // 旧版弧底/支柱/底座挤在 3px 内，16px 时糊成一团
                using(GraphicsPath cap=CardPanel.RoundedPath(new Rectangle(11,4,10,15),5))g.DrawPath(pen,cap);
                g.DrawArc(pen,6,8,20,15,0,180); g.DrawLine(pen,16,23,16,27); g.DrawLine(pen,10.5f,27,21.5f,27);
            }
            else if (category=="扬声器")
            {
                // 锥体收窄、两道声波弧拉开间距（右端 23 与 28，相隔 5）：
                // 旧版弧间距只有约 4 且内弧贴锥尖，16px 时三线并成一束
                Point[] body={new Point(4,12),new Point(9,12),new Point(16,7),new Point(16,25),new Point(9,20),new Point(4,20)};
                g.DrawPolygon(pen,body);g.DrawArc(pen,13,10,10,12,-60,120);g.DrawArc(pen,13,6,15,20,-60,120);
            }
            else
            {
                // 机身下移 1px 使上下留白对称；顶部小横线改为与机身相连的
                // 取景器凸起，旧版悬空横线在 16px 时像个噪点
                using(GraphicsPath body=CardPanel.RoundedPath(new Rectangle(5,9,22,17),4))g.DrawPath(pen,body);
                g.DrawEllipse(pen,12,13,8,8);
                using(GraphicsPath hump=new GraphicsPath())
                {
                    hump.AddLine(9.5f,9,9.5f,6); hump.AddLine(9.5f,6,13.5f,6); hump.AddLine(13.5f,6,13.5f,9);
                    g.DrawPath(pen,hump);
                }
            }
            }
            // 状态标记叠在图形之上：切口先擦掉压住的图形线条，
            // 16px 时标记与图形不会糊成一团
            if (state == CategoryAggregateState.AllDisabled)
                DrawSlashMark(g, lineColor, false);
            else if (state == CategoryAggregateState.Partial)
                DrawSlashMark(g, lineColor, true);
            else if (state == CategoryAggregateState.NoDevices
                || state == CategoryAggregateState.Unknown)
                DrawQuestionMark(g, lineColor);
            // 全部开启不加标记，就是正常图标
        }
        handle = bitmap.GetHicon();
        try { return Icon.FromHandle(handle); }
        catch
        {
            // FromHandle 失败销毁句柄不泄漏，状态键未提交
            DestroyIcon(handle);
            handle = IntPtr.Zero;
            throw;
        }
        }
    }

    // 把类别图标赋值给托盘并在成功后提交缓存/状态键、释放
    // 被替换的旧图标与旧句柄。创建/赋值任一步异常都保留
    // 托盘上的旧图标与旧状态键（异常上抛由调用方记日志），
    // 不留「状态键已是新状态、托盘还是旧图标」的假同步。
    private static void AssignCategoryIcon(string category,
        NotifyIcon tray)
    {
        IntPtr newHandle;
        string stateKey;
        bool isCached;
        Icon newIcon = CreateCategoryIcon(category,
            out newHandle, out stateKey, out isCached);
        Icon oldIcon = tray.Icon;
        if (Object.ReferenceEquals(oldIcon, newIcon))
        {
            categoryIconStateKeys[category] = stateKey;
            return;
        }
        try { tray.Icon = newIcon; }
        catch
        {
            if (!isCached)
            {
                try { newIcon.Dispose(); } catch { }
                if (newHandle != IntPtr.Zero) DestroyIcon(newHandle);
            }
            throw;
        }
        // 成功赋值后才更新缓存与状态键
        IntPtr oldHandle;
        categoryIconHandles.TryGetValue(category, out oldHandle);
        Icon oldCached;
        categoryIcons.TryGetValue(category, out oldCached);
        categoryIcons[category] = newIcon;
        categoryIconHandles[category] = newHandle;
        categoryIconStateKeys[category] = stateKey;
        if (oldIcon != null) try { oldIcon.Dispose(); } catch { }
        if (oldCached != null
            && !Object.ReferenceEquals(oldCached, oldIcon)
            && !Object.ReferenceEquals(oldCached, newIcon))
            try { oldCached.Dispose(); } catch { }
        if (oldHandle != IntPtr.Zero && oldHandle != newHandle)
            DestroyIcon(oldHandle);
    }

    private static void DisposeCategoryTrayIcons()
    {
        foreach (NotifyIcon icon in categoryNotifyIcons.Values)
        {
            try { icon.Visible=false; if(icon.ContextMenuStrip!=null)icon.ContextMenuStrip.Dispose(); icon.Dispose(); } catch { }
        }
        categoryNotifyIcons.Clear();
        foreach (Icon icon in categoryIcons.Values) try { icon.Dispose(); } catch { }
        categoryIcons.Clear();
        foreach (IntPtr handle in categoryIconHandles.Values) if(handle!=IntPtr.Zero)DestroyIcon(handle);
        categoryIconHandles.Clear();
        categoryIconStateKeys.Clear();
        categoryRescanPending = false;
        pendingCategoryRescan = null;
    }

    // 托盘右键菜单跟随系统深浅色（SystemUsesLightTheme），主题变化时自动切换
    private class MenuColorTable : ProfessionalColorTable
    {
        private readonly Color bg;
        private readonly Color hover;
        public MenuColorTable(bool light)
        {
            bg = light ? Color.White : Color.FromArgb(44, 46, 50);
            hover = light ? Color.FromArgb(238, 240, 243)
                          : Color.FromArgb(58, 61, 67);
            UseSystemColors = false;
        }
        public override Color ToolStripDropDownBackground { get { return bg; } }
        public override Color ImageMarginGradientBegin { get { return bg; } }
        public override Color ImageMarginGradientMiddle { get { return bg; } }
        public override Color ImageMarginGradientEnd { get { return bg; } }
        public override Color MenuItemSelected { get { return hover; } }
        public override Color MenuItemBorder { get { return hover; } }
        public override Color MenuBorder { get { return hover; } }
        public override Color SeparatorDark { get { return hover; } }
        public override Color SeparatorLight { get { return hover; } }
    }

    private static void ApplyMenuTheme()
    {
        bool light = TaskbarIsLight();
        // 高对比度开关变化也要重刷（缓存键含 HC 状态）
        if (menuIsLight.HasValue && menuIsLight.Value == light
            && menuWasHighContrast == A11y.HighContrast) return;
        // 标记在全部应用成功后才写（见方法尾）：中途异常
        // 不留「已切换」假标记，下个 tick 会重试重刷
        Color bg = A11y.HighContrast ? SystemColors.Menu
            : light ? Color.White : Color.FromArgb(44, 46, 50);
        Color text = A11y.HighContrast ? SystemColors.MenuText
            : light ? Color.FromArgb(25, 25, 27)
                           : Color.FromArgb(245, 245, 247);
        // 类别图标颜色跟随任务栏主题/高对比度，主题变化时靠
        // 状态键重绘（不依赖主菜单存在）；先赋值给托盘，再释放
        // 旧图标与旧句柄。状态键没变回缓存时绝不能 Dispose
        // 托盘仍在用的同一图标对象。类别菜单即使正打开也同步
        // 重刷颜色，不等下次打开才跟随主题。
        bool allApplied = true;
        foreach (KeyValuePair<string,NotifyIcon> pair in categoryNotifyIcons)
        {
            try { AssignCategoryIcon(pair.Key, pair.Value); }
            catch (Exception ex)
            {
                allApplied = false;
                LogError("类别托盘图标主题刷新失败：" + pair.Key
                    + "：" + ex.Message);
            }
            if (pair.Value.ContextMenuStrip != null)
                ApplyMenuColors(pair.Value.ContextMenuStrip, bg, text);
        }
        if (trayMenu != null) ApplyMenuColors(trayMenu, bg, text);
        if (!allApplied) return; // 不写标记，下个 tick 重试
        menuIsLight = light;
        menuWasHighContrast = A11y.HighContrast;
        Log("托盘菜单主题已切换为" + (light ? "浅色" : "深色"));
    }

    // 开机默认状态：按配置决定；严格 UAC 模式下不自动弹 UAC，只提示
    // device/error 为启动后台初始化的扫描结果，复用不重扫
    private static void ApplyStartupState(DeviceCandidate device, string error)
    {
        if (Config.StartupState != "enable" && Config.StartupState != "disable") return;
        bool wantEnabled = Config.StartupState == "enable";
        if (device == null)
        {
            RecordOperationHistory("", "触控板", wantEnabled, false, "startup");
            LogWarn("开机默认状态未执行：未识别到触控板设备（" + error + "）");
            ShowBalloon(4000, error, ToolTipIcon.Warning);
            return;
        }
        int code = GetDeviceCode(device.Id);
        if (code != 0 && code != 22)
        {
            // 状态未知：既不能当作已达目标静默跳过，也不能盲目切换
            RecordOperationHistory(device.Name, "触控板", wantEnabled,
                false, "startup");
            LogWarn("开机默认状态未执行：触控板状态未知 ProblemCode=" + code);
            ShowBalloon(4000,
                String.Format(I18n.T("触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。"), code),
                ToolTipIcon.Warning);
            return;
        }
        if ((code == 0) == wantEnabled) return;
        Log("按开机默认状态设置触控板：" + Config.StartupState);
        if (Config.PermissionMode == "uac" && !IsAdmin())
        {
            ShowBalloon(4000,
                I18n.T(wantEnabled
                    ? "已设置开机默认开启触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动开启。"
                    : "已设置开机默认关闭触控板，但当前是“每次操作都确认（UAC）”模式，未自动执行。中键单击图标即可手动关闭。"),
                ToolTipIcon.Info);
            return;
        }
        ToggleFromTray(wantEnabled, "startup");
    }

    // 外接鼠标检测（可选）：插入自动禁用、拔出自动恢复。
    // 只在状态变化时动作：程序启动后的第一次检测只记录当前状态，
    // 不触发恢复/禁用，避免误开用户有意关闭的触控板。
    // 用户在设置里刚开启该选项时 forceAct=true，立即按当前状态执行。
    private static int mouseCheckFlag;
    // 单飞标志与待重跑标记同一把锁：旧口径 CAS 抢单飞、
    // 标记无锁写，抢失败者还没写标记时 worker 已复位并
    // 检查标记退出，force 待重跑被静默丢弃（丢唤醒）
    private static readonly object mouseCheckLock = new object();

    public static void OnAutoMouseOptionChanged()
    {
        if (Config.AutoDisableWithMouse) CheckExternalMouseAsync(true, true);
        else
        {
            // 关闭选项：清状态跟踪与待重跑 force，日后重新开启
            // 按首次/force 处理，不拿旧状态误判变化
            lock (mouseStateLock) lastMousePresent = null;
            lock (mouseCheckLock)
            {
                mouseCheckForcePending = false;
                mouseCheckApplyPending = false;
            }
        }
    }

    // 权限模式切换：切到计划任务后自动化重新仲裁立即对齐
    // （严格模式期间只提示未执行的鼠标/电源目标此时补上）；
    // 切到严格模式不动作，后续自动化只提示不弹 UAC
    public static void OnPermissionModeChanged()
    {
        if (Config.PermissionMode != "uac")
            ApplyAutomationArbitration(true);
    }

    // applyNow=即使状态未变化也按当前状态执行（刚改选项/限频
    // 延后复查）；manualPriority=用户明确动作按手动优先级仲裁，
    // 周期/事件边沿与限频复查为自动化优先级
    private static void CheckExternalMouseAsync(bool applyNow,
        bool manualPriority)
    {
        CheckExternalMouseAsync(applyNow, manualPriority,
            Environment.TickCount);
    }

    private static void CheckExternalMouseAsync(bool applyNow,
        bool manualPriority, int edgeTick)
    {
        if (!Config.AutoDisableWithMouse) return;
        lock (mouseCheckLock)
        {
            if (mouseCheckFlag != 0)
            {
                // 检测单飞中收到的 force/延后复查不能丢：与
                // 单飞标志同锁记待重跑，worker 循环消费，
                // 不存在标记写入与 worker 退出之间的丢唤醒窗口
                if (applyNow && manualPriority)
                    mouseCheckForcePending = true;
                else if (applyNow)
                {
                    mouseCheckApplyPending = true;
                    // 保留原边沿时刻：重跑时若拿重跑时刻当边沿，
                    // 期间的手动操作会被误判为边沿之前，自动化
                    // 可能把手动结果翻回去
                    mouseCheckApplyEdgeTick = edgeTick;
                }
                return;
            }
            mouseCheckFlag = 1;
        }
        Thread worker = new Thread(delegate()
        {
            bool runApplyNow = applyNow;
            bool runManual = manualPriority;
            int runEdgeTick = edgeTick;
            while (true)
            {
                try
                {
                    CheckExternalMouse(runApplyNow, runManual,
                        runEdgeTick);
                }
                catch (Exception ex)
                { LogError("外接鼠标检测异常：" + ex.Message); }
                lock (mouseCheckLock)
                {
                    if (mouseCheckForcePending)
                    {
                        mouseCheckForcePending = false;
                        runApplyNow = true; runManual = true;
                        runEdgeTick = Environment.TickCount;
                        continue;
                    }
                    if (mouseCheckApplyPending)
                    {
                        mouseCheckApplyPending = false;
                        runApplyNow = true; runManual = false;
                        runEdgeTick = mouseCheckApplyEdgeTick;
                        continue;
                    }
                    mouseCheckFlag = 0;
                    return;
                }
            }
        });
        worker.IsBackground = true;
        if (!TryStartThread(worker, "外接鼠标检测"))
            // 启动失败复位单飞（待重跑标记保留，下一次检测
            // 入口会启动并在循环里一并消费，不永久卡死）
            lock (mouseCheckLock) mouseCheckFlag = 0;
    }

    // 外接鼠标在场判定（WMI 查询失败返回 false，present 无意义）：
    // 排除一切触控板候选——触控板若以 Mouse 类枚举（USB/蓝牙前缀），
    // 会被误判为外接鼠标，造成自动禁用后又自动恢复的来回翻转。
    // 配置 ID、托盘缓存 ID 与评分命中的候选都排除（含非目标的
    // 外接触控板，它在场不等于插了鼠标）。
    private static bool TryIsExternalMousePresent(out bool present)
    {
        present = false;
        try
        {
            string query = "SELECT DeviceID, Name, ConfigManagerErrorCode "
                + "FROM Win32_PnPEntity WHERE PNPClass='Mouse'";
            using (ManagementObjectSearcher searcher = NewWmiSearcher(query, 10))
            using (ManagementObjectCollection results = searcher.Get())
            {
                int rowCount = 0;
                foreach (ManagementObject device in results)
                using (device)
                {
                    if (++rowCount > MaxScanRows) return false;
                    string id, mouseNameRaw;
                    int code;
                    try
                    {
                        id = Convert.ToString(device["DeviceID"]);
                        mouseNameRaw = Convert.ToString(device["Name"]);
                        // 读不到记 -1 跳过，不能冒充已开启的鼠标在场
                        code = SafeProblemCode(
                            device["ConfigManagerErrorCode"]);
                    }
                    catch { continue; }
                    if (code != 0 || id == null) continue;
                    if (String.Equals(id, Config.DeviceId,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    DeviceCandidate cached = cachedDevice;
                    if (cached != null && String.Equals(id, cached.Id,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    string mouseName = TruncateDeviceName(
                        CleanDeviceName(mouseNameRaw));
                    if (DeviceClassifier.TouchpadScore(id,
                            mouseName, "Mouse") > 0)
                        continue;
                    // 名称明说键盘的 Mouse 类实例（复合集合报告错位）
                    // 不算外接鼠标：键盘在场不能误触发自动禁用触控板
                    if (DeviceClassifier.IsKeyboardName(mouseName))
                        continue;
                    // 外接鼠标：USB / 蓝牙 / HID VID 设备，排除触控板本身
                    if (id.StartsWith("USB", StringComparison.OrdinalIgnoreCase)
                        || id.StartsWith("BTHENUM", StringComparison.OrdinalIgnoreCase)
                        || id.IndexOf("VID_", StringComparison.OrdinalIgnoreCase) >= 0)
                        present = true;
                }
            }
            return true;
        }
        catch { return false; }
    }


    // 自动化 force 被已排队手动请求仲裁丢弃时记待重跑标记：
    // 当前操作释放、队列排空后由 ReleaseOperationAndDrainPending
    // 重新仲裁唯一目标，force 意图不丢失（被拒丢弃不重跑，
    // 避免连环弹 UAC；后续手动操作到达会取消该标记）
    private static void MarkAutomationForceRerun()
    {
        lock (pendingLock) automationForceRerun = true;
    }

    private static void CheckExternalMouse(bool applyNow,
        bool manualPriority, int edgeTick)
    {
        if (!Config.AutoDisableWithMouse) return;
        bool present;
        if (!TryIsExternalMousePresent(out present)) return;
        bool firstCheck, changed;
        lock (mouseStateLock)
        {
            firstCheck = !lastMousePresent.HasValue;
            changed = firstCheck || lastMousePresent.Value != present;
        }
        if (!changed && !applyNow)
        {
            lock (mouseStateLock) lastMousePresent = present;
            return;
        }
        if (firstCheck && !applyNow)
        {
            lock (mouseStateLock) lastMousePresent = present;
            Log("外接鼠标首次检测：当前" + (present ? "已连接" : "未连接")
                + "，只记录状态，不自动操作触控板");
            return;
        }
        if (changed && !applyNow)
        {
            // 抖动防护：边沿先等 1.5 秒再采样确认，蓝牙鼠标
            // 睡眠唤醒/USB 重枚举的瞬时消失不触发来回翻转。
            // 确认采样与首采样不一致按抖动忽略并对齐基准；
            // 确认查询失败不消费边沿，下一周期检测重试
            Thread.Sleep(1500);
            bool confirmed;
            if (!TryIsExternalMousePresent(out confirmed))
            {
                Log("外接鼠标边沿确认查询失败，本轮不动作，等待下次检测");
                return;
            }
            if (confirmed != present)
            {
                lock (mouseStateLock) lastMousePresent = confirmed;
                Log("外接鼠标状态抖动（确认采样已恢复），忽略本轮边沿");
                return;
            }
            present = confirmed;
        }
        lock (mouseStateLock) lastMousePresent = present;
        // 查询/确认期间用户关掉了选项：不再动作，清基准
        if (!Config.AutoDisableWithMouse)
        {
            lock (mouseStateLock) lastMousePresent = null;
            return;
        }
        bool targetEnabled = !present;
        if (Config.PermissionMode == "uac" && !IsAdmin())
        {
            // 严格 UAC 模式下绝不自动弹 UAC：只记日志 + 气泡
            // 提示（与电源场景同一口径）；已达目标连气泡都不发
            DeviceCandidate cached = cachedDevice;
            int code = cached == null ? -1 : GetDeviceCode(cached.Id);
            if ((code == 0 && targetEnabled)
                || (code == 22 && !targetEnabled))
            {
                Log("外接鼠标：触控板已处于目标状态，严格 UAC 模式下无需操作");
                return;
            }
            Log("外接鼠标状态变化，但严格 UAC 模式下不自动操作");
            ShowBalloon(4000,
                I18n.T("外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。"),
                ToolTipIcon.Info);
            return;
        }
        if (!manualPriority && ManualSupersedesEdge(edgeTick))
        {
            Log("外接鼠标边沿后已有手动操作，放弃本轮自动化");
            return;
        }
        if (!manualPriority && !applyNow)
        {
            // 限频：距上次自动化下发太近则延后复查最新状态，
            // 频繁插拔只对齐最终状态，不连环下发操作
            int deferMs = AutomationDeferMs();
            if (deferMs > 0)
            {
                Log("外接鼠标边沿限频延后 " + deferMs + "ms 复查");
                int capturedEdgeTick = edgeTick;
                if (!TryQueueWorkItem(delegate
                {
                    try
                    {
                        Thread.Sleep(deferMs);
                        CheckExternalMouseAsync(true, false,
                            capturedEdgeTick);
                    }
                    catch (Exception ex)
                    {
                        LogError("外接鼠标延后复查异常："
                            + ex.Message);
                        mouseDeferRecheckPending = true;
                    }
                }, "外接鼠标延后复查"))
                {
                    // 入队失败：边沿基准已更新，靠 tick 待补
                    // 标记按当前状态补查，不丢最终对齐
                    mouseDeferRecheckPending = true;
                    LogWarn("外接鼠标延后复查入队失败，已记待补查");
                }
                return;
            }
        }
        StampAutomationAction();
        Log("外接鼠标" + (present ? "已连接，自动禁用触控板" : "已断开，自动恢复触控板"));
        int status = ToggleFromTray(targetEnabled, "automouse", null,
            manualPriority ? PriorityManual : PriorityAutomation,
            manualPriority);
        if (status == ToggleDiscardedByPriority && manualPriority)
            MarkAutomationForceRerun();
    }

    // 电源场景自动化（可选）：插电/用电池时按配置自动开启或关闭触控板。
    // 触发口径与外接鼠标一致：只在 PowerLineStatus 真变化时动作，
    // 启动后的第一次检测只记录状态，不覆盖开机默认状态与用户手动状态；
    // 用户刚在设置里改了对应场景的规则（forceScene 匹配当前状态）、
    // 或刚导入含电源规则的配置时，立即按当前状态执行一次。
    // forceScene：true=只应用插电规则，false=只应用电池规则，
    // null=不指定场景（周期/事件检测，导入配置走统一仲裁）。
    public static void OnPowerSceneOptionChanged(bool pluggedRule)
    {
        // 设置里改规则是明确动作：与外接鼠标 force 同一口径，
        // 按手动优先级仲裁，被手动排队挡下时记待重跑不丢失
        CheckPowerSceneAsync(true, pluggedRule, true);
    }

    // 本机是否有电池：只有明确 NoSystemBattery 才算无电池（台式机），
    // Unknown（如虚拟机）按有电池处理，不误禁用笔记本的电池行。
    // 注意 BatteryChargeStatus 是标志枚举，Unknown=255 含 128 位，
    // 必须精确比较，不能用按位与判断。
    public static bool HasSystemBattery()
    {
        try
        {
            return SystemInformation.PowerStatus.BatteryChargeStatus
                != BatteryChargeStatus.NoSystemBattery;
        }
        catch { return true; }
    }


    private static void CheckPowerSceneAsync(bool applyNow,
        bool? forceScene, bool manualPriority)
    {
        CheckPowerSceneAsync(applyNow, forceScene, manualPriority,
            Environment.TickCount);
    }

    private static void CheckPowerSceneAsync(bool applyNow,
        bool? forceScene, bool manualPriority, int edgeTick)
    {
        // 空闲功耗：插电/电池两条规则都是「保持」（默认）时，
        // 周期轮询与电源事件检测必然无动作，不投递线程池空转
        // （与外接鼠标未开启时直接返回同一口径）。期间
        // lastPowerLineStatus 不更新无妨：日后改任一规则走
        // OnPowerSceneOptionChanged 的 applyNow 强制检测、
        // 导入/切权限模式走仲裁，两者都按当前物理状态执行并
        // 刷新基准；任一规则非「保持」后轮询/事件自动恢复。
        // applyNow（改规则/限频延后复查）永不拦截。
        if (!applyNow
            && Config.PowerPluggedTouchpad == "keep"
            && Config.PowerBatteryTouchpad == "keep")
            return;
        // 单飞：边沿确认等待期间事件/轮询/force 并发到达时，
        // 只记待重跑标记串行处理，不让两轮检测各下发一次。
        // 单飞与标记/场景同锁，worker 循环消费，无丢唤醒
        lock (powerCheckLock)
        {
            if (powerCheckFlag != 0)
            {
                if (applyNow && manualPriority)
                {
                    powerCheckForceScene = forceScene;
                    powerCheckForcePending = true;
                }
                else if (applyNow)
                {
                    powerCheckApplyScene = forceScene;
                    powerCheckApplyPending = true;
                    // 同鼠标：保留原边沿时刻供手动优先判定
                    powerCheckApplyEdgeTick = edgeTick;
                }
                else powerCheckRecheckPending = true;
                return;
            }
            powerCheckFlag = 1;
        }
        // 事件回调与定时器都在 UI/系统线程上，状态比较与可能的
        // WMI 状态查询放后台，不堵快捷键与托盘点击
        if (!TryQueueWorkItem(delegate
        {
            bool runApplyNow = applyNow;
            bool? runForceScene = forceScene;
            bool runManual = manualPriority;
            int runEdgeTick = edgeTick;
            while (true)
            {
                try
                {
                    CheckPowerScene(runApplyNow, runForceScene,
                        runManual, runEdgeTick);
                }
                catch (Exception ex)
                { LogError("电源场景检测异常：" + ex.Message); }
                lock (powerCheckLock)
                {
                    if (powerCheckForcePending)
                    {
                        powerCheckForcePending = false;
                        runApplyNow = true;
                        runForceScene = powerCheckForceScene;
                        runManual = true;
                        runEdgeTick = Environment.TickCount;
                        continue;
                    }
                    if (powerCheckApplyPending)
                    {
                        powerCheckApplyPending = false;
                        runApplyNow = true;
                        runForceScene = powerCheckApplyScene;
                        runManual = false;
                        runEdgeTick = powerCheckApplyEdgeTick;
                        continue;
                    }
                    if (powerCheckRecheckPending)
                    {
                        powerCheckRecheckPending = false;
                        runApplyNow = false;
                        runForceScene = null;
                        runManual = false;
                        runEdgeTick = Environment.TickCount;
                        continue;
                    }
                    powerCheckFlag = 0;
                    return;
                }
            }
        }, "电源场景检测"))
            // 投递失败复位单飞（待重跑保留，下一次入口消费）
            lock (powerCheckLock) powerCheckFlag = 0;
    }

    private static void CheckPowerScene(bool applyNow, bool? forceScene,
        bool manualPriority, int edgeTick)
    {
        bool plugged;
        string rule;
        PowerLineStatus snapshot;
        lock (powerSceneLock)
        {
            PowerLineStatus status;
            try { status = SystemInformation.PowerStatus.PowerLineStatus; }
            catch { return; }
            // Unknown 不动作也不更新 last：等下一次事件/轮询读到
            // 明确状态再与上次明确状态比较，不把抖动当插拔
            if (status == PowerLineStatus.Unknown) return;
            snapshot = status;
            plugged = status == PowerLineStatus.Online;
            bool changed = lastPowerLineStatus.HasValue
                && lastPowerLineStatus.Value != status;
            // 无论规则是否为 keep 都更新 last：否则 keep 期间的
            // 插拔没被记录，之后启用规则会漏检或误检变化
            lastPowerLineStatus = status;
            if (!changed && !applyNow) return;
            // 设置里改的是另一场景的规则：当前状态不适用，不动作，
            // 也不连带重演当前场景规则覆盖用户手动状态
            if (applyNow && forceScene.HasValue
                && forceScene.Value != plugged) return;
            rule = plugged ? Config.PowerPluggedTouchpad
                : Config.PowerBatteryTouchpad;
        }
        if (rule != "enable" && rule != "disable") return; // keep=保持不变
        if (!applyNow)
        {
            // 抖动防护：电源边沿等 1 秒再采样确认，适配器接触
            // 不良的瞬时断电不触发来回翻转；已恢复则对齐基准
            Thread.Sleep(1000);
            PowerLineStatus again;
            try { again = SystemInformation.PowerStatus.PowerLineStatus; }
            catch { return; }
            if (again == PowerLineStatus.Unknown)
            {
                Log("电源边沿确认时状态未知，本轮不动作");
                return;
            }
            if (again != snapshot)
            {
                lock (powerSceneLock) lastPowerLineStatus = again;
                Log("电源状态抖动（确认采样已恢复），忽略本轮边沿");
                return;
            }
        }
        // 复验配置与场景：确认等待期间规则被改成 keep/反向、
        // 或场景已切换时，本轮快照过期不动作（改规则的 force
        // 检测/新场景边沿会按最新状态处理）
        lock (powerSceneLock)
        {
            PowerLineStatus now;
            try { now = SystemInformation.PowerStatus.PowerLineStatus; }
            catch { return; }
            if (now != snapshot) return;
            string ruleNow = plugged ? Config.PowerPluggedTouchpad
                : Config.PowerBatteryTouchpad;
            if (ruleNow != rule) return;
        }
        bool targetEnabled = rule == "enable";
        if (Config.PermissionMode == "uac" && !IsAdmin())
        {
            // 严格 UAC 模式下绝不自动弹 UAC：只记日志 + 气泡提示。
            // 已达目标时连气泡都不发（查实际状态确认，不凭缓存猜）；
            // 状态查不到/未知时照常提示，由用户手动操作。
            DeviceCandidate cached = cachedDevice;
            int code = cached == null ? -1 : GetDeviceCode(cached.Id);
            if ((code == 0 && targetEnabled) || (code == 22 && !targetEnabled))
            {
                Log("电源场景：触控板已处于目标状态，严格 UAC 模式下无需操作");
                return;
            }
            Log("电源状态变化，但严格 UAC 模式下不自动操作触控板");
            ShowBalloon(4000,
                I18n.T("电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。"),
                ToolTipIcon.Info);
            return;
        }
        if (!manualPriority && ManualSupersedesEdge(edgeTick))
        {
            Log("电源边沿后已有手动操作，放弃本轮自动化");
            return;
        }
        if (!manualPriority && !applyNow)
        {
            int deferMs = AutomationDeferMs();
            if (deferMs > 0)
            {
                Log("电源边沿限频延后 " + deferMs + "ms 复查");
                bool scene = plugged;
                int capturedEdgeTick = edgeTick;
                if (!TryQueueWorkItem(delegate
                {
                    try
                    {
                        Thread.Sleep(deferMs);
                        CheckPowerSceneAsync(true, scene, false,
                            capturedEdgeTick);
                    }
                    catch (Exception ex)
                    {
                        LogError("电源场景延后复查异常："
                            + ex.Message);
                        powerDeferRecheckPending = true;
                    }
                }, "电源场景延后复查"))
                {
                    powerDeferRecheckPending = true;
                    LogWarn("电源场景延后复查入队失败，已记待补查");
                }
                return;
            }
        }
        StampAutomationAction();
        Log("电源场景：" + (plugged ? "已插电" : "已切换到电池")
            + (targetEnabled ? "，自动开启触控板" : "，自动关闭触控板"));
        // 走现有 ToggleCore 通道：实际状态验证、不假报、UAC 拒绝
        // 不重试都由通道保证；已达目标时 ToggleCore 直接跳过，
        // 不动作也不记最近操作
        int toggleStatus = ToggleFromTray(targetEnabled, "powerscene", null,
            manualPriority ? PriorityManual : PriorityAutomation,
            manualPriority);
        if (toggleStatus == ToggleDiscardedByPriority && manualPriority)
            MarkAutomationForceRerun();
    }

    // 导入配置后两项自动化串行仲裁、只定一个唯一目标
    public static void ApplyImportedAutomation()
    {
        ApplyAutomationArbitration(true);
    }

    // 两项自动化统一仲裁、只定一个唯一目标（导入/切权限模式/
    // 换目标触控板/force 待重跑共用）：原先外接鼠标与电源场景
    // 各起一线程并发 ToggleFromTray，一个启动一个排队、最终
    // 状态取决于竞态还会连环操作。仲裁顺序见
    // ResolveAutomationTarget；同一后台线程内判定后只下发一次
    // 操作。manualPriority=true 为用户明确动作，被已排队手动
    // 请求挡下时记待重跑，队列排空后重新仲裁不丢失。
    public static void ApplyAutomationArbitration(bool manualPriority)
    {
        ApplyAutomationArbitration(manualPriority, false);
    }

    private static void ApplyAutomationArbitration(bool manualPriority,
        bool retriedAfterQueueFailure)
    {
        // 单飞：仲裁在途时后到请求只记待重跑（manual 优先级
        // 取或），本轮结束按最新物理状态再仲裁一轮。旧查询
        // 不会与新一轮并发写边沿基准、覆盖新边沿。
        lock (arbitrationLock)
        {
            if (arbitrationRunning)
            {
                arbitrationPending = true;
                if (manualPriority) arbitrationPendingManual = true;
                return;
            }
            arbitrationRunning = true;
        }
        if (!TryQueueWorkItem(delegate
        {
            bool runManual = manualPriority;
            while (true)
            {
            try
            {
                bool mousePresent = false;
                // 自动化关闭：清掉旧的外接鼠标状态跟踪，
                // 日后重新开启时按首次检测处理，不拿旧状态误判变化
                if (!Config.AutoDisableWithMouse)
                    lock (mouseStateLock) lastMousePresent = null;
                bool mouseKnown = Config.AutoDisableWithMouse
                    && TryIsExternalMousePresent(out mousePresent);
                if (mouseKnown)
                    lock (mouseStateLock) lastMousePresent = mousePresent;
                string rule = null;
                lock (powerSceneLock)
                {
                    PowerLineStatus status;
                    try { status = SystemInformation.PowerStatus.PowerLineStatus; }
                    catch { status = PowerLineStatus.Unknown; }
                    if (status != PowerLineStatus.Unknown)
                    {
                        lastPowerLineStatus = status;
                        rule = status == PowerLineStatus.Online
                            ? Config.PowerPluggedTouchpad
                            : Config.PowerBatteryTouchpad;
                    }
                }
                string source;
                bool? target = ResolveAutomationTarget(
                    mouseKnown, mousePresent, rule, out source);
                if (!target.HasValue) goto arbitrationRoundEnd;
                if (Config.PermissionMode == "uac" && !IsAdmin())
                {
                    // 严格 UAC 只提示不弹框；已达目标连提示都不发，
                    // 提示文案按仲裁来源区分鼠标/电源
                    DeviceCandidate cached = cachedDevice;
                    int code = cached == null ? -1 : GetDeviceCode(cached.Id);
                    if ((code == 0 && target.Value)
                        || (code == 22 && !target.Value))
                    {
                        Log("自动化仲裁：触控板已处于目标状态，严格 UAC 模式下无需操作");
                        goto arbitrationRoundEnd;
                    }
                    Log("自动化仲裁：严格 UAC 模式下不自动操作触控板");
                    ShowBalloon(4000,
                        I18n.T(source == "powerscene"
                            ? "电源状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。"
                            : "外接鼠标状态已变化，但当前是“每次操作都确认（UAC）”模式，未自动操作触控板。"),
                        ToolTipIcon.Info);
                    goto arbitrationRoundEnd;
                }
                StampAutomationAction();
                Log("自动化仲裁：唯一目标"
                    + (target.Value ? "开启" : "关闭")
                    + "触控板（来源 " + source + "）");
                int toggleStatus = ToggleFromTray(target.Value, source,
                    null,
                    runManual ? PriorityManual : PriorityAutomation,
                    runManual);
                if (toggleStatus == ToggleDiscardedByPriority
                    && runManual)
                    MarkAutomationForceRerun();
            }
            catch (Exception ex)
            { LogError("自动化仲裁异常：" + ex.Message); }
            arbitrationRoundEnd:
                ;
            lock (arbitrationLock)
            {
                if (arbitrationPending)
                {
                    arbitrationPending = false;
                    runManual = arbitrationPendingManual;
                    arbitrationPendingManual = false;
                    continue;
                }
                arbitrationRunning = false;
                return;
            }
            }
        }, "自动化仲裁"))
        {
            // 投递失败：复位单飞。操作空闲时没人会来排空
            // 待重跑标记（它只在操作释放时消费），只记标记
            // 会让 force 意图无限期悬空——空闲则立即重试
            // 一次（只重试一次，防投递持续失败时递归打转）；
            // 操作忙时才记待重跑，释放排空时重新仲裁
            bool pendingManual;
            lock (arbitrationLock)
            {
                arbitrationRunning = false;
                pendingManual = arbitrationPendingManual;
                arbitrationPending = false;
                arbitrationPendingManual = false;
            }
            if (!retriedAfterQueueFailure && operationState == 0)
                ApplyAutomationArbitration(
                    manualPriority || pendingManual, true);
            else if (manualPriority || pendingManual)
                MarkAutomationForceRerun();
        }
    }

    // 把动作投递回 UI 线程（托盘/气泡/菜单只能在 UI 线程操作）。
    // 托盘模式走 HotkeyWindow 句柄（启动时已强制创建）；
    // 独立设置进程没有托盘句柄，回退 SettingsForm.BeginInvoke，
    // 两处都不可用（退出中）才丢弃，绝不在后台线程碰控件。
    private static void UiPost(Action action)
    {
        try
        {
            if (uiThreadId != 0
                && Thread.CurrentThread.ManagedThreadId == uiThreadId)
            {
                action();
                return;
            }
            if (hotkeyWindow != null && hotkeyWindow.IsHandleCreated
                && !hotkeyWindow.IsDisposed)
                hotkeyWindow.BeginInvoke(action);
            else
                SettingsForm.TryBeginInvoke(action);
        }
        catch (Exception ex)
        {
            // 投递失败/动作本身抛错不能无声消失：记日志便于排查
            // （退出中句柄已销毁属正常竞态，同样只记一行不打扰用户）
            LogError("UI 动作投递/执行异常：" + ex.Message);
        }
    }

    // 记录一条操作历史并刷新设置页「最近操作」卡片（UI 刷新走 UiPost）。
    // 调用方必须已拿到实际验证结果：成功/失败都记，绝不先记后验。
    private static void RecordOperationHistory(string name, string category,
        bool enabled, bool success, string source)
    {
        OperationHistory.Record(name, category, enabled, success, source);
        UiPost(delegate { SettingsForm.RefreshHistoryIfOpen(); });
    }

    // 按 ID 查设备显示名/类别（历史记录用，不记 ID 本身）。
    // 先查缓存，未命中再全量扫描；后台线程调用，失败返回空名由界面回退类别名。
    private static void LookupDeviceDisplay(string id, out string name,
        out string category)
    {
        name = ""; category = "";
        if (String.IsNullOrEmpty(id)) return;
        DeviceCandidate cached = cachedDevice;
        if (cached != null && String.Equals(cached.Id, id,
                StringComparison.OrdinalIgnoreCase))
        { name = cached.Name; category = "触控板"; return; }
        lock (categoryCacheLock)
        {
            foreach (List<DeviceCandidate> devices in categoryDeviceCache.Values)
                foreach (DeviceCandidate d in devices)
                    if (String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                    { name = d.Name; category = d.Category; return; }
        }
        try
        {
            foreach (DeviceCandidate d in ScanAllDevices("全部设备"))
                if (String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                { name = d.Name; category = d.Category; return; }
        }
        catch (Exception ex)
        { LogWarn("历史记录设备名查询扫描失败：" + ex.Message); }
    }

    // 气泡去重判定（纯逻辑）：相同气泡在上一个显示窗口内不重发。
    // TickCount 回绕用无符号差值处理。
    private static bool ShouldSuppressBalloon(string lastKey, int lastTick,
        int lastWindowMs, string key, int nowTick)
    {
        if (lastKey == null || lastKey != key) return false;
        int elapsed = unchecked(nowTick - lastTick);
        return elapsed >= 0 && elapsed < lastWindowMs;
    }

    // 选气泡承载图标：优先指定类别，其次主图标，再次任意可见
    // 类别图标。主图标隐藏但类别图标还在时，恢复全部/退出被拒/
    // 操作失败等提示不静默丢失（只在 UI 线程调用）。
    private static NotifyIcon ChooseBalloonIcon(string preferredCategory)
    {
        NotifyIcon tray;
        if (!String.IsNullOrEmpty(preferredCategory)
            && categoryNotifyIcons.TryGetValue(preferredCategory, out tray)
            && tray.Visible)
            return tray;
        if (notifyIcon != null && notifyIcon.Visible) return notifyIcon;
        foreach (NotifyIcon candidate in categoryNotifyIcons.Values)
            if (candidate.Visible) return candidate;
        return null;
    }

    private static void ShowBalloon(int timeoutMs, string text, ToolTipIcon icon)
    {
        ShowBalloonCore(null, I18n.T("DevicePilot"), timeoutMs, text, icon);
    }

    // 类别气泡：标题带类别名，优先从该类别图标发出
    private static void ShowCategoryBalloon(string category, int timeoutMs,
        string text, ToolTipIcon icon)
    {
        ShowBalloonCore(category,
            String.Format(I18n.T("DevicePilot · {0}"), I18n.T(category)),
            timeoutMs, text, icon);
    }

    // 气泡统一入口：去重限频（自动化抖动/连按不刷屏）、标题与
    // 正文按系统上限截断（标题 63/正文 255，超长 ShowBalloonTip
    // 会抛异常被吞）、承载图标回退（见 ChooseBalloonIcon）。
    // 全部图标隐藏时普通信息静默，警告/错误至少记日志不无声消失；
    // 独立设置进程无托盘，警告/错误改弹窗告知。
    private static void ShowBalloonCore(string preferredCategory,
        string title, int timeoutMs, string text, ToolTipIcon icon)
    {
        if (trayExiting || text == null) return;
        string safeTitle = TruncateText(title, 63);
        string safeText = TruncateText(text, 255);
        UiPost(delegate
        {
            if (trayExiting) return;
            string key = safeTitle + "\n" + safeText + "\n" + icon;
            int now = Environment.TickCount;
            if (ShouldSuppressBalloon(lastBalloonKey, lastBalloonTick,
                    lastBalloonWindowMs, key, now))
                return;
            NotifyIcon tray = ChooseBalloonIcon(preferredCategory);
            bool shown = false;
            try
            {
                if (tray != null)
                {
                    tray.ShowBalloonTip(timeoutMs, safeTitle,
                        safeText, icon);
                    shown = true;
                }
                else if (StandaloneSettings && icon != ToolTipIcon.Info)
                {
                    // 独立设置进程没有托盘气泡：警告/错误改弹窗告知，
                    // 普通信息靠状态标签与最近操作刷新，不弹窗打扰
                    SettingsForm.ShowStandaloneNotice(safeText, icon);
                    shown = true;
                }
                else if (icon != ToolTipIcon.Info)
                    LogWarn("托盘图标已隐藏，气泡无处显示：" + safeText);
            }
            catch (Exception ex)
            {
                // 显示抛错不写去重：下一次相同气泡仍可重试，
                // 不被失败的这次挡住整个去重窗口
                LogError("气泡显示失败：" + ex.Message);
                return;
            }
            // 显示成功后才写去重；无处显示（图标全隐藏的
            // 普通信息）不写，用户重新显示图标后还能收到
            if (shown)
            {
                lastBalloonKey = key;
                // 以显示完成时刻起算去重窗口（弹窗路径会阻塞）
                lastBalloonTick = Environment.TickCount;
                lastBalloonWindowMs = Math.Min(timeoutMs, 4000);
            }
        });
    }

    // 触控板目标/配置变化后失效缓存并异步刷新：清 cachedDevice、
    // 状态键，后台重新 Resolve 后回 UI 应用图标、
    // 状态标签与历史卡片，绝不沿用旧目标的状态冒充新目标。
    public static void InvalidateTouchpadCacheAndRefresh()
    {
        // 序号在发起时分配：后台识别再慢，旧结果也不会以
        // 大序号覆盖期间更新一轮查询已应用的新状态
        int seq = NextTrayQuerySeq();
        ClearCachedDevice();
        currentStateKey = null;
        if (!TryQueueWorkItem(delegate
        {
            DeviceCandidate device = null;
            int code = -1;
            try
            {
                string error;
                lock (trayQueryLock)
                    device = ResolveDevice(out error);
                code = device == null ? -1 : GetDeviceCode(device.Id);
            }
            catch (Exception ex)
            { LogWarn("触控板缓存刷新失败：" + ex.Message); }
            DeviceCandidate capturedDevice = device;
            int capturedCode = code;
            UiPost(delegate
            {
                ApplyTrayState(capturedDevice, capturedCode, seq);
                SettingsForm.RefreshIfOpen();
            });
        }, "触控板缓存刷新"))
            // 投递失败已记日志：设置页按现状刷新，周期查询
            // 会重新识别，不拿空结果冒充未识别设备
            UiPost(delegate { SettingsForm.RefreshIfOpen(); });
    }

    // 启动时配置文件损坏已备份：提示一次备份文件名（托盘气泡；
    // 独立设置进程走弹窗；CLI/安装进程不调用，只留日志）。
    // 显示后清标记，同一损坏内容重复启动不再提示（备份去重）。
    public static void ShowCorruptConfigWarningIfAny()
    {
        string backup = AppConfig.CorruptBackupName;
        if (backup == null) return;
        AppConfig.CorruptBackupName = null;
        ShowBalloon(8000, String.Format(
            I18n.T("配置文件损坏或无法识别，已使用默认设置，原文件已备份为 {0}。"),
            backup), ToolTipIcon.Warning);
    }

    // 后台线程保存配置：失败只用气泡提示（不弹窗阻塞后台/托盘线程），
    // 设备识别等后台路径共用，避免三处复制同一句提示
    private static void SaveConfigOrBalloon()
    {
        if (!Config.Save())
            ShowBalloon(4000, I18n.T("配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。"), ToolTipIcon.Warning);
    }

    // 保存配置并在失败时明确提示：任一托盘图标可见时用气泡
    // （主图标隐藏时回退类别图标），无托盘（独立设置进程/安装）
    // 或全部图标隐藏时弹窗，避免提示看不见。
    // 调用方应在 UI 线程调用（弹窗为模态）。
    public static bool SaveConfigOrNotify()
    {
        if (Config.Save()) return true;
        NotifyConfigSaveFailure();
        return false;
    }

    // 只提示保存失败（调用方已自行保存并回滚时用，不重复落盘）
    public static void NotifyConfigSaveFailure()
    {
        string message = I18n.T("配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。");
        if (ChooseBalloonIcon(null) != null)
            ShowBalloon(4000, message, ToolTipIcon.Warning);
        else
        {
            try
            {
                MessageBox.Show(message, "DevicePilot",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch { }
        }
    }

    // 异步切换：设备操作和状态轮询在后台线程执行，托盘界面保持响应；
    // 操作锁保证串行化，快速连按/连点不会状态竞争。
    public static void ToggleFromTray(bool? enabled)
    {
        ToggleFromTray(enabled, "tray");
    }

    // source 为操作来源（历史记录用）：
    // tray/hotkey/settings/automouse/startup/powerscene。
    // 返回 ToggleStarted/Queued/Discarded* 状态供自动化仲裁判断。
    public static int ToggleFromTray(bool? enabled, string source)
    {
        return ToggleFromTray(enabled, source, null,
            SourcePriority(source), false);
    }

    // 带完成回调版（设置页目标触控板操作用）：回调收到实际验证
    // 结果；请求被仲裁/被拒丢弃时回调同样收到 false，不悬空。
    public static int ToggleFromTray(bool? enabled, string source,
        Action<bool> done)
    {
        return ToggleFromTray(enabled, source, done,
            SourcePriority(source), false);
    }

    // 抢锁与入队在同一 pendingLock 临界区闭环：空闲则直接抢锁
    // 并登记当前目标启动；忙则按 ShouldReplacePending 仲裁入队
    // ——手动覆盖自动化排队、自动化不覆盖手动排队、同手动级
    // 最新意图胜、异源自动化按等级定唯一目标；本轮操作已被
    // 权限拒绝时后到请求直接丢弃（释放时统一提示）。这样释放
    // 与入队无论谁先谁后都不会丢请求或误执行被拒后的请求。
    private static int ToggleFromTray(bool? enabled, string source,
        Action<bool> done, int priority, bool force)
    {
        int status;
        bool queuedBehindGeneric = false;
        Action<bool> overwrittenDone = null;
        Action<bool> droppedOverflowDone = null;
        lock (pendingLock)
        {
            if (trayExiting)
            {
                // 退出中：不抢锁不入队，回调在锁外通知失败
                status = ToggleDiscardedByExit;
            }
            else
            {
            // 手动操作到达即取消旧的自动化 force 待重跑：
            // 手动意图更新，force 不得在手动执行完后翻回去
            if (priority == PriorityManual && !force)
            {
                automationForceRerun = false;
                lastManualActionTick = Environment.TickCount;
                hasManualActionTick = true;
            }
            if (operationState == 0)
            {
                operationState = OperationTouchpad;
                RegisterOperationTargetLocked(enabled);
                status = ToggleStarted;
            }
            else if (pendingBlockedByDenial)
            {
                // 本轮已被拒：丢弃并标记，释放时统一提示+通知回调
                pendingDroppedByDenial = true;
                // 回调队列有界：权限拒绝期间连按上千次也不能
                // 无限攒闭包；超限的回调在锁外立即通知（见下）
                if (done != null && pendingDroppedDones.Count < 64)
                    pendingDroppedDones.Add(done);
                else if (done != null)
                    droppedOverflowDone = done;
                status = ToggleDiscardedByDenial;
            }
            else if (hasPending && !ShouldReplacePending(
                priority, source,
                enabled.HasValue ? enabled.Value : false,
                pendingPriority, pendingSource, pendingTargetEnabled))
            {
                // 自动化不覆盖已排队手动、异源自动化低等级不
                // 覆盖高等级唯一目标（见 ShouldReplacePending）
                status = ToggleDiscardedByPriority;
            }
            else
            {
                // 排队目标推算：显式 enable/disable 直接覆盖；
                // toggle 同级已有排队时翻排队目标/奇偶（连按奇偶
                // 正确），覆盖低优先级排队时翻正在执行的操作
                // 目标（被覆盖的自动化目标不作数）；当前目标未知
                // （toggle 尚未定目标/通用操作中）时只记翻转奇偶，
                // 等 ToggleCore 定目标或释放时按新鲜状态解析，
                // 绝不拿可能已漂移的最近已知状态猜方向。
                // UI 线程绝不为推算目标同步查 WMI。
                bool target = false;
                bool derived = false;
                bool odd = false;
                if (enabled.HasValue) target = enabled.Value;
                else if (hasPending && priority == pendingPriority)
                {
                    if (pendingToggleDerived)
                    {
                        derived = true;
                        odd = !pendingToggleOdd;
                    }
                    else target = !pendingTargetEnabled;
                }
                else if (hasOperationTarget)
                    target = !operationTargetEnabled;
                else { derived = true; odd = true; }
                if (hasPending) overwrittenDone = pendingDone;
                hasPending = true;
                pendingTargetEnabled = target;
                pendingToggleDerived = derived;
                pendingToggleOdd = odd;
                pendingSource = source;
                pendingPriority = priority;
                pendingDone = done;
                queuedBehindGeneric = operationState == OperationGeneric;
                status = ToggleQueued;
            }
            }
        }
        if (overwrittenDone != null) InvokeDone(overwrittenDone, false);
        if (droppedOverflowDone != null)
            InvokeDone(droppedOverflowDone, false);
        if (status == ToggleStarted)
        {
            // toggle 不在入口定目标：把 null 交给后台 ToggleCore，
            // 它本来就要 ResolveDevice+查操作前状态，用新鲜状态
            // 定目标后不再漂移；状态未知时仍按开启记失败并取消。
            if (!StartToggleWorker(enabled, source, done))
            {
                // worker 没起来：操作锁不能卡死。先释放排空
                // 期间新到的排队请求，再回调本请求失败（恰好
                // 一次），气泡明确提示，不假装已受理
                ReleaseOperationAndDrainPending(false);
                InvokeDone(done, false);
                ShowBalloon(4000,
                    I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"),
                    ToolTipIcon.Warning);
                status = ToggleDiscardedByExit;
            }
        }
        else if (status == ToggleDiscardedByPriority
            || status == ToggleDiscardedByExit)
        {
            InvokeDone(done, false);
        }
        else if (queuedBehindGeneric)
        {
            // 被通用设备/恢复操作挡住时明确气泡提示已排队；
            // 被触控板操作本身挡住（快速连按）静默排队，不刷屏
            ShowBalloon(3000, I18n.T("操作进行中，请稍候。"), ToolTipIcon.Info);
        }
        return status;
    }

    // 启动触控板操作后台线程。调用前必须已在 pendingLock 内取得
    // 全局操作锁并登记当前目标（ToggleFromTray 直接抢锁，或
    // ReleaseOperationAndDrainPending 移交排队请求时登记）。
    // enabled 为 null 表示 toggle：目标由 ToggleCore 按新鲜状态决定。
    // 跨进程操作锁在 worker 线程内等待取得（CLI 持锁时排队等待，
    // 不并发）；等待超时记失败并明确提示，不假报成功。
    private static bool StartToggleWorker(bool? enabled, string source,
        Action<bool> done)
    {
        UiPost(delegate
        {
            trayOperating = true;
            SetStatusMenuText(I18n.T("触控板状态：正在操作…"));
            if (enableMenuItem != null) enableMenuItem.Enabled = false;
            if (disableMenuItem != null) disableMenuItem.Enabled = false;
            if (notifyIcon != null) notifyIcon.Text = SafeTrayText(I18n.T("触控板：正在操作…"));
        });
        Thread worker = new Thread(delegate()
        {
            int result = 1; // 0 成功 1 失败 3 权限被拒绝
            bool recorded = false;
            try
            {
                Mutex crossMutex;
                if (!TryAcquireCrossProcessOperation(out crossMutex, 180000))
                {
                    RecordOperationHistory(
                        cachedDevice == null ? "" : cachedDevice.Name,
                        "触控板", enabled.HasValue ? enabled.Value : true,
                        false, source);
                    recorded = true;
                    ShowBalloon(4000,
                        I18n.T("另一个 DevicePilot 进程正在操作设备，请稍候再试。"),
                        ToolTipIcon.Warning);
                }
                else
                {
                    try { result = ToggleCore(enabled, source, ref recorded); }
                    finally { ReleaseCrossProcessOperation(crossMutex); }
                }
            }
            catch (Exception ex)
            {
                // 异常发生在记录之前（如扫描抛错）也要留一条失败记录
                if (!recorded)
                    RecordOperationHistory(
                        cachedDevice == null ? "" : cachedDevice.Name,
                        "触控板", enabled.HasValue ? enabled.Value : true,
                        false, source);
                LogError("托盘操作异常：" + ex.Message);
                ShowBalloon(4000, String.Format(I18n.T("出错：{0}。建议：查看日志后重试。"), ex.Message),
                    ToolTipIcon.Error);
            }
            finally
            {
                UiPost(delegate
                {
                    trayOperating = false;
                    currentStateKey = null;
                    UpdateTrayState();
                    SettingsForm.RefreshIfOpen();
                });
                // 先释放全局锁并排空排队请求，再回调本请求：
                // 回调里再发起操作/换目标不会被本轮未释放的锁
                // 挡住或误排队；回调恰好一次（启动失败路径由
                // 调用方回调，本 finally 不会执行）。权限被拒
                // 时清队+丢弃拒绝后入队的请求。无排队请求时
                // 复查外接鼠标边沿对齐（操作期间插拔的边沿在
                // 此消费）；被拒时不复查，避免连环弹 UAC
                bool drained = ReleaseOperationAndDrainPending(
                    result == 3);
                InvokeDone(done, result == 0);
                if (!drained && result != 3
                    && Config.AutoDisableWithMouse)
                    CheckExternalMouseAsync(false, false);
            }
        });
        worker.IsBackground = true;
        if (TryStartThread(worker, "触控板操作")) return true;
        // 启动失败：复位 UI 操作中标记（排队移交时调用方随后
        // 释放排空，新 worker 的标记投递排在本复位之后）；
        // 操作锁回滚与本请求回调由调用方负责，不在此递归释放
        UiPost(delegate
        {
            trayOperating = false;
            currentStateKey = null;
            UpdateTrayState();
            SettingsForm.RefreshIfOpen();
        });
        return false;
    }

    // 自动化执行前复验（采集最新物理状态后走纯逻辑判定）：
    // 排队/等跨进程锁期间状态已变或异源强约束成立时返回
    // false，调用方跳过下发。手动来源恒为 true 不复验。
    private static bool RevalidateAutomationTarget(string source,
        bool targetEnabled)
    {
        if (source != "automouse" && source != "powerscene"
            && source != "startup") return true;
        bool mousePresent = false;
        bool mouseKnown = Config.AutoDisableWithMouse
            && TryIsExternalMousePresent(out mousePresent);
        bool powerKnown = false;
        string currentPowerRule = null;
        try
        {
            PowerLineStatus status =
                SystemInformation.PowerStatus.PowerLineStatus;
            if (status != PowerLineStatus.Unknown)
            {
                powerKnown = true;
                currentPowerRule = status == PowerLineStatus.Online
                    ? Config.PowerPluggedTouchpad
                    : Config.PowerBatteryTouchpad;
            }
        }
        catch { }
        return AutomationTargetStillValid(source, targetEnabled,
            Config.AutoDisableWithMouse, mouseKnown, mousePresent,
            powerKnown, currentPowerRule, Config.StartupState);
    }

    // 返回 0 成功 1 失败 3 权限被拒绝（调用方据此清排队请求）
    private static int ToggleCore(bool? requested, string source, ref bool recorded)
    {
        string error;
        DeviceCandidate device = ResolveDevice(out error);
        if (device == null)
        {
            RecordOperationHistory("", "触控板",
                requested.HasValue ? requested.Value : true, false, source);
            recorded = true;
            ShowBalloon(4000, String.Format(
                I18n.T("{0}当前状态未知。建议：右键图标重新扫描设备，或在设置里手动选择。"), error),
                ToolTipIcon.Warning);
            return 1;
        }
        int before = GetDeviceCode(device.Id);
        // toggle 在此按新鲜状态定显式目标，之后全程按此目标验证
        bool enabled = requested.HasValue ? requested.Value : before != 0;
        // 状态已知时登记当前目标并解析排队 toggle 的奇偶；
        // 状态未知将取消操作，排队 toggle 保持未解析，释放时
        // 按届时新鲜状态处理
        if (before == 0 || before == 22)
            ResolvePendingToggleTarget(enabled);
        if (before != 0 && before != 22)
        {
            // 状态未知时不盲目切换，避免误操作
            RecordOperationHistory(device.Name, "触控板", enabled, false, source);
            recorded = true;
            ShowBalloon(4000, String.Format(
                I18n.T("触控板状态未知（ProblemCode={0}），已取消操作。建议：右键图标重新扫描设备，或在设备管理器中检查驱动。"), before),
                ToolTipIcon.Warning);
            ClearCachedDevice();
            return 1;
        }
        if ((source == "powerscene" || source == "automouse"
                || source == "startup")
            && (before == 0) == enabled)
        {
            // 已达目标：不调用设备操作、不记最近操作、不发气泡。
            // recorded 置 true 表示已处理完毕，异常路径也不补记失败。
            // 开机默认排队期间已被手动/自动化带到目标时同样跳过，
            // 不补一次冗余操作与历史记录
            Log("自动化：触控板已处于目标状态，不重复操作");
            recorded = true;
            return 0;
        }
        if (!RevalidateAutomationTarget(source, enabled))
        {
            // 目标已过期（物理状态/规则/选项在排队期间已变，
            // 或异源强约束成立）：跳过下发、不记最近操作，
            // 不把过期自动化翻到手动/更新边沿的结果上
            Log("自动化：目标已过期或被强约束仲裁，跳过操作（来源 "
                + source + "）");
            recorded = true;
            return 0;
        }
        int code = RequestSetState(enabled, true, device.Id);
        if (code == 3)
        {
            RecordOperationHistory(device.Name, "触控板", enabled, false, source);
            recorded = true;
            // 权限被拒绝后清掉排队请求，绝不紧接着再弹一次 UAC
            ClearPendingTouchpadRequest();
            ShowBalloon(4000, String.Format(
                I18n.T("权限不足，操作已取消。当前状态：{0}。建议：重新运行 Install-Exe.cmd，或在设置里切换权限模式。"),
                UiStateText(before)), ToolTipIcon.Warning);
            return 3;
        }
        if (code != 0)
        {
            RecordOperationHistory(device.Name, "触控板", enabled, false, source);
            recorded = true;
            ShowBalloon(4000, String.Format(
                I18n.T("操作失败，详情见日志。当前状态：{0}。建议：右键图标查看日志，或用设备管理器手动恢复。"),
                UiStateText(GetDeviceCode(device.Id))), ToolTipIcon.Warning);
            return 1;
        }

        // 等实际状态到达显式目标并验证，不以 API 返回值作为成功依据；
        // 外部把状态改到目标值同样算确认，不会等满 70 秒假报未确认
        int expected = enabled ? 0 : 22;
        bool done = false;
        bool deviceLost = false;
        int missingCount = 0;
        // 单调计时：系统时钟被改（NTP/手动）不影响验证窗口，
        // 墙钟截止会让等待被拉长或提前结束误报未确认
        Stopwatch verifyWatch = Stopwatch.StartNew();
        while (verifyWatch.ElapsedMilliseconds < 70000)
        {
            Thread.Sleep(400);
            int now = GetDeviceCode(device.Id);
            if (now == expected) { done = true; break; }
            if (now == -1)
            {
                // 连续读不到设备：判定设备消失/驱动重载，停止等待并明确提示
                if (++missingCount >= 8) { deviceLost = true; break; }
            }
            else missingCount = 0;
        }
        // 终局复查：最后一轮 Sleep 期间状态刚到达目标时，
        // 循环条件先退出会误报未确认；以实际状态为准再查一次
        if (!done && !deviceLost)
            done = GetDeviceCode(device.Id) == expected;
        // 成功只认实际状态到达目标；消失/未确认一律记失败，不报假成功
        RecordOperationHistory(device.Name, "触控板", enabled, done, source);
        recorded = true;
        if (done)
            ShowBalloon(2000, String.Format(I18n.T("触控板{0}"), UiStateText(expected)), ToolTipIcon.Info);
        else if (deviceLost)
        {
            ClearCachedDevice();
            ShowBalloon(4000, I18n.T("操作期间设备消失或驱动重载，当前状态未知。建议：右键图标重新扫描设备，或在设备管理器中检查。"),
                ToolTipIcon.Warning);
        }
        else
            ShowBalloon(4000, String.Format(
                I18n.T("操作未确认，可能仍在处理中。当前实际状态：{0}。建议：稍等片刻看图标状态，或查看日志。"),
                UiStateText(GetDeviceCode(device.Id))), ToolTipIcon.Warning);
        return done ? 0 : 1;
    }

    // 显式刷新（操作完成/重新显示/语言切换/菜单打开等）：
    // 查询一律放后台线程，UI 线程绝不为状态刷新同步查 WMI
    // （全量扫描可能数秒，会冻住菜单与快捷键响应）。不做单飞
    // 丢弃：操作完成后的显式刷新必须执行，不能被操作前开始的
    // 周期查询吞掉；查询在 trayQueryLock 内串行、序号在锁内
    // 分配，ApplyTrayState 按序号丢弃旧结果。
    public static void UpdateTrayState()
    {
        if (notifyIcon == null || trayExiting) return;
        QueueTrayStateQuery();
    }

    // 周期刷新（4 秒定时器/菜单打开）：单飞，上一轮没查完
    // 不叠加新一轮；主图标隐藏时不查（重新显示时显式刷新）
    private static void UpdateTrayStateAsync()
    {
        if (notifyIcon == null || !Config.ShowTrayIcon || trayExiting)
            return;
        if (Interlocked.CompareExchange(ref trayStateRefreshFlag, 1, 0) != 0)
            return;
        QueueTrayStateQuery(delegate
        {
            Interlocked.Exchange(ref trayStateRefreshFlag, 0);
        });
    }

    private static void QueueTrayStateQuery()
    {
        QueueTrayStateQuery(null);
    }

    private static void QueueTrayStateQuery(Action done)
    {
        // 序号与其它两条路径统一：发起时同锁分配，执行顺序
        // 与完成顺序如何交错，旧发起的结果都不会覆盖新状态
        int seq = NextTrayQuerySeq();
        if (!TryQueueWorkItem(delegate
        {
            try
            {
                lock (trayQueryLock)
                {
                    DeviceCandidate device; int code;
                    if (QueryTrayState(out device, out code))
                    {
                        DeviceCandidate capturedDevice = device;
                        int capturedCode = code;
                        UiPost(delegate
                        {
                            ApplyTrayState(capturedDevice, capturedCode, seq);
                        });
                    }
                }
            }
            catch { }
            finally { if (done != null) done(); }
        }, "托盘状态查询"))
            // 投递失败也要执行 done：周期刷新单飞标志靠它
            // 复位，不复位则托盘状态永久停更
            if (done != null) done();
    }

    // 查询当前触控板设备与状态码（可能做 WMI/全量扫描，调用方负责
    // 放后台或接受同步等待；须持 trayQueryLock 防并发扫描改缓存）。
    // 返回 false 表示主图标隐藏、无需应用。
    private static bool QueryTrayState(out DeviceCandidate device, out int code)
    {
        device = cachedDevice; code = -1;
        ticksSinceScan++;
        // 主图标隐藏时没人看状态，停掉周期扫描与状态查询；
        // 重新显示时 SetTrayIconVisible 会立即刷新一次
        if (!Config.ShowTrayIcon) return false;
        // 平时只读缓存设备的状态码（单次 WMI 查询，有界），设备读不到
        // 或每约 60 秒才全量扫描，兼顾自动重新识别与空闲 CPU 占用。
        code = device == null ? -1 : GetDeviceCode(device.Id);
        // 扫描失败/未识别时指数退避：间隔 60s→120s→240s→上限 300s，
        // 成功即重置，避免 WMI 异常时每 4 秒重试全量扫描刷日志。
        int scanInterval = scanFailureStreak <= 0 ? 15
            : Math.Min(75, 15 << Math.Min(scanFailureStreak, 3));
        bool needScan = ticksSinceScan >= scanInterval
            || (code == -1 && device != null && ticksSinceScan >= 3
                && scanFailureStreak == 0);
        // busy 时只刷新图标状态，不做全量扫描，避免与正在执行的操作
        // 并发改 cachedDevice/配置；操作结束后下一 tick 自然补扫
        if (needScan && operationState == 0)
        {
            // 先重置计数：扫描抛异常时也不会下一 tick 立刻重试
            ticksSinceScan = 0;
            try
            {
                string error;
                device = ResolveDevice(out error);
                code = device == null ? -1 : GetDeviceCode(device.Id);
                if (device != null && code != -1) scanFailureStreak = 0;
                else scanFailureStreak++;
            }
            catch (Exception ex)
            {
                scanFailureStreak++;
                LogWarn("托盘状态扫描失败（连续 " + scanFailureStreak
                    + " 次，退避中）：" + ex.Message);
            }
        }
        return true;
    }

    // 把查询结果应用到托盘图标/tooltip/菜单（只在 UI 线程调用）。
    // seq 为查询序号：比已应用结果旧的直接丢弃，防异步旧结果覆盖
    // 操作完成后的新状态。
    private static void ApplyTrayState(DeviceCandidate device, int code, int seq)
    {
        if (notifyIcon == null || seq < trayAppliedSeq) return;
        trayAppliedSeq = seq;
        bool hotkeyActive = TouchpadHotkeyActive();
        string stateKey = code + "/" + TaskbarIsLight() + "/"
            + A11y.HighContrast + "/" + I18n.Current + "/"
            + Config.ClickButton + "/"
            + (hotkeyActive ? Config.TouchpadHotkeyText() : "") + "/"
            + (device == null ? "" : device.Id);
        if (stateKey == currentStateKey && notifyIcon.Icon != null) return;
        Icon oldIcon = notifyIcon.Icon;
        IntPtr oldHandle = currentIconHandle;
        IntPtr newHandle;
        Icon newIcon;
        try { newIcon = NewStateIcon(code, out newHandle); }
        catch (Exception ex)
        {
            // 创建失败不更新状态键：旧图标保留，下轮刷新重试，
            // 不留「状态键已新、图标还是旧」的假同步
            LogError("托盘状态图标创建失败：" + ex.Message);
            return;
        }
        try { notifyIcon.Icon = newIcon; }
        catch (Exception ex)
        {
            try { newIcon.Dispose(); } catch { }
            if (newHandle != IntPtr.Zero) DestroyIcon(newHandle);
            LogError("托盘状态图标赋值失败：" + ex.Message);
            return;
        }
        // 成功赋值后才更新状态键与当前句柄，再释放旧图标/句柄
        currentStateKey = stateKey;
        currentIconHandle = newHandle;
        if (oldIcon != null) try { oldIcon.Dispose(); } catch { }
        if (oldHandle != IntPtr.Zero && oldHandle != newHandle)
            DestroyIcon(oldHandle);

        // 操作进行中只更新图标，不覆盖「正在操作」tooltip 与
        // 状态行：状态码中途变化不等于操作已完成确认，完成时
        // StartToggleWorker 会清状态键强制刷新最终文案
        if (trayOperating) return;
        // tooltip 简洁三要素：状态 + 点击方式 + 快捷键
        // （快捷键非真可用时不提组合键）
        bool leftClick = Config.ClickButton == "left";
        notifyIcon.Text = SafeTrayText(device == null
            ? I18n.T("触控板：未识别")
            : hotkeyActive
                ? String.Format(I18n.T(leftClick
                    ? "触控板：{0}（左键或 {1} 切换）"
                    : "触控板：{0}（中键或 {1} 切换）"),
                    UiStateText(code), Config.TouchpadHotkeyText())
                : String.Format(I18n.T(leftClick
                    ? "触控板：{0}（左键单击切换）"
                    : "触控板：{0}（中键单击切换）"), UiStateText(code)));
        // 已生效的一项禁用（与类别菜单一致），状态未知时两项都可点
        // 保留恢复入口（操作进行中已在上面 return，不覆盖禁用态）
        if (enableMenuItem != null) enableMenuItem.Enabled = code != 0;
        if (disableMenuItem != null) disableMenuItem.Enabled = code != 22;
        if (statusMenuItem == null) return;
        SetStatusMenuText(device == null
            ? I18n.T("触控板状态：未识别")
            : hotkeyActive
                ? String.Format(I18n.T("触控板状态：{0} · {1}"),
                    UiStateText(code), Config.TouchpadHotkeyText())
                : String.Format(I18n.T("触控板状态：{0}"), UiStateText(code)));
    }

    // 当前触控板状态码（用托盘缓存设备，读不到返回 -1）
    public static int CurrentTouchpadCode()
    {
        DeviceCandidate device = cachedDevice;
        return device == null ? -1 : GetDeviceCode(device.Id);
    }

    // 后台补齐触控板缓存（设置窗口单独打开时状态卡不显示未识别）
    public static void EnsureTouchpadCacheAsync(Action done)
    {
        if (cachedDevice != null) { if (done != null) done(); return; }
        if (!TryQueueWorkItem(delegate
        {
            try { string error; ResolveDevice(out error); }
            catch (Exception ex) { LogWarn("后台补齐触控板缓存失败：" + ex.Message); }
            if (done != null) UiPost(done);
        }, "后台补齐触控板缓存"))
            if (done != null) UiPost(done);
    }

    // 读 Personalize 深浅色：valueName 区分系统（任务栏/托盘
    // 菜单，SystemUsesLightTheme）与应用（设置窗，
    // AppsUseLightTheme），两者可独立设置不能混用。
    private static bool ReadPersonalizeLight(string valueName)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object value = key == null ? null : key.GetValue(valueName);
                // 值缺失（旧系统/未设置）按浅色：Windows 默认
                // 应用浅色、任务栏在 Win10 默认深色由系统写入
                // 明确值，缺失时回退浅色与应用口径一致；
                // 任务栏缺失极少见，主题事件会再刷新
                if (value == null)
                    return valueName == "AppsUseLightTheme";
                return Convert.ToInt32(value) == 1;
            }
        }
        catch { return valueName == "AppsUseLightTheme"; }
    }

    public static bool TaskbarIsLight()
    {
        return CachedThemeLight(true);
    }

    // 设置窗深浅色跟随应用主题（AppsUseLightTheme），
    // 与任务栏主题独立；托盘菜单保持 SystemUsesLightTheme
    public static bool AppsIsLight()
    {
        return CachedThemeLight(false);
    }

    // 60 秒缓存（TickCount 回绕用无符号差值处理）；主题切换事件
    // 会主动失效缓存，见 RunTray 的 UserPreferenceChanged 订阅。
    // 读注册表在锁外，写回前校验代次：失效后迟到的旧读
    // 不回填覆盖新状态。
    private static bool CachedThemeLight(bool system)
    {
        int now = Environment.TickCount;
        int generation;
        lock (themeCacheLock)
        {
            bool? cache = system ? taskbarLightCache : appsLightCache;
            int tick = system ? taskbarLightCacheTick : appsLightCacheTick;
            if (cache.HasValue
                && unchecked(now - tick) < 60000
                && unchecked(now - tick) >= 0)
                return cache.Value;
            generation = themeCacheGeneration;
        }
        bool light = ReadPersonalizeLight(system
            ? "SystemUsesLightTheme" : "AppsUseLightTheme");
        lock (themeCacheLock)
        {
            if (generation == themeCacheGeneration)
            {
                if (system)
                {
                    taskbarLightCache = light;
                    taskbarLightCacheTick = now;
                }
                else
                {
                    appsLightCache = light;
                    appsLightCacheTick = now;
                }
            }
        }
        return light;
    }

    // 主题/系统偏好变化时失效深浅色缓存，下一次读取重读注册表
    public static void InvalidateTaskbarThemeCache()
    {
        lock (themeCacheLock)
        {
            taskbarLightCache = null;
            appsLightCache = null;
            themeCacheGeneration++;
        }
    }

    public static Color SystemAccentColor(){try{using(RegistryKey k=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM")){object v=k==null?null:k.GetValue("ColorizationColor");if(v!=null){uint c=Convert.ToUInt32(v);return Color.FromArgb(255,(int)((c>>16)&255),(int)((c>>8)&255),(int)(c&255));}}}catch{}return Color.FromArgb(10,132,255);}

    // 托盘图标线条色（纯逻辑版）：高对比度用系统 WindowText，
    // 普通模式按任务栏深浅用近黑/纯白，与菜单主题同一口径
    private static Color TrayIconLineColor(bool highContrast, bool light,
        Color windowText)
    {
        if (highContrast)
            return Color.FromArgb(255, windowText.R, windowText.G,
                windowText.B);
        int rgb = light ? 32 : 255;
        return Color.FromArgb(255, rgb, rgb, rgb);
    }

    private static Color TrayIconLineColor()
    {
        return TrayIconLineColor(A11y.HighContrast, TaskbarIsLight(),
            SystemColors.WindowText);
    }

    // 线条简约风格图标（同 Wi-Fi、音量图标）：图形撑满画布，
    // 圆角矩形触控板面 + 下方左右按键分隔。
    // 开启和关闭都用纯色实线，关闭只靠带留白切口的斜线区分。
    // 创建状态图标并经 out 传回句柄：FromHandle 失败时销毁
    // 句柄不泄漏，currentIconHandle 只由调用方赋值成功后更新
    private static Icon NewStateIcon(int code, out IntPtr handle)
    {
        handle = IntPtr.Zero;
        using (Bitmap bitmap = new Bitmap(32, 32))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                Color lineColor = TrayIconLineColor();

                using (Pen pen = new Pen(lineColor, 2.4f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    using (GraphicsPath path = new GraphicsPath())
                    {
                        // 宽 26（旧 27 外框只剩 1.3px 留白，比其它四类
                        // 图标大一圈）；与类别图标同一套光学尺寸
                        float x = 3f, y = 6f, w = 26f, h = 20f, d = 10f;
                        path.AddArc(x, y, d, d, 180, 90);
                        path.AddArc(x + w - d, y, d, d, 270, 90);
                        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                        path.AddArc(x, y + h - d, d, d, 90, 90);
                        path.CloseFigure();
                        graphics.DrawPath(pen, path);
                    }
                    // 按键分隔线用平头端点落在轮廓上，圆头会探出
                    // 轮廓外 1.2px，16px 时两侧各多一个小凸起
                    using (Pen divider = new Pen(lineColor, 2.4f))
                    {
                        divider.StartCap = LineCap.Flat;
                        divider.EndCap = LineCap.Flat;
                        graphics.DrawLine(divider, 3f, 20f, 29f, 20f);
                        graphics.DrawLine(divider, 16f, 20f, 16f, 26f);
                    }
                }

                // 状态未知画问号、关闭画全斜线，与类别图标共用
                // DrawQuestionMark/DrawSlashMark 同一套手法
                if (code != 0 && code != 22)
                    DrawQuestionMark(graphics, lineColor);
                if (code == 22)
                    DrawSlashMark(graphics, lineColor, false);
            }
            handle = bitmap.GetHicon();
            try { return Icon.FromHandle(handle); }
            catch
            {
                DestroyIcon(handle);
                handle = IntPtr.Zero;
                throw;
            }
        }
    }

    // 睡眠唤醒后重注册：返回总开关关、无全局绑定或至少一个
    // 全局绑定注册成功；全部失败时调用方据此提示，不假报可用
    public static bool ReregisterHotkey()
    {
        if (hotkeyWindow == null) { HotkeyRegistered = false; return false; }
        RefreshDeviceHotkeys();
        return !Config.HotkeyEnabled || HotkeyRegistered
            || EnabledGlobalHotkeyCount() == 0;
    }

    // 触控板组合键此刻是否真能按：总开关开、绑定已启用+全局、
    // 且已注册成功。托盘提示/启动气泡只在此为真时提组合键，
    // 停用/仅设置窗口内/注册失败时不冒充可用。
    public static bool TouchpadHotkeyActive()
    {
        return Config.HotkeyEnabled
            && Config.HasEnabledGlobalTouchpadHotkey()
            && IsDeviceHotkeyRegistered(Config.DeviceId);
    }

    // 已启用+全局作用域的绑定数（注册反馈的应注册数）
    public static int EnabledGlobalHotkeyCount()
    {
        int count = 0;
        foreach (KeyValuePair<string,string> pair
            in Config.SnapshotDeviceHotkeys())
        {
            string[] parts = pair.Value.Split(',');
            if (parts.Length >= 4 && parts[2] == "1" && parts[3] == "1")
                count++;
        }
        return count;
    }

    // 实际注册成功的全局绑定数（与应注册数差即失败数）
    public static int RegisteredHotkeyCount
    {
        get { return deviceHotkeyIds.Count; }
    }

    // 快捷键冲突查重（录制评估/启用/改作用域/旧版迁移共用同一
    // 口径）：已启用、其它设备、同组合即冲突，不分作用域——全局
    // 与仅设置窗口内同组合在设置窗打开时会双触发两个设备。
    // 返回冲突设备 ID，无冲突返回 null。
    public static string FindEnabledHotkeyConflict(
        string excludeDeviceId, int modifiers, int key)
    {
        foreach (KeyValuePair<string,string> pair
            in Config.SnapshotDeviceHotkeys())
        {
            if (String.Equals(pair.Key, excludeDeviceId,
                    StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = pair.Value.Split(',');
            int mods, vk;
            if (parts.Length >= 4 && parts[3] == "1"
                && Int32.TryParse(parts[0], out mods)
                && Int32.TryParse(parts[1], out vk)
                && mods == modifiers && vk == key)
                return pair.Key;
        }
        return null;
    }

    // 按组合查已启用绑定（设置窗口内仲裁用）：同组合重复绑定
    // （导入/手改配置）时优先返回全局作用域，调用方吞掉窗口
    // 按键只让 WM_HOTKEY 触发一个设备，不与本地绑定双触发。
    public static bool TryFindEnabledHotkey(int modifiers, int key,
        out string deviceId, out bool global)
    {
        deviceId = null; global = false;
        foreach (KeyValuePair<string,string> pair
            in Config.SnapshotDeviceHotkeys())
        {
            string[] parts = pair.Value.Split(',');
            int mods, vk;
            if (parts.Length < 4 || parts[3] != "1"
                || !Int32.TryParse(parts[0], out mods)
                || !Int32.TryParse(parts[1], out vk)
                || mods != modifiers || vk != key) continue;
            if (parts[2] == "1")
            {
                deviceId = pair.Key; global = true;
                return true;
            }
            if (deviceId == null) deviceId = pair.Key;
        }
        return deviceId != null;
    }

    // 系统保留组合：注册必然失败或根本送不到应用（Ctrl+Alt+Del、
    // Win+L 等多数在到达前就被系统截走，此处防御性列出，到了就
    // 明确提示；其余 Win 组合由全局试注册判定）
    public static bool IsSystemReservedHotkey(int modifiers, int key)
    {
        if (key == (int)Keys.F12) return true; // F12 为调试器保留
        if (modifiers == 3 && key == (int)Keys.Delete) return true;      // Ctrl+Alt+Del
        if (modifiers == 1 && (key == (int)Keys.Tab
            || key == (int)Keys.Escape)) return true;                    // Alt+Tab/Esc
        if (modifiers == 2 && key == (int)Keys.Escape) return true;      // Ctrl+Esc
        if (modifiers == 6 && key == (int)Keys.Escape) return true;      // Ctrl+Shift+Esc
        if (modifiers == 8 && (key == (int)Keys.L
            || key == (int)Keys.Tab)) return true;                       // Win+L 锁屏/Win+Tab 任务视图
        return false;
    }

    // 导入/启动重复组合检测：已启用绑定中同组合出现多次的组合键
    // 文案列表（提示用户修改，避免冲突绑定静默失效）
    public static List<string> FindDuplicateHotkeyCombos(AppConfig config)
    {
        Dictionary<string,int> counts = new Dictionary<string,int>();
        Dictionary<string,string> texts = new Dictionary<string,string>();
        foreach (KeyValuePair<string,string> pair
            in config.SnapshotDeviceHotkeys())
        {
            string[] parts = pair.Value.Split(',');
            int mods, vk;
            if (parts.Length < 4 || parts[3] != "1"
                || !Int32.TryParse(parts[0], out mods)
                || !Int32.TryParse(parts[1], out vk)) continue;
            string combo = mods + "," + vk;
            int count;
            counts.TryGetValue(combo, out count);
            counts[combo] = count + 1;
            texts[combo] = FormatHotkey(mods, vk);
        }
        List<string> duplicates = new List<string>();
        foreach (KeyValuePair<string,int> pair in counts)
            if (pair.Value > 1) duplicates.Add(texts[pair.Key]);
        duplicates.Sort(StringComparer.Ordinal);
        return duplicates;
    }

    // 全量重注册全局快捷键（UI 线程调用）：先注销全部并清映射，
    // 再按配置逐个注册。ID 段 0x5500 起（应用可用 0x0000-0xBFFF，
    // 最多 64 条不越界），与试注册 ID 0x5FFF 不重叠。重复组合
    // 只注册第一个、其余记日志跳过（注册也必然失败，明确区分
    // 于被其它程序占用）；非法绑定逐条跳过不影响其它绑定。
    // 独立设置进程无托盘窗口时直接返回，绑定已落盘，托盘启动
    // 时按配置注册。
    public static void RefreshDeviceHotkeys()
    {
        if (hotkeyWindow == null) return;
        hotkeyWindow.ClearRegistrations();
        deviceHotkeyIds.Clear();
        HotkeyRegistered = false;
        // 托盘 tooltip/状态行含快捷键文案：失效状态键，下一轮
        // 刷新按新注册结果重绘，不沿用旧组合冒充可用
        currentStateKey = null;
        if (hotkeysSuspendedForCapture) return;
        if (!Config.HotkeyEnabled) return;
        int next = 0x5500;
        HashSet<string> seenCombos = new HashSet<string>();
        foreach (KeyValuePair<string,string> pair
            in Config.SnapshotDeviceHotkeys())
        {
            string[] p = pair.Value.Split(','); int mods, key;
            if (p.Length < 4 || !Int32.TryParse(p[0], out mods)
                || !Int32.TryParse(p[1], out key)
                || p[2] != "1" || p[3] != "1"
                || mods < 1 || mods > 15
                || !AppConfig.IsValidHotkeyKey(key)) continue;
            if (!seenCombos.Add(mods + "," + key))
            {
                LogWarn("设备全局快捷键重复组合已跳过注册："
                    + pair.Key + " · " + FormatHotkey(mods, key));
                continue;
            }
            if (hotkeyWindow.RegisterDevice(next, pair.Key, mods, key))
            {
                deviceHotkeyIds[pair.Key] = next;
                HotkeyRegistered = true;
            }
            else LogWarn("设备全局快捷键注册失败（可能冲突）："
                + pair.Key + " · " + FormatHotkey(mods, key));
            next++;
        }
    }

    // 试注册一个全局组合键后立即注销：录制时实时判断是否被其它程序占用。
    // 录制期间本程序全部全局快捷键已挂起，不会与自身绑定误报冲突；
    // 试注册 ID 与设备快捷键 ID 段（0x5500 起）不重叠。组合本身
    // 非法直接判不可用，不拿非法参数去试注册。
    public static bool CanRegisterHotkey(int modifiers, int key, IntPtr hwnd)
    {
        if (modifiers < 1 || modifiers > 15
            || !AppConfig.IsValidHotkeyKey(key)) return false;
        if (hwnd == IntPtr.Zero) return true;
        const int testId = 0x5FFF;
        UnregisterHotKey(hwnd, testId);
        bool ok = RegisterHotKey(hwnd, testId,
            (uint)modifiers | 0x4000, (uint)key);
        if (ok) UnregisterHotKey(hwnd, testId);
        return ok;
    }

    public static bool IsDeviceHotkeyRegistered(string deviceId)
    {
        return deviceId != null && deviceHotkeyIds.ContainsKey(deviceId);
    }
    public static void BeginDeviceHotkeyCapture()
    {
        hotkeysSuspendedForCapture = true;
        RefreshDeviceHotkeys();
    }

    public static void EndDeviceHotkeyCapture()
    {
        hotkeysSuspendedForCapture = false;
        RefreshDeviceHotkeys();
    }

    // 组合键文案：修饰键固定序 Ctrl/Alt/Shift/Win，主键用友好名
    // （D1 显示 1、OemMinus 显示 -、Return 显示 Enter 等），
    // 录制提示/一览/托盘文案共用同一口径
    public static string FormatHotkey(int modifiers, int key)
    {
        StringBuilder text = new StringBuilder();
        if ((modifiers & 2) != 0) text.Append("Ctrl+");
        if ((modifiers & 1) != 0) text.Append("Alt+");
        if ((modifiers & 4) != 0) text.Append("Shift+");
        if ((modifiers & 8) != 0) text.Append("Win+");
        text.Append(FormatHotkeyKey(key));
        return text.ToString();
    }

    private static string FormatHotkeyKey(int key)
    {
        if (key >= (int)Keys.D0 && key <= (int)Keys.D9)
            return ((char)('0' + key - (int)Keys.D0)).ToString();
        if (key >= (int)Keys.NumPad0 && key <= (int)Keys.NumPad9)
            return "NumPad" + (key - (int)Keys.NumPad0);
        switch (key)
        {
            case 8: return "Backspace";
            case 13: return "Enter";
            case 19: return "Pause";
            case 20: return "CapsLock";
            case 27: return "Esc";
            case 32: return "Space";
            case 33: return "PageUp";
            case 34: return "PageDown";
            case 44: return "PrintScreen";
            case 91: return "Win";
            case 92: return "Win";
            case 106: return "NumPad*";
            case 107: return "NumPad+";
            case 109: return "NumPad-";
            case 110: return "NumPad.";
            case 111: return "NumPad/";
            case 144: return "NumLock";
            case 145: return "ScrollLock";
            case 186: return ";";
            case 187: return "=";
            case 188: return ",";
            case 189: return "-";
            case 190: return ".";
            case 191: return "/";
            case 192: return "`";
            case 219: return "[";
            case 220: return "\\";
            case 221: return "]";
            case 222: return "'";
            case 226: return "<";
            default: return ((Keys)key).ToString();
        }
    }
    // 通用设备操作在后台串行执行，与触控板通道共用全局操作锁；
    // 忙时直接拒绝（返回 false，调用方气泡提示），不排队连环触发 UAC。
    // 触控板排队请求在本次操作释放锁时自动执行，不会丢失。
    public static bool RunDeviceOperationAsync(string id, bool enabled, Action<int> done)
    {
        return RunDeviceOperationAsync(id, enabled, done, "tray", null, null);
    }

    // source/name/category 供历史记录；name 为空时后台按 ID 查显示名（不记 ID）。
    // enabled 为 null 表示 toggle：目标在拿到操作锁+跨进程锁后
    // 按新鲜状态决定，绝不在锁外先读状态再下发——锁外读到的
    // 状态可能已被刚完成的操作改变，toggle 方向随之算反。
    public static bool RunDeviceOperationAsync(string id, bool? enabled,
        Action<int> done, string source, string name, string category)
    {
        if (!TryAcquireOperation(OperationGeneric)) return false;
        Thread worker = new Thread(delegate()
        {
            int result = 1;
            string displayName = name, displayCategory = category;
            Mutex crossMutex = null;
            try
            {
                // 跨进程操作锁：CLI 持锁时等待串行，不并发操作；
                // 等待超时按失败记历史并明确提示，不假报成功
                if (!TryAcquireCrossProcessOperation(out crossMutex, 180000))
                {
                    if (String.IsNullOrEmpty(displayName))
                        LookupDeviceDisplay(id, out displayName, out displayCategory);
                    RecordOperationHistory(displayName, displayCategory,
                        enabled.HasValue ? enabled.Value : true, false, source);
                    ShowBalloon(4000,
                        I18n.T("另一个 DevicePilot 进程正在操作设备，请稍候再试。"),
                        ToolTipIcon.Warning);
                    result = 1;
                }
                else
                {
                    if (String.IsNullOrEmpty(displayName))
                        LookupDeviceDisplay(id, out displayName, out displayCategory);
                    bool targetEnabled;
                    bool stateUnknown = false;
                    if (enabled.HasValue) targetEnabled = enabled.Value;
                    else
                    {
                        int state = GetDeviceCode(id);
                        if (state != 0 && state != 22)
                        {
                            // 状态未知不盲目切换：按「开启」目标记失败
                            // （与触控板未知定开启一致），回调通知失败
                            LogWarn("设备快捷键未执行，设备状态未知：" + id);
                            RecordOperationHistory(displayName, displayCategory,
                                true, false, source);
                            stateUnknown = true;
                            targetEnabled = true;
                        }
                        else targetEnabled = state == 22;
                    }
                    if (!stateUnknown)
                    {
                        try { result = SetPnpDeviceState(id, targetEnabled); }
                        catch (Exception ex)
                        {
                            LogError("设备操作异常：" + ex.Message);
                            result = 1;
                        }
                        // SetPnpDeviceState 已按实际状态验证，result 即验证结果
                        RecordOperationHistory(displayName, displayCategory,
                            targetEnabled, result == 0, source);
                        if (result == 0)
                        {
                            // 按验证结果更新类别缓存，图标/tooltip 立即按新汇总
                            // 状态重绘，不等下一轮周期扫描（托盘菜单、设备快捷键、
                            // 设置窗口三条操作路径都走这里，中央处理不漏）
                            lock (categoryCacheLock)
                            {
                                foreach (List<DeviceCandidate> devices
                                    in categoryDeviceCache.Values)
                                    foreach (DeviceCandidate device in devices)
                                        if (String.Equals(device.Id, id,
                                            StringComparison.OrdinalIgnoreCase))
                                            device.Code = targetEnabled ? 0 : 22;
                            }
                            RefreshCategoryTrayState();
                        }
                        else
                        {
                            // 失败也可能已部分生效（如权限中途被拒前已切换），
                            // 后台重扫一次让图标/tooltip 对齐真实状态；
                            // 四类图标全关时 RefreshCategoryDeviceCacheAsync 自行跳过
                            RefreshCategoryDeviceCacheAsync(null);
                        }
                        // 权限被拒后清掉排队中的触控板请求，不连环弹 UAC
                        if (result == 3) ClearPendingTouchpadRequest();
                    }
                }
            }
            catch (Exception ex)
            {
                // Lookup/记历史/刷新缓存等任一步抛异常都不能让
                // done 悬空或崩掉后台线程：统一按失败收尾
                LogError("通用设备操作异常：" + ex.Message);
                result = 1;
            }
            finally
            {
                ReleaseCrossProcessOperation(crossMutex);
                ReleaseOperationAndDrainPending(result == 3);
            }
            // 释放全部锁后再回调且恰好一次：回调里再发起操作
            // 不会被自己刚释放前的锁挡住，异常也不影响锁状态
            try { if (done != null) done(result); }
            catch (Exception ex) { LogError("设备操作完成回调异常：" + ex.Message); }
            // 开着的设置窗实时对齐（设备页清单/历史/状态），
            // 托盘菜单、设备快捷键、设置页三条路径中央处理不漏
            try { UiPost(delegate { SettingsForm.RefreshIfOpen(); }); }
            catch { }
        });
        worker.IsBackground = true;
        try { worker.Start(); }
        catch (Exception ex)
        {
            // 线程起不来：释放操作锁并明确返回未启动，调用方
            // 按忙/失败提示，不留死锁也不假装已受理
            LogError("通用设备操作线程启动失败：" + ex.Message);
            ReleaseOperationAndDrainPending(false);
            return false;
        }
        return true;
    }
    // 快捷键触发入口（全局 WM_HOTKEY 与设置窗口内本地热键共用，
    // 来源统一记 hotkey）：目标触控板走排队通道（连按奇偶正确），
    // 其它设备走通用通道，toggle 目标在操作锁内按新鲜状态定；
    // 通用通道忙时明确气泡拒绝，不静默丢弃、不排队连环弹 UAC
    public static void HandleDeviceHotkey(string deviceId)
    {
        if (String.Equals(deviceId, Config.DeviceId,
                StringComparison.OrdinalIgnoreCase))
        {
            ToggleFromTray(null, "hotkey");
            return;
        }
        if (!RunDeviceOperationAsync(deviceId, null, delegate(int result)
            {
                if (result != 0)
                {
                    LogWarn("设备快捷键操作失败或被取消：" + deviceId);
                    ShowBalloon(4000,
                        I18n.T("设备操作失败或已取消。建议：查看日志，或在设备管理器中确认状态。"),
                        ToolTipIcon.Warning);
                }
            }, "hotkey", null, null))
            ShowBalloon(3000, I18n.T("操作进行中，请稍候。"),
                ToolTipIcon.Info);
    }

    public static void SetTrayIconVisible(bool visible)
    {
        if (notifyIcon == null) return;
        notifyIcon.Visible = visible;
        // 隐藏期间周期扫描已停，重新显示时立即异步刷新状态
        // 不留旧图标（查询在后台，不堵设置开关响应）
        if (visible) { currentStateKey = null; UpdateTrayState(); }
    }

    // 设置里切换托盘切换按键后立即生效：取消待触发的左键延迟
    // 切换（旧模式下排的队），并刷新 tooltip 里的点击方式文案，
    // 不等下一个周期 tick
    public static void RefreshTrayClickButton()
    {
        if (leftClickTimer != null) leftClickTimer.Stop();
        currentStateKey = null;
        UpdateTrayState();
    }

    // 语言切换后立即刷新托盘：重建主菜单、更新 tooltip 与类别图标文字
    // （类别菜单在打开时动态生成，会自动用新语言）
    public static void RefreshTrayLanguage()
    {
        if (notifyIcon == null) return;
        menuIsLight = null;   // 新菜单需要重新套主题色
        Anim.Stop(ref statusMenuAnimTimer);
        ContextMenuStrip oldMenu = trayMenu;
        BuildMenu();
        if (oldMenu != null) oldMenu.Dispose();
        currentStateKey = null;
        UpdateTrayState();
        RefreshCategoryTrayState();
    }
}

// ---------- 设置窗口（深色卡片风格，跟随系统深色/浅色） ----------
// ---------- 设计令牌（Apple HIG 风格：8pt 网格、圆角成体系） ----------

// ---------- 无障碍与键盘焦点（全窗共用） ----------
// 焦点环只在键盘导航时出现：Tab/方向键等记为键盘模式，鼠标按下
// 记为鼠标模式（点击聚焦不画环，与 Windows 焦点提示习惯一致）。
// 高对比度时一律改用系统颜色（Highlight/WindowText 等），不自绘
// 低对比底色，保证文字可读。
internal static class A11y
{
    public static bool HighContrast
    {
        get
        {
            try { return SystemInformation.HighContrast; }
            catch { return false; }
        }
    }

    private static bool keyboardMode;
    // 仅供 Mono 截图验证注入键盘聚焦状态，正常运行恒为 false
    public static bool ForceKeyboardFocusForTest = false;
    public static bool KeyboardMode
    { get { return keyboardMode || ForceKeyboardFocusForTest; } }
    public static void NoteKeyboard() { keyboardMode = true; }
    public static void NoteMouse(Control control)
    {
        keyboardMode = false;
        if (control != null && !control.IsDisposed) control.Invalidate();
    }
    // 是否应画键盘焦点环（聚焦+可用+键盘模式）
    public static bool ShowFocus(Control control)
    {
        return control != null && control.Focused && control.Enabled
            && KeyboardMode;
    }
    // 焦点环颜色：高对比度用系统 Highlight（底色已是 Highlight 时
    // 改 HighlightText）；普通模式用主题色，底色同为主题色（主按钮）
    // 时改用前景色，保证环在底色上看得清、与 hover 淡染色区分
    public static Color RingColor(Color accent, Color back, Color fore)
    {
        if (HighContrast)
            return back.ToArgb() == SystemColors.Highlight.ToArgb()
                ? SystemColors.HighlightText : SystemColors.Highlight;
        if (accent.IsEmpty) return fore;
        return back.ToArgb() == accent.ToArgb() ? fore : accent;
    }
    // 给可聚焦控件挂输入模式跟踪：鼠标按下切鼠标模式并重绘去环，
    // 导航键切键盘模式，焦点进出重绘（环随之出现/消失）
    public static void TrackInput(Control control)
    {
        if (control == null) return;
        control.MouseDown += delegate { NoteMouse(control); };
        control.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Up
                || e.KeyCode == Keys.Down || e.KeyCode == Keys.Left
                || e.KeyCode == Keys.Right || e.KeyCode == Keys.Space
                || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Home
                || e.KeyCode == Keys.End || e.KeyCode == Keys.PageUp
                || e.KeyCode == Keys.PageDown)
                NoteKeyboard();
        };
        control.GotFocus += delegate { control.Invalidate(); };
        control.LostFocus += delegate { control.Invalidate(); };
    }
    // 开关无障碍名：标签 + 当前状态（开/关），状态变化同步更新，
    // 屏幕阅读器聚焦时能直接读出状态；角色为复选按钮
    public static void NameSwitch(ToggleSwitch toggle, string label)
    {
        if (toggle == null) return;
        toggle.AccessibleRole = AccessibleRole.CheckButton;
        Action update = delegate
        {
            string state = I18n.T(toggle.Checked ? "已开启" : "已关闭");
            toggle.AccessibleName = label + ": " + state;
            toggle.AccessibleDescription = state;
        };
        toggle.CheckedChanged += delegate { update(); };
        update();
    }
    // Tab 顺序全窗审查落地：递归按「自上而下、同行自左而右」给每个
    // 容器的直接子控件赋 TabIndex（WinForms 按同级 TabIndex 再递归，
    // 故逐层赋序才成立；步长 10 给动态重建行留位）。装饰控件
    // （标签/面板/图标）一律 TabStop=false；Tag="focusable" 的面板
    // （历史记录行）保留可聚焦。只赋 TabIndex，不动控件集合顺序，
    // 不影响 FlowLayout 排布。位置未排布时同坐标按加入顺序（即
    // 创建顺序，本身就是自上而下）稳定排序。
    public static void ApplyTabOrder(Control root)
    {
        if (root == null) return;
        List<Control> children = new List<Control>();
        foreach (Control child in root.Controls) children.Add(child);
        List<Control> sorted = new List<Control>(children);
        sorted.Sort(delegate(Control a, Control b)
        {
            int byTop = a.Top.CompareTo(b.Top);
            if (byTop != 0) return byTop;
            int byLeft = a.Left.CompareTo(b.Left);
            if (byLeft != 0) return byLeft;
            return children.IndexOf(a).CompareTo(children.IndexOf(b));
        });
        for (int i = 0; i < sorted.Count; i++)
        {
            Control child = sorted[i];
            child.TabIndex = i * 10;
            bool focusablePanel =
                String.Equals(child.Tag as string, "focusable",
                    StringComparison.Ordinal);
            if (!focusablePanel && (child is Label || child is Panel
                || child is SearchIcon))
                child.TabStop = false;
            ApplyTabOrder(child);
        }
    }
}

internal static class Design
{
    public const int RadiusCard = 14;     // 卡片圆角
    public const int RadiusControl = 10;  // 按钮/输入框/下拉圆角
    public const int RadiusSmall = 8;     // 小控件/选中行圆角
    public const int RowHeight = 44;      // 设置行高（8pt 网格）
    // hairline 分隔线颜色：在底色上混入少量前景色，低对比度
    public static Color Hairline(Color baseColor, Color fg)
    {
        // 高对比度：分隔线/描边直接用系统文字色，不混低对比灰
        if (A11y.HighContrast) return SystemColors.WindowText;
        return Anim.Blend(baseColor, fg, 0.12);
    }
    // 共享字体缓存：同一字号/字重全进程只建一个 Font 复用。
    // 菜单每次打开、设置窗每次重建都新建 Font 且无人 Dispose 会泄漏
    // GDI 对象；缓存字体由进程持有，调用方绝不能 Dispose。
    private static readonly Dictionary<string,Font> fontCache =
        new Dictionary<string,Font>();
    public static Font UiFont(float size, bool bold)
    {
        return UiFont("Microsoft YaHei UI", size,
            bold ? FontStyle.Bold : FontStyle.Regular);
    }
    public static Font UiFont(string family, float size, FontStyle style)
    {
        string key = family + "|" + size + "|" + (int)style;
        lock (fontCache)
        {
            Font font;
            if (!fontCache.TryGetValue(key, out font))
            {
                font = new Font(family, size, style);
                fontCache[key] = font;
            }
            return font;
        }
    }
    // 主按钮文字色：按底色相对亮度选黑/白。旧的线性亮度阈值
    // 对橙/绿等自定义主题色误判（橙 #FF9500 白字对比度只有
    // 约 2.2:1）；改用 WCAG 相对亮度，白字对比度低于约 3:1
    // （相对亮度 > 0.30）时改深字，默认蓝 #0A84FF 仍配白字
    public static Color OnColor(Color background)
    {
        // 高对比度：Highlight 底配 HighlightText、Window 底配
        // WindowText，用系统成对颜色，不按亮度猜黑白
        if (A11y.HighContrast)
            return background.ToArgb() == SystemColors.Highlight.ToArgb()
                ? SystemColors.HighlightText : SystemColors.WindowText;
        double luminance = 0.2126 * RelativeChannel(background.R)
            + 0.7152 * RelativeChannel(background.G)
            + 0.0722 * RelativeChannel(background.B);
        return luminance > 0.30 ? Color.FromArgb(25, 25, 27) : Color.White;
    }
    // sRGB 通道线性化（WCAG 相对亮度公式）
    private static double RelativeChannel(int value)
    {
        double s = value / 255.0;
        return s <= 0.03928 ? s / 12.92
            : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}

// ---------- 动画引擎（约 60fps，结束即停 Timer，空闲零占用） ----------
// 时长体系（全程序只用这几档，不再各写各的毫秒数）：
//   微交互 140（hover/菜单/下拉项/提示变色，进入 ease-out）
//   箭头翻转 160、列表内容 160、开关滑动 180（ease-in-out）
//   弹窗/状态变色 180、页面切换 220、新增记录高亮淡出 240
// 快速连续触发时一律从当前中间值续接（from 取现值），不跳变；
// 反向触发时按剩余距离缩短时长，手感不拖沓。
internal static class Anim
{
    public const int DurationMicro = 140;     // hover/菜单淡入/下拉项/提示变色
    public const int DurationChevron = 160;   // 下拉箭头翻转
    public const int DurationList = 160;      // 搜索过滤后列表淡入
    public const int DurationSwitch = 180;    // 开关圆点滑动
    public const int DurationDialog = 180;    // 弹窗出现淡入
    public const int DurationStatus = 180;    // 设备状态文字/颜色过渡
    public const int DurationPage = 220;      // 设置页切换
    public const int DurationHighlight = 240; // 新记录高亮淡出
    public const int DurationSearchHighlight = 1200; // 全局搜索定位行高亮（淡入-保持-淡出）

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(int action, int param, ref bool value, int flags);
    // 尊重系统「减少动画」设置（SPI_GETCLIENTAREAANIMATION=0x1042）。
    // 不缓存：用户运行中改了系统设置，下一次动画立即跟随；
    // Anim.Run 的 Tick 内也复查，中途开启立即跳终态。
    public static bool ReducedMotion
    {
        get
        {
            bool enabled = true;
            try { SystemParametersInfo(0x1042, 0, ref enabled, 0); }
            catch { enabled = true; }
            return !enabled;
        }
    }
    // 进入类动画统一三次 ease-out（快进慢停）；开关/箭头类统一三次
    // ease-in-out（两端都慢），与 ease-out 同为三次曲线，手感成体系
    public static double EaseOut(double t) { return 1.0 - Math.Pow(1.0 - t, 3); }
    public static double EaseInOut(double t)
    { return t < 0.5 ? 4 * t * t * t : 1.0 - Math.Pow(-2 * t + 2, 3) / 2.0; }
    public static Color Blend(Color a, Color b, double t)
    {
        t = Math.Max(0.0, Math.Min(1.0, t));
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * t),
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }
    // 驱动一段动画：frame 收到 0..1 的原始进度（自行套缓动），返回 Timer 供取消
    public static System.Windows.Forms.Timer Run(int durationMs, Action<double> frame, Action done)
    {
        if (ReducedMotion || durationMs <= 0)
        {
            // 与 Tick 路径同口径：回调异常只吞不崩界面线程，
            // done 仍要执行（状态复位靠它）
            try { frame(1.0); } catch { }
            if (done != null) try { done(); } catch { }
            return null;
        }
        System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        timer.Interval = 16;
        Stopwatch watch = Stopwatch.StartNew();
        timer.Tick += delegate
        {
            // 动画中途开启系统「减少动画」：立即跳终态并
            // 执行 done，不等本段动画自然播完（高亮等
            // 长动画同样经此路径收尾）
            if (ReducedMotion)
            {
                timer.Stop(); timer.Dispose();
                try { frame(1.0); } catch { }
                if (done != null) try { done(); } catch { }
                return;
            }
            double t = Math.Min(1.0, watch.ElapsedMilliseconds / (double)durationMs);
            try { frame(t); } catch { }
            if (t >= 1.0)
            {
                timer.Stop(); timer.Dispose();
                if (done != null) try { done(); } catch { }
            }
        };
        timer.Start();
        return timer;
    }
    public static void Stop(ref System.Windows.Forms.Timer timer)
    {
        if (timer != null) { try { timer.Stop(); timer.Dispose(); } catch { } timer = null; }
    }
    // 弹窗出现淡入（更新/安装选择/确认框/日志窗共用）：构造时挂上，
    // Shown 后 180ms ease-out 到不透明；减少动画时完全不碰 Opacity。
    // Timer 由闭包持有，窗口中途关闭立即停止，不残留、不误改已释放窗口。
    public static void FadeInForm(Form form)
    {
        if (form == null || ReducedMotion) return;
        form.Opacity = 0.0;
        System.Windows.Forms.Timer timer = null;
        form.Shown += delegate
        {
            Stop(ref timer);
            timer = Run(DurationDialog, delegate(double t)
            {
                if (!form.IsDisposed) form.Opacity = EaseOut(t);
            }, delegate
            {
                timer = null;
                if (!form.IsDisposed) form.Opacity = 1.0;
            });
        };
        form.FormClosed += delegate { Stop(ref timer); };
    }
}

// ---------- 菜单项 hover 过渡渲染器（托盘菜单/类别菜单/下拉菜单共用） ----------
// 系统 ProfessionalRenderer 的选中底色是瞬间切换；这里把选中底色做成
// 140ms ease-out 淡入、移开淡出，键盘上下键移动选中项同样有过渡。
// 渲染器被多个菜单共享（深/浅各一个），同一时刻只有一个菜单打开，
// 状态只记当前/上一个条目；Timer 结束即停，空闲零占用。
internal class AnimatedMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly Color menuBg;
    private readonly Color hoverColor;
    private ToolStripItem currentItem;    // 当前选中条目
    private double currentProgress;       // 当前条目底色进度 0..1
    private ToolStripItem previousItem;   // 刚移开的条目（淡出中）
    private double previousProgress;
    private System.Windows.Forms.Timer timer;

    public AnimatedMenuRenderer(ProfessionalColorTable table, Color bg, Color hover)
        : base(table)
    {
        menuBg = bg;
        hoverColor = hover;
        RoundedEdges = false;
    }

    // 菜单关闭/条目批量释放时清掉当前/上一个条目引用与动画，
    // 共享渲染器不长期悬垂指向已释放条目
    public void Reset()
    {
        Anim.Stop(ref timer);
        currentItem = null;
        previousItem = null;
        currentProgress = 0.0;
        previousProgress = 0.0;
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        // 已释放条目的残留引用先自清，再处理本次渲染
        if (currentItem != null && currentItem.IsDisposed)
        { currentItem = null; currentProgress = 0.0; }
        if (previousItem != null && previousItem.IsDisposed)
        { previousItem = null; previousProgress = 0.0; }
        ToolStripItem item = e.Item;
        if (item.Selected && item.Enabled)
        {
            if (item != currentItem)
            {
                // 选中项切换：旧条目转入淡出，新条目从淡出进度续接
                // （快速上下移动时底色不闪断），并重绘旧条目。
                // 从子菜单移回父项时父项本就保持高亮（previous），
                // 直接续接其进度，不先掉到 0.35 再淡入闪一下。
                bool resumePrevious = item == previousItem;
                double resumeProgress = previousProgress;
                if (currentItem != null)
                {
                    previousItem = currentItem;
                    previousProgress = currentProgress;
                    InvalidateItem(previousItem);
                }
                else if (resumePrevious)
                {
                    previousItem = null;
                    previousProgress = 0.0;
                }
                currentItem = item;
                currentProgress = Anim.ReducedMotion ? 1.0
                    : resumePrevious ? resumeProgress
                    : Math.Min(currentProgress, 0.35);
                StartTimer();
            }
            DrawHover(e, currentProgress);
            return;
        }
        if (item == currentItem)
        {
            // 鼠标移出菜单/选中取消：当前条目转入淡出而不是瞬间消失
            previousItem = currentItem;
            previousProgress = currentProgress;
            currentItem = null;
            currentProgress = 0.0;
            StartTimer();
        }
        if (item == previousItem && previousProgress > 0.01)
        {
            // 子菜单打开期间父项保持完整高亮，不淡出成未选中；
            // 子菜单关闭后重绘时再启动淡出 Timer 收尾
            if (IsOpenDropDownParent(item))
            {
                DrawHover(e, 1.0);
                return;
            }
            StartTimer();
            DrawHover(e, previousProgress);
            return;
        }
        base.OnRenderMenuItemBackground(e);
    }

    // 条目是否为正打开着子菜单的父项（渲染器跨父菜单/子菜单
    // 共享同一实例，靠此区分「移开淡出」与「父项保持高亮」）
    private static bool IsOpenDropDownParent(ToolStripItem item)
    {
        ToolStripMenuItem parent = item as ToolStripMenuItem;
        return parent != null && parent.HasDropDownItems
            && parent.DropDown.Visible;
    }

    // 选中底色：内缩 2px 圆角，与设置页控件圆角成体系
    private void DrawHover(ToolStripItemRenderEventArgs e, double progress)
    {
        Rectangle rect = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = CardPanel.RoundedPath(rect, 6))
        using (SolidBrush brush = new SolidBrush(
            Anim.Blend(menuBg, hoverColor, Anim.EaseOut(progress))))
            e.Graphics.FillPath(brush, path);
    }

    private void StartTimer()
    {
        if (Anim.ReducedMotion)
        {
            currentProgress = currentItem == null ? 0.0 : 1.0;
            previousProgress = 0.0;
            return;
        }
        if (timer != null) return;
        timer = new System.Windows.Forms.Timer();
        timer.Interval = 16;
        timer.Tick += delegate
        {
            // 动画中途开启系统「减少动画」：立即跳终态，
            // 与 Anim.Run 同口径，不把 140ms 过渡播完
            if (Anim.ReducedMotion)
            {
                currentProgress = currentItem == null ? 0.0 : 1.0;
                previousProgress = 0.0;
                InvalidateItem(currentItem);
                InvalidateItem(previousItem);
                Anim.Stop(ref timer);
                return;
            }
            double step = 16.0 / Anim.DurationMicro;
            bool busy = false;
            if (currentItem != null && currentProgress < 1.0)
            { currentProgress = Math.Min(1.0, currentProgress + step); busy = true; }
            // 子菜单打开期间父项不淡出，也不让 Timer 为它空转；
            // 子菜单关闭后父项重绘会重新 StartTimer 淡出
            if (previousItem != null && previousProgress > 0.0
                && !IsOpenDropDownParent(previousItem))
            { previousProgress = Math.Max(0.0, previousProgress - step); busy = true; }
            InvalidateItem(currentItem);
            InvalidateItem(previousItem);
            // 菜单已关闭/条目已释放时立即收尾并清引用，不空转
            bool ownerGone = (currentItem != null
                    && (currentItem.IsDisposed || currentItem.Owner == null
                        || currentItem.Owner.IsDisposed
                        || !currentItem.Owner.Visible))
                || (previousItem != null
                    && (previousItem.IsDisposed || previousItem.Owner == null
                        || previousItem.Owner.IsDisposed
                        || !previousItem.Owner.Visible));
            if (!busy || ownerGone
                || (currentItem == null && previousProgress <= 0.0))
            {
                Anim.Stop(ref timer);
                if (ownerGone) Reset();
                else if (previousProgress <= 0.0) previousItem = null;
            }
        };
        timer.Start();
    }

    private static void InvalidateItem(ToolStripItem item)
    {
        try
        {
            if (item != null && !item.IsDisposed && item.Owner != null
                && !item.Owner.IsDisposed && item.Owner.Visible)
                item.Invalidate();
        }
        catch { }
    }
}

// 通用菜单色表：任意底色 + hover 色（下拉菜单按主题现建一份）
internal class MenuColorTableFor : ProfessionalColorTable
{
    private readonly Color bg;
    private readonly Color hover;
    public MenuColorTableFor(Color bg, Color hover)
    {
        this.bg = bg;
        this.hover = hover;
        UseSystemColors = false;
    }
    public override Color ToolStripDropDownBackground { get { return bg; } }
    public override Color ImageMarginGradientBegin { get { return bg; } }
    public override Color ImageMarginGradientMiddle { get { return bg; } }
    public override Color ImageMarginGradientEnd { get { return bg; } }
    public override Color MenuItemSelected { get { return hover; } }
    public override Color MenuItemBorder { get { return hover; } }
    public override Color MenuBorder { get { return hover; } }
    public override Color SeparatorDark { get { return hover; } }
    public override Color SeparatorLight { get { return hover; } }
    public override Color CheckBackground { get { return hover; } }
    public override Color CheckSelectedBackground { get { return hover; } }
    public override Color CheckPressedBackground { get { return hover; } }
}

// ---------- Hover / 按下过渡（背景色平滑淡入淡出，不改控件原有底色逻辑） ----------
internal static class HoverFx
{
    private class State
    {
        public double Value;          // 0=无 hover 1=完全 hover
        public double Target;
        public bool Pressed;
        public int Radius;
        public Color Accent;          // 焦点环主题色，空=用前景色
        public System.Windows.Forms.Timer Timer;
    }
    private static readonly Dictionary<Control, State> states =
        new Dictionary<Control, State>();

    public static void Attach(Control control, int radius)
    { Attach(control, radius, Color.Empty); }
    public static void Attach(Control control, int radius, Color accent)
    {
        if (control == null || states.ContainsKey(control)) return;
        Button button = control as Button;
        if (button != null)
        {
            button.UseMnemonic = false;
            // 按钮无障碍名显式同步 Text（不只靠系统默认回退）；
            // 已有自定义名（如导航去图标名）不覆盖，Text 变化
            // （切换触控板/录制中/刷新中）时自动跟随
            if (String.IsNullOrEmpty(button.AccessibleName))
            {
                button.AccessibleName = button.Text;
                button.TextChanged += delegate
                { button.AccessibleName = button.Text; };
            }
        }
        A11y.TrackInput(control);
        State state = new State();
        state.Radius = radius;
        state.Accent = accent;
        states[control] = state;
        control.MouseEnter += delegate { state.Target = 1.0; Tick(control, state); };
        control.MouseLeave += delegate { state.Target = 0.0; state.Pressed = false; Tick(control, state); };
        control.MouseDown += delegate { state.Pressed = true; control.Invalidate(); };
        control.MouseUp += delegate { state.Pressed = false; control.Invalidate(); };
        control.Paint += delegate(object sender, PaintEventArgs e)
        {
            // 键盘焦点环：内缩 1px、2px 实线，与 hover 淡染色明显区分；
            // 鼠标点击聚焦不画（A11y.ShowFocus 已区分输入模式）
            if (A11y.ShowFocus(control))
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath ring = CardPanel.RoundedPath(
                    new Rectangle(1, 1, control.Width - 3,
                        control.Height - 3), Math.Max(2, state.Radius - 1)))
                using (Pen ringPen = new Pen(A11y.RingColor(
                    state.Accent, control.BackColor, control.ForeColor), 2f))
                    e.Graphics.DrawPath(ringPen, ring);
            }
            // 高对比度不做 hover 半透明染色，避免压低文字对比度
            if (A11y.HighContrast) return;
            if (state.Value <= 0.01 || !control.Enabled) return;
            Color baseColor = control.BackColor.A == 0 && control.Parent != null
                ? control.Parent.BackColor : control.BackColor;
            double luminance = (0.299 * baseColor.R + 0.587 * baseColor.G + 0.114 * baseColor.B) / 255.0;
            int alpha = (int)Math.Round(state.Value * (state.Pressed ? 40 : 24));
            Color tint = luminance < 0.5
                ? Color.FromArgb(alpha, 255, 255, 255)
                : Color.FromArgb(alpha, 0, 0, 0);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = CardPanel.RoundedPath(
                new Rectangle(0, 0, control.Width - 1, control.Height - 1), state.Radius))
            using (SolidBrush brush = new SolidBrush(tint))
                e.Graphics.FillPath(brush, path);
        };
        control.Disposed += delegate
        {
            Anim.Stop(ref state.Timer);
            states.Remove(control);
        };
    }

    private static void Tick(Control control, State state)
    {
        if (Anim.ReducedMotion)
        {
            state.Value = state.Target;
            if (!control.IsDisposed) control.Invalidate();
            return;
        }
        if (state.Timer != null) return;
        state.Timer = new System.Windows.Forms.Timer();
        state.Timer.Interval = 16;
        state.Timer.Tick += delegate
        {
            // 指数趋近 = 天然 ease-out，约 140ms 到达（微交互档）；
            // 进出快速反转时从当前值续接，不跳变
            state.Value += (state.Target - state.Value) * 0.36;
            if (Math.Abs(state.Target - state.Value) < 0.02)
            {
                state.Value = state.Target;
                Anim.Stop(ref state.Timer);
            }
            if (!control.IsDisposed) control.Invalidate();
            else Anim.Stop(ref state.Timer);
        };
        state.Timer.Start();
    }
}



// 圆角卡片面板
internal class CardPanel : Panel
{
    public Color CardColor = Color.FromArgb(36, 39, 44);
    public Color BorderColor = Color.Transparent; // hairline 描边，透明=无
    public int CornerRadius = Design.RadiusCard;
    public CardPanel()
    {
        DoubleBuffered = true;
        TabStop = false; // 卡片只是容器/装饰，焦点只落在里面控件上
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
        using (SolidBrush brush = new SolidBrush(CardColor))
        {
            e.Graphics.FillPath(brush, path);
            if (BorderColor.A > 0)
                using (Pen border = new Pen(BorderColor, 1f))
                    e.Graphics.DrawPath(border, path);
        }
        base.OnPaint(e);
    }
    public static GraphicsPath RoundedPath(Rectangle rect, int radius)
    {
        GraphicsPath path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

// 拨动开关（替代复选框）
internal class ToggleSwitch : Control
{
    private bool isChecked;
    private double knobPos; // 0=关 1=开，动画中间值
    private System.Windows.Forms.Timer animTimer;
    public event EventHandler CheckedChanged;
    public Color AccentColor = Color.FromArgb(94, 168, 255);
    public Color OffColor = Color.FromArgb(70, 74, 82);

    public bool Checked
    {
        get { return isChecked; }
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            AnimateKnob();
            EventHandler handler = CheckedChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        Width = 46;
        Height = 26;
        TabStop = true;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        AccessibleRole = AccessibleRole.CheckButton;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        A11y.TrackInput(this);
    }

    protected override void OnClick(EventArgs e)
    {
        if (Enabled) Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
        {
            Checked = !Checked;
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    // 禁用/启用切换时圆点位置随之过渡（见 DisplayTarget），光标同步
    protected override void OnEnabledChanged(EventArgs e)
    {
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        AnimateKnob();
        base.OnEnabledChanged(e);
    }

    // 显示位置：禁用时一律停在关位降灰显示（两个禁用开关长得一致，
    // 不冒充开启态）；Checked 逻辑值不动，重新启用后滑回真实位置
    private double DisplayTarget { get { return Enabled && isChecked ? 1.0 : 0.0; } }

    // 圆点滑动动画（180ms ease-in-out）；未显示/减少动画时直接到位。
    // 从当前圆点位置续接，时长按剩余距离缩放：滑到一半反向时
    // 只用约一半时长，不会慢慢爬回去。
    private void AnimateKnob()
    {
        double target = DisplayTarget;
        Anim.Stop(ref animTimer);
        if (!IsHandleCreated || !Visible || Anim.ReducedMotion)
        {
            knobPos = target;
            Invalidate();
            return;
        }
        double from = knobPos;
        int duration = Math.Max(70, (int)Math.Round(
            Anim.DurationSwitch * Math.Abs(target - from)));
        animTimer = Anim.Run(duration, delegate(double t)
        {
            knobPos = from + (target - from) * Anim.EaseInOut(t);
            Invalidate();
        }, delegate { knobPos = target; Invalidate(); });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Anim.Stop(ref animTimer);
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle rect = new Rectangle(0, 1, Width - 1, Height - 3);
        // 轨道颜色随圆点位置在关/开两色间渐变；禁用时不分开/关，
        // 统一降为半透明中性灰（按 OffColor 亮度去色），与灰色标签一致
        Color track;
        // 高对比度：开=系统 Highlight、关=Window 底+文字色描边（见下），
        // 不用自绘灰轨，保证开/关可辨且文字色体系一致
        if (A11y.HighContrast)
            track = Enabled && isChecked ? SystemColors.Highlight
                : SystemColors.Window;
        else if (Enabled) track = Anim.Blend(OffColor, AccentColor, knobPos);
        else
        {
            int grey = (int)Math.Round(0.299 * OffColor.R
                + 0.587 * OffColor.G + 0.114 * OffColor.B);
            track = Color.FromArgb(115, grey, grey, grey);
        }
        using (GraphicsPath path = CardPanel.RoundedPath(rect, (Height - 3) / 2))
        using (SolidBrush brush = new SolidBrush(track))
        {
            e.Graphics.FillPath(brush, path);
            if (A11y.HighContrast)
                using (Pen edge = new Pen(SystemColors.WindowText, 1.4f))
                    e.Graphics.DrawPath(edge, path);
        }
        int knob = Height - 9;
        float x = 4f + (float)knobPos * (Width - knob - 9);
        // 圆点柔和阴影（Apple 开关的立体感）
        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(38, 0, 0, 0)))
            e.Graphics.FillEllipse(shadow, x, 5.5f, knob, knob);
        // 禁用圆点降灰并描一圈淡边，浅色灰轨道上也能看清轮廓
        Color knobColor = A11y.HighContrast
            ? (Enabled && isChecked ? SystemColors.HighlightText
                : SystemColors.WindowText)
            : (Enabled ? Color.White : Color.FromArgb(215, 255, 255, 255));
        using (SolidBrush knobBrush = new SolidBrush(knobColor))
        {
            e.Graphics.FillEllipse(knobBrush, x, 4, knob, knob);
        }
        if (!Enabled && !A11y.HighContrast)
            using (Pen knobEdge = new Pen(Color.FromArgb(70, 0, 0, 0), 1f))
                e.Graphics.DrawEllipse(knobEdge, x, 4, knob, knob);        // 键盘焦点环最后画（Tab 到开关时可见，鼠标点击不画）：
        // 内缩 1px 避免笔宽被边缘裁掉；开启时轨道即主题色，环改
        // 白色（HC 为 HighlightText）才看得见，关闭时用主题色
        if (A11y.ShowFocus(this))
            using (GraphicsPath ring = CardPanel.RoundedPath(
                new Rectangle(1, 1, Width - 3, Height - 3), (Height - 3) / 2))
            using (Pen ringPen = new Pen(A11y.RingColor(AccentColor,
                isChecked ? AccentColor : Color.Transparent,
                Color.White), 2f))
                e.Graphics.DrawPath(ringPen, ring);
    }
}

// 侧边栏品牌字标：WinForms Label 没有字距设置，自绘逐字排版，
// 每字后加固定 tracking，字标比正文排版略疏一点、更克制
internal class BrandLabel : Control
{
    public float Tracking = 0.4f; // 字距（px），克制档，不做宽排
    public BrandLabel()
    {
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        DoubleBuffered = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.TextRenderingHint =
            System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (SolidBrush brush = new SolidBrush(ForeColor))
        {
            // 垂直居中：DrawString 从 y=0 画会裁掉字顶/字底
            // （真机截图品牌名上下贴边被切），按实测行高居中
            float textHeight = e.Graphics.MeasureString(Text, Font,
                PointF.Empty, StringFormat.GenericTypographic).Height;
            float y = Math.Max(0, (Height - textHeight) / 2f);
            float x = 1;
            foreach (char ch in Text)
            {
                string s = ch.ToString();
                e.Graphics.DrawString(s, Font, brush, x, y,
                    StringFormat.GenericTypographic);
                x += e.Graphics.MeasureString(s, Font, PointF.Empty,
                    StringFormat.GenericTypographic).Width + Tracking;
            }
        }
        base.OnPaint(e);
    }
}


// 侧边栏导航图标：统一线条风格自绘（SF Symbols 式）。
// 旧版用 ⚙▣◐◉ⓘ Unicode 字形，靠字体回退渲染，粗细/大小/
// 基线全不一致，真机上很丑；改为 20px 光学尺寸、1.6px 圆头
// 线条，视觉重量一致。kind: 0 滑杆组 1 显示器 2 明暗对比
// 3 键盘 4 信息圈。
internal static class NavIcons
{
    public static void Draw(Graphics g, int kind, RectangleF r, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float u = r.Width / 20f; // 以 20px 设计稿缩放
        using (Pen pen = new Pen(color, 1.6f * u))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            float x = r.X, y = r.Y;
            if (kind == 0)
            {
                // 滑杆组：三条横线 + 三个旋钮圆（位置错开）
                float[] rows = { 5f, 10f, 15f };
                float[] knobs = { 13f, 7f, 11f };
                for (int i = 0; i < 3; i++)
                {
                    float ry = y + rows[i] * u;
                    g.DrawLine(pen, x + 2.5f * u, ry, x + 17.5f * u, ry);
                    float kx = x + knobs[i] * u;
                    using (SolidBrush fill = new SolidBrush(color))
                        g.FillEllipse(fill, kx - 2.3f * u, ry - 2.3f * u,
                            4.6f * u, 4.6f * u);
                    // 旋钮中心挖空，线条感更轻（用底色无法预知，
                    // 改画小圆环代替实心+挖空）
                }
            }
            else if (kind == 1)
            {
                // 显示器：圆角屏 + 支架
                using (GraphicsPath screen = CardPanel.RoundedPath(
                    Rectangle.Round(new RectangleF(x + 2 * u, y + 3.5f * u,
                        16 * u, 11 * u)), (int)Math.Round(2.5f * u)))
                    g.DrawPath(pen, screen);
                g.DrawLine(pen, x + 10 * u, y + 14.5f * u,
                    x + 10 * u, y + 17 * u);
                g.DrawLine(pen, x + 6 * u, y + 17.5f * u,
                    x + 14 * u, y + 17.5f * u);
            }
            else if (kind == 2)
            {
                // 明暗对比：圆圈 + 右半实心
                g.DrawEllipse(pen, x + 3 * u, y + 3 * u, 14 * u, 14 * u);
                using (SolidBrush fill = new SolidBrush(color))
                    g.FillPie(fill, x + 3.8f * u, y + 3.8f * u,
                        12.4f * u, 12.4f * u, -90, 180);
            }
            else if (kind == 3)
            {
                // 键盘：圆角框 + 两排键点 + 空格条
                using (GraphicsPath kb = CardPanel.RoundedPath(
                    Rectangle.Round(new RectangleF(x + 1.5f * u, y + 4.5f * u,
                        17 * u, 11 * u)), (int)Math.Round(2.5f * u)))
                    g.DrawPath(pen, kb);
                using (SolidBrush fill = new SolidBrush(color))
                {
                    float[] cols = { 5f, 8.3f, 11.6f, 14.9f };
                    foreach (float cx in cols)
                    {
                        g.FillEllipse(fill, x + (cx - 0.8f) * u,
                            y + 7.2f * u, 1.6f * u, 1.6f * u);
                        g.FillEllipse(fill, x + (cx - 0.8f) * u,
                            y + 10.2f * u, 1.6f * u, 1.6f * u);
                    }
                }
                g.DrawLine(pen, x + 6.5f * u, y + 13.2f * u,
                    x + 13.5f * u, y + 13.2f * u);
            }
            else
            {
                // 信息圈：圆圈 + i（点 + 竖线）
                g.DrawEllipse(pen, x + 3 * u, y + 3 * u, 14 * u, 14 * u);
                using (SolidBrush fill = new SolidBrush(color))
                    g.FillEllipse(fill, x + 9.1f * u, y + 6.2f * u,
                        1.8f * u, 1.8f * u);
                g.DrawLine(pen, x + 10 * u, y + 9.6f * u,
                    x + 10 * u, y + 13.8f * u);
            }
        }
    }
}

// 导航按钮：文字由 Button 画，图标自绘在左侧，垂直居中。
// 选中态图标白色、未选中次级灰（IconColor 由设置页同步）。
internal class NavItemButton : Button
{
    public int IconKind;
    public Color IconColor = Color.Gray;
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float size = 20f;
        NavIcons.Draw(e.Graphics, IconKind,
            new RectangleF(14, (Height - size) / 2f, size, size),
            IconColor);
    }
}

// 品牌标志：强调色圆角方块 + 白色触控板线条 glyph
// （与托盘图标同一图形语言），macOS 设置式应用图标。
internal class BrandMark : Control
{
    public Color MarkColor = Color.FromArgb(10, 132, 255);
    public BrandMark()
    {
        Width = 38; Height = 38; TabStop = false;
        AccessibleRole = AccessibleRole.None;
        DoubleBuffered = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = CardPanel.RoundedPath(
            new Rectangle(0, 0, Width - 1, Height - 1), 10))
        using (SolidBrush fill = new SolidBrush(MarkColor))
            e.Graphics.FillPath(fill, path);
        // 白色触控板 glyph：圆角框 + 底部按钮分隔线
        float u = Width / 38f;
        using (Pen pen = new Pen(Color.White, 2f * u))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            using (GraphicsPath pad = CardPanel.RoundedPath(
                Rectangle.Round(new RectangleF(8 * u, 11 * u,
                    22 * u, 16 * u)), (int)Math.Round(4.5f * u)))
                e.Graphics.DrawPath(pen, pad);
            e.Graphics.DrawLine(pen, 8 * u, 21.5f * u, 30 * u, 21.5f * u);
            e.Graphics.DrawLine(pen, 19 * u, 21.5f * u, 19 * u, 27 * u);
        }
        base.OnPaint(e);
    }
}

// 自绘放大镜图标（搜索框用，避免 emoji 字符的字体回退问题）
internal class SearchIcon : Control
{
    public SearchIcon()
    {
        Width = 20; Height = 20; TabStop = false;
        AccessibleRole = AccessibleRole.None; // 纯装饰图标，读屏跳过
        DoubleBuffered = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen pen = new Pen(ForeColor, 1.8f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            e.Graphics.DrawEllipse(pen, 3, 3, 11, 11);
            e.Graphics.DrawLine(pen, 12.5f, 12.5f, 17, 17);
        }
        base.OnPaint(e);
    }
}

// Full-width device inventory table with a dark, theme-aware scrollbar.
internal class DeviceTableView : Control
{
    public readonly List<DeviceCandidate> Items = new List<DeviceCandidate>();
    public Color SurfaceColor = Color.FromArgb(28,30,33);
    public Color HeaderColor = Color.FromArgb(44,46,50);
    public Color TextColor = Color.White;
    public Color MutedColor = Color.FromArgb(160,162,168);
    public Color AccentColor = Color.FromArgb(10,132,255);
    public Color ScrollColor = Color.FromArgb(100,104,112);
    public int HeaderHeight = 36;
    public string EmptyText; // 空列表文案（搜索无结果时由设置页切换）
    public int RowHeight = 38;
    private int selectedIndex = -1, firstIndex, hoverIndex = -1;
    private bool draggingScroll;
    private double contentAlpha = 1.0; // 搜索过滤后内容淡入进度
    private double hoverAlpha;         // 行 hover 底色进度
    private System.Windows.Forms.Timer contentTimer;
    private System.Windows.Forms.Timer hoverTimer;
    public event EventHandler SelectedIndexChanged;
    // Enter 激活选中行（设置页带确认切换启停）；Delete 无动作
    public event EventHandler ItemActivated;
    public int SelectedIndex
    {
        get { return selectedIndex; }
        set
        {
            int next=value<0||value>=Items.Count?-1:value;
            if(selectedIndex==next)return;
            selectedIndex=next;EnsureVisible();UpdateAccessibleSelection();Invalidate();
            EventHandler handler=SelectedIndexChanged;if(handler!=null)handler(this,EventArgs.Empty);
        }
    }
    public DeviceTableView()
    {
        DoubleBuffered=true;TabStop=true;Cursor=Cursors.Hand;
        AccessibleRole=AccessibleRole.List;
        AccessibleName=I18n.T("设备列表");
        AccessibleDescription=I18n.T("上下键选择设备，Enter 启用或禁用选中设备");
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        A11y.TrackInput(this);
    }
    // 选中行无障碍描述随选择更新：名称·类别·状态·保护，读屏可读
    private void UpdateAccessibleSelection()
    {
        if(selectedIndex<0||selectedIndex>=Items.Count)
        {
            AccessibleDescription=I18n.T("上下键选择设备，Enter 启用或禁用选中设备");
            return;
        }
        DeviceCandidate d=Items[selectedIndex];
        string state=d.Code==0?I18n.T("已启用"):d.Code==22?I18n.T("已禁用")
            :Program.UiStateText(d.Code);
        AccessibleDescription=d.Name+" · "+I18n.T(d.Category)+" · "+state
            +" · "+(d.Protected?I18n.T("受保护"):I18n.T("可开关"));
    }
    public void ClearItems(){Items.Clear();selectedIndex=-1;firstIndex=0;hoverIndex=-1;UpdateAccessibleSelection();Invalidate();}
    // 首行索引（滚动位置）：设置窗重建时保存/恢复
    public int FirstIndex
    {
        get { return firstIndex; }
        set
        {
            firstIndex = Math.Max(0, Math.Min(MaxFirst, value));
            Invalidate();
        }
    }
    public void AddItem(DeviceCandidate device){Items.Add(device);Invalidate();}
    // 搜索过滤/分类切换后列表内容淡入（160ms ease-out）：从当前
    // 不透明度续接但封顶 0.45，连续打字时不闪烁、停下即完整显现；
    // 表头是稳定框架不参与淡入。减少动画/未显示时直接到位。
    public void AnimateContentIn()
    {
        Anim.Stop(ref contentTimer);
        if (Anim.ReducedMotion || !IsHandleCreated || !Visible)
        { contentAlpha = 1.0; Invalidate(); return; }
        double from = Math.Min(contentAlpha, 0.45);
        contentAlpha = from;
        contentTimer = Anim.Run(Anim.DurationList, delegate(double t)
        {
            contentAlpha = from + (1.0 - from) * Anim.EaseOut(t);
            if (!IsDisposed) Invalidate();
        }, delegate { contentTimer = null; contentAlpha = 1.0; if (!IsDisposed) Invalidate(); });
    }
    // 行 hover 底色淡入淡出（微交互档），换行时从部分进度续接
    private void AnimateHoverAlpha(double target)
    {
        Anim.Stop(ref hoverTimer);
        if (Anim.ReducedMotion || !IsHandleCreated)
        { hoverAlpha = target; Invalidate(); return; }
        double from = hoverAlpha;
        int duration = Math.Max(60, (int)Math.Round(
            Anim.DurationMicro * Math.Abs(target - from)));
        hoverTimer = Anim.Run(duration, delegate(double t)
        {
            hoverAlpha = from + (target - from) * Anim.EaseOut(t);
            if (!IsDisposed) Invalidate();
        }, delegate { hoverTimer = null; hoverAlpha = target; if (!IsDisposed) Invalidate(); });
    }
    // 内容淡入时把颜色向底色混（TextRenderer 不支持透明度）
    private Color Fade(Color color)
    { return contentAlpha >= 0.999 ? color : Anim.Blend(SurfaceColor, color, contentAlpha); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { Anim.Stop(ref contentTimer); Anim.Stop(ref hoverTimer); }
        base.Dispose(disposing);
    }
    private int VisibleRows{get{return Math.Max(1,(Height-HeaderHeight)/Math.Max(1,RowHeight));}}
    private int MaxFirst{get{return Math.Max(0,Items.Count-VisibleRows);}}
    private void EnsureVisible(){if(selectedIndex<firstIndex)firstIndex=selectedIndex;if(selectedIndex>=firstIndex+VisibleRows)firstIndex=selectedIndex-VisibleRows+1;firstIndex=Math.Max(0,Math.Min(MaxFirst,firstIndex));}
    protected override void OnMouseWheel(MouseEventArgs e){firstIndex=Math.Max(0,Math.Min(MaxFirst,firstIndex-Math.Sign(e.Delta)*3));Invalidate();base.OnMouseWheel(e);}
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();int barWidth=Items.Count>VisibleRows?12:0;
        if(barWidth>0&&e.X>=Width-barWidth)draggingScroll=true;
        else if(e.Y>=HeaderHeight){int index=firstIndex+(e.Y-HeaderHeight)/RowHeight;if(index<Items.Count)SelectedIndex=index;}
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e){if(draggingScroll&&MaxFirst>0){double ratio=Math.Max(0.0,Math.Min(1.0,(double)e.Y/Math.Max(1,Height)));firstIndex=(int)Math.Round(ratio*MaxFirst);Invalidate();}else{int index=e.Y>=HeaderHeight?firstIndex+(e.Y-HeaderHeight)/RowHeight:-1;if(index>=Items.Count)index=-1;if(index!=hoverIndex){hoverIndex=index;if(index>=0){hoverAlpha=Math.Min(hoverAlpha,0.4);AnimateHoverAlpha(1.0);}else AnimateHoverAlpha(0.0);Invalidate();}}base.OnMouseMove(e);}
    protected override void OnMouseLeave(EventArgs e){if(hoverIndex!=-1){hoverIndex=-1;AnimateHoverAlpha(0.0);Invalidate();}base.OnMouseLeave(e);}
    protected override void OnMouseUp(MouseEventArgs e){draggingScroll=false;base.OnMouseUp(e);}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 键盘操作：上下逐行、PageUp/PageDown 翻页、Home/End 首尾；
        // Enter 激活选中设备（上层带确认）；Delete 明确无动作
        // （吞掉按键防误触其它快捷键/蜂鸣），不删任何东西
        if(e.KeyCode==Keys.Delete){e.Handled=true;e.SuppressKeyPress=true;}
        else if(Items.Count>0&&(e.KeyCode==Keys.Down||e.KeyCode==Keys.Up
            ||e.KeyCode==Keys.PageDown||e.KeyCode==Keys.PageUp
            ||e.KeyCode==Keys.Home||e.KeyCode==Keys.End))
        {
            int delta=e.KeyCode==Keys.Down?1:e.KeyCode==Keys.Up?-1
                :e.KeyCode==Keys.PageDown?VisibleRows:-VisibleRows;
            int next=e.KeyCode==Keys.Home?0:e.KeyCode==Keys.End?Items.Count-1
                :selectedIndex<0?(delta>0?0:Items.Count-1)
                :Math.Max(0,Math.Min(Items.Count-1,selectedIndex+delta));
            SelectedIndex=next;
            e.Handled=true;e.SuppressKeyPress=true;
        }
        else if(e.KeyCode==Keys.Enter&&selectedIndex>=0
            &&selectedIndex<Items.Count)
        {
            e.Handled=true;e.SuppressKeyPress=true;
            EventHandler handler=ItemActivated;
            if(handler!=null)handler(this,EventArgs.Empty);
        }
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(SurfaceColor);int barWidth=Items.Count>VisibleRows?12:0;int usable=Width-barWidth;
        using(SolidBrush header=new SolidBrush(HeaderColor))e.Graphics.FillRectangle(header,0,0,usable,HeaderHeight);
        int nameEnd=Math.Max(180,usable-430); // 类别列加宽到 220，日文长类别名不截断
        int[] x={0,nameEnd,nameEnd+220,usable-100,usable};
        string[] labels={I18n.T("设备名称"),I18n.T("类别"),I18n.T("状态"),I18n.T("保护")};
        for(int i=0;i<labels.Length;i++)TextRenderer.DrawText(e.Graphics,labels[i],Font,new Rectangle(x[i]+16,0,x[i+1]-x[i]-32,HeaderHeight),MutedColor,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        for(int row=0;row<VisibleRows;row++)
        {
            int index=firstIndex+row;if(index>=Items.Count)break;DeviceCandidate d=Items[index];int y=HeaderHeight+row*RowHeight;
            bool selected=index==selectedIndex;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            if(selected||(index==hoverIndex&&hoverAlpha>0.01))
            {
                // 选中行圆角 pill（内缩 6px，选中反馈即时不淡入），
                // hover 行淡底色随 hoverAlpha 过渡；高对比度选中行
                // 用系统 Highlight、hover 不染色只描边
                Color fillColor=A11y.HighContrast
                    ?(selected?SystemColors.Highlight:SurfaceColor)
                    :Fade(selected?AccentColor:Anim.Blend(SurfaceColor,TextColor,0.07*hoverAlpha));
                using(GraphicsPath pill=CardPanel.RoundedPath(new Rectangle(6,y+3,usable-12,RowHeight-6),Design.RadiusSmall))
                using(SolidBrush fill=new SolidBrush(fillColor))
                {
                    e.Graphics.FillPath(fill,pill);
                    if(A11y.HighContrast&&!selected)
                        using(Pen hoverEdge=new Pen(SystemColors.WindowText,1f))
                            e.Graphics.DrawPath(hoverEdge,pill);
                }
            }
            // 键盘焦点环：选中行外扩 2px 的 2px 实线环，与选中 pill
            // 和 hover 底色都区分；鼠标点击聚焦不画
            if(selected&&A11y.ShowFocus(this))
            {
                using(GraphicsPath ring=CardPanel.RoundedPath(new Rectangle(3,y+1,usable-6,RowHeight-2),Design.RadiusSmall))
                using(Pen ringPen=new Pen(A11y.RingColor(AccentColor,SurfaceColor,TextColor),2f))
                    e.Graphics.DrawPath(ringPen,ring);
            }
            using(Pen line=new Pen(Color.FromArgb(26,MutedColor)))e.Graphics.DrawLine(line,16,y+RowHeight-1,usable-16,y+RowHeight-1);
            TextRenderer.DrawText(e.Graphics,d.Name,Font,new Rectangle(x[0]+16,y,x[1]-x[0]-32,RowHeight),Fade(selected?(A11y.HighContrast?SystemColors.HighlightText:Design.OnColor(AccentColor)):TextColor),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
            TextRenderer.DrawText(e.Graphics,I18n.T(d.Category),Font,new Rectangle(x[1]+16,y,x[2]-x[1]-32,RowHeight),Fade(selected?(A11y.HighContrast?SystemColors.HighlightText:Design.OnColor(AccentColor)):MutedColor),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
            string state=d.Code==0?I18n.T("已启用"):d.Code==22?I18n.T("已禁用"):Program.UiStateText(d.Code);
            // 浅色底上状态色加深（绿/橙对白底对比度均 ≥4.5:1），深色底保持亮色
            bool lightSurface=(0.299*SurfaceColor.R+0.587*SurfaceColor.G+0.114*SurfaceColor.B)>170;
            Color stateColor=selected?(A11y.HighContrast?SystemColors.HighlightText:Design.OnColor(AccentColor)):A11y.HighContrast?TextColor:d.Code==0?(lightSurface?Color.FromArgb(27,122,67):Color.FromArgb(49,170,105)):d.Code==22?(lightSurface?Color.FromArgb(166,94,0):Color.FromArgb(218,163,78)):MutedColor;
            TextRenderer.DrawText(e.Graphics,state,Font,new Rectangle(x[2]+16,y,x[3]-x[2]-32,RowHeight),Fade(stateColor),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
            TextRenderer.DrawText(e.Graphics,d.Protected?I18n.T("受保护"):I18n.T("可开关"),Font,new Rectangle(x[3]+16,y,x[4]-x[3]-32,RowHeight),Fade(selected?(A11y.HighContrast?SystemColors.HighlightText:Design.OnColor(AccentColor)):d.Protected?MutedColor:TextColor),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        }
        if(Items.Count==0)
        {
            // 空状态长文案（法/西「未扫描到任何设备…」等）单行
            // 超过列表宽：显式 WordBreak 换行，矩形高按实测撑到
            // 两行；不写 WordBreak 时 Windows 下不换行、尾部被裁。
            // 短文案仍一行高垂直居中，位置不变
            string emptyText=String.IsNullOrEmpty(EmptyText)?I18n.T("此类别下没有设备。切换到“全部设备”可查看全部。"):EmptyText;
            Size emptyMeasured=TextRenderer.MeasureText(emptyText,Font,new Size(Math.Max(1,usable-32),0),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
            int emptyHeight=Math.Max(RowHeight,emptyMeasured.Height+4);
            TextRenderer.DrawText(e.Graphics,emptyText,Font,new Rectangle(16,HeaderHeight+10,usable-32,emptyHeight),Fade(MutedColor),TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        }
        if(barWidth>0){using(SolidBrush rail=new SolidBrush(SurfaceColor))e.Graphics.FillRectangle(rail,Width-barWidth,0,barWidth,Height);int thumbHeight=Math.Max(24,(int)((double)VisibleRows/Items.Count*(Height-HeaderHeight)));int thumbY=HeaderHeight+(MaxFirst==0?0:(int)((double)firstIndex/MaxFirst*(Height-HeaderHeight-thumbHeight)));using(SolidBrush thumb=new SolidBrush(ScrollColor))e.Graphics.FillRectangle(thumb,Width-8,thumbY+2,4,Math.Max(14,thumbHeight-4));}
    }
}

// Category overview drawn as a device radar; each node is a device class, not a location.
internal class DeviceRadarView : Control
{
    public readonly List<string> Categories=new List<string>();
    public readonly Dictionary<string,int> Counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    public Color SurfaceColor=Color.FromArgb(28,30,33),MutedColor=Color.FromArgb(100,104,112),TextColor=Color.White,AccentColor=Color.FromArgb(10,132,255);
    public string SelectedCategory="全部设备";
    public int TotalCount;
    public event EventHandler CategorySelected;
    private readonly List<RectangleF> nodeBounds=new List<RectangleF>();
    private int hoverNode=-1;
    // 键盘焦点节点：0=中心（全部设备），1..Categories.Count=各类别
    private int focusNode;
    public DeviceRadarView()
    {
        DoubleBuffered=true;TabStop=true;Cursor=Cursors.Hand;
        AccessibleRole=AccessibleRole.List;
        AccessibleName=I18n.T("设备类别雷达");
        AccessibleDescription=I18n.T("左右键选择类别，Enter 打开该类别");
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        A11y.TrackInput(this);
    }
    // 当前键盘焦点类别名（0 为全部设备）
    private string FocusCategory
    {
        get
        {
            return focusNode<=0||focusNode>Categories.Count
                ?"全部设备":Categories[focusNode-1];
        }
    }
    // 无障碍描述：焦点类别 + 台数 + 操作提示，读屏可读
    public void RefreshAccessible()
    {
        string category=FocusCategory;
        int count=category=="全部设备"?TotalCount:0;
        if(category!="全部设备")Counts.TryGetValue(category,out count);
        string shown=category=="系统/存储（受保护）"?"系统设备"
            :category=="键盘（受保护）"?"键盘":category;
        AccessibleDescription=String.Format(I18n.T("{0}\r\n{1} 台"),
                I18n.T(shown),count).Replace("\r\n",", ")
            +"。"+I18n.T("左右键选择类别，Enter 打开该类别");
    }
    protected override void OnGotFocus(EventArgs e)
    {
        // 键盘进入雷达时焦点节点对齐当前选中类别，不从头找
        int index=Categories.IndexOf(SelectedCategory);
        focusNode=index>=0?index+1:0;
        RefreshAccessible();Invalidate();
        base.OnGotFocus(e);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 左右/上下在中心与各类别间循环移动焦点，Enter/空格打开
        // 焦点类别（与鼠标点击同一路径）；Delete 无动作
        int total=Categories.Count+1;
        if(e.KeyCode==Keys.Delete){e.Handled=true;e.SuppressKeyPress=true;}
        else if(e.KeyCode==Keys.Right||e.KeyCode==Keys.Down
            ||e.KeyCode==Keys.Left||e.KeyCode==Keys.Up)
        {
            int delta=(e.KeyCode==Keys.Right||e.KeyCode==Keys.Down)?1:-1;
            focusNode=(focusNode+delta+total)%total;
            RefreshAccessible();Invalidate();
            e.Handled=true;e.SuppressKeyPress=true;
        }
        else if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space)
        {
            SelectedCategory=FocusCategory;
            RefreshAccessible();Invalidate();
            EventHandler handler=CategorySelected;
            if(handler!=null)handler(this,EventArgs.Empty);
            e.Handled=true;e.SuppressKeyPress=true;
        }
        base.OnKeyDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e){int found=-1;for(int i=0;i<nodeBounds.Count;i++)if(nodeBounds[i].Contains(e.Location)){found=i;break;}if(found!=hoverNode){hoverNode=found;Invalidate();}base.OnMouseMove(e);}
    protected override void OnMouseLeave(EventArgs e){if(hoverNode!=-1){hoverNode=-1;Invalidate();}base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        float dx=e.X-Width/2f,dy=e.Y-Height/2f;
        if(dx*dx+dy*dy<=52*52)
        {
            focusNode=0;SelectedCategory="全部设备";RefreshAccessible();Invalidate();
            EventHandler allHandler=CategorySelected;
            if(allHandler!=null)allHandler(this,EventArgs.Empty);
        }
        else for(int i=0;i<nodeBounds.Count&&i<Categories.Count;i++)
            if(nodeBounds[i].Contains(e.Location))
            {
                focusNode=i+1;SelectedCategory=Categories[i];
                RefreshAccessible();Invalidate();
                EventHandler handler=CategorySelected;
                if(handler!=null)handler(this,EventArgs.Empty);
                break;
            }
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;e.Graphics.Clear(SurfaceColor);nodeBounds.Clear();
        float cx=Width/2f,cy=Height/2f;
        // 节点宽度按最长标签实际测量（日文长类别名不截断），轨道半径随之收缩不溢出
        float longest=0;
        foreach(string category in Categories)
        {
            string sn=category=="系统/存储（受保护）"?"系统设备":category=="键盘（受保护）"?"键盘":category;
            int n0;Counts.TryGetValue(category,out n0);
            string text=String.Format(I18n.T("{0}\r\n{1} 台"),I18n.T(sn),n0);
            Size measured=TextRenderer.MeasureText(text,Font,new Size(1000,1000),TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding);
            if(measured.Width>longest)longest=measured.Width;
        }
        float nodeW=Math.Min(190,Math.Max(124,longest+40));
        // pill 高度按两行实测行高 + 上下内边距：雅黑行高大于 Mono，
        // 写死 54 会让文字贴边/被圆圈线压住（真机「键盘」被裁）
        int lineH=TextRenderer.MeasureText("设备Ag",Font).Height;
        float nodeH=Math.Max(62,lineH*2+22);
        float orbit=Math.Min(Math.Min((Height-nodeH)/2f,(Width-nodeW)/2f),Math.Max(150,Height*0.40f));
        for(int ring=1;ring<=3;ring++){float r=orbit*ring/3f;using(Pen p=new Pen(A11y.HighContrast?SystemColors.WindowText:Color.FromArgb(34,MutedColor),1f))e.Graphics.DrawEllipse(p,cx-r,cy-r,r*2,r*2);}
        int count=Categories.Count;
        for(int i=0;i<count;i++)
        {
            double angle=(-90.0+i*360.0/count)*Math.PI/180.0;float x=cx+(float)Math.Cos(angle)*orbit-nodeW/2;float y=cy+(float)Math.Sin(angle)*orbit-nodeH/2;RectangleF rect=new RectangleF(x,y,nodeW,nodeH);nodeBounds.Add(rect);
            int n;Counts.TryGetValue(Categories[i],out n);bool chosen=String.Equals(SelectedCategory,Categories[i],StringComparison.OrdinalIgnoreCase);bool active=n>0;
            // 受保护类别用灰色虚线描边区分（选中时仍用主题色实线）
            bool isProtected=Categories[i].IndexOf("受保护")>=0;
            Color outline=A11y.HighContrast
                ?(chosen?SystemColors.Highlight:SystemColors.WindowText)
                :chosen?AccentColor:i==hoverNode?Color.FromArgb(190,AccentColor):isProtected?Color.FromArgb(180,MutedColor):active?Color.FromArgb(110,AccentColor):Color.FromArgb(65,MutedColor);
            Color nodeFill=A11y.HighContrast
                ?(chosen?SystemColors.Highlight:SurfaceColor)
                :chosen?Color.FromArgb(70,AccentColor):i==hoverNode?Color.FromArgb(30,AccentColor):SurfaceColor;
            using(GraphicsPath path=CardPanel.RoundedPath(Rectangle.Round(rect),22))using(SolidBrush fill=new SolidBrush(nodeFill))using(Pen pen=new Pen(outline,chosen?2f:i==hoverNode?1.6f:1f)){if(isProtected&&!chosen)pen.DashStyle=DashStyle.Dash;e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(pen,path);}
            // 键盘焦点环：焦点节点外扩 3px 的 2px 实线环，与选中
            // 描边/填充和 hover 都区分；鼠标聚焦不画
            if(focusNode==i+1&&A11y.ShowFocus(this))
            {
                Rectangle ringRect=Rectangle.Round(rect);
                ringRect.Inflate(3,3);
                using(GraphicsPath ring=CardPanel.RoundedPath(ringRect,24))
                using(Pen ringPen=new Pen(A11y.RingColor(AccentColor,SurfaceColor,TextColor),2f))
                    e.Graphics.DrawPath(ringPen,ring);
            }
            string shortName=Categories[i]=="系统/存储（受保护）"?"系统设备":Categories[i]=="键盘（受保护）"?"键盘":Categories[i];string label=String.Format(I18n.T("{0}\r\n{1} 台"),I18n.T(shortName),n);
            // 标签仍放不下时缩小字号，而不是截断
            Size labelSize=TextRenderer.MeasureText(label,Font,new Size(1000,1000),TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding);
            Font nodeFont=Font;bool disposeFont=false;
            if(labelSize.Width>nodeW-20){nodeFont=new Font(Font.FontFamily,8.5f,Font.Style);disposeFont=true;}
            Rectangle labelRect=Rectangle.Round(rect);labelRect.Inflate(-10,-6);
            TextRenderer.DrawText(e.Graphics,label,nodeFont,labelRect,A11y.HighContrast&&chosen?SystemColors.HighlightText:active||chosen?TextColor:MutedColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            if(disposeFont)nodeFont.Dispose();
        }
        // 中心不画蓝点（会压住文字）；0 台时中心整体降灰
        bool empty=TotalCount==0;
        Color coreColor=A11y.HighContrast?SystemColors.WindowText
            :empty?MutedColor:AccentColor;
        float core=44;
        if(!A11y.HighContrast)
            using(SolidBrush glow=new SolidBrush(Color.FromArgb(empty?18:32,coreColor)))e.Graphics.FillEllipse(glow,cx-core-14,cy-core-14,(core+14)*2,(core+14)*2);
        using(Pen edge=new Pen(coreColor,2f))e.Graphics.DrawEllipse(edge,cx-core,cy-core,core*2,core*2);
        // 中心（全部设备）键盘焦点环
        if(focusNode==0&&A11y.ShowFocus(this))
            using(Pen ringPen=new Pen(A11y.RingColor(AccentColor,SurfaceColor,TextColor),2f))
                e.Graphics.DrawEllipse(ringPen,cx-core-5,cy-core-5,(core+5)*2,(core+5)*2);
        TextRenderer.DrawText(e.Graphics,String.Format(I18n.T("{0}\r\n{1} 台"),I18n.T("本机设备"),TotalCount),Font,new Rectangle((int)cx-42,(int)cy-30,84,60),empty?MutedColor:TextColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
    }
}

// 自绘深色下拉框（圆角底 + 文字 + 小箭头，点击弹出深色菜单）
internal class DarkCombo : Control
{
    public readonly List<string> Items = new List<string>();
    // 与 Items 平行的稳定键（如设备 ID）：菜单点击延后一拍
    // 应用选择时，清单可能已被后台刷新重填，靠键定位同一项，
    // 绝不拿旧索引选到重填后的另一台设备。无键的静态下拉
    // 靠 itemsGeneration 代次校验，代次变了直接丢弃旧选择。
    public readonly List<string> ItemKeys = new List<string>();
    private int itemsGeneration;
    private int selectedIndex = -1;
    public event EventHandler SelectedIndexChanged;
    public Color FieldColor = Color.FromArgb(28, 30, 35);
    public Color MenuColor = Color.FromArgb(36, 39, 44);
    public Color HoverColor = Color.FromArgb(52, 58, 68);
    public Color AccentColor = Color.FromArgb(10, 132, 255);
    // 无障碍标签（如「明暗模式」）；AccessibleName 由标签+当前值拼成
    private string accessibleLabel;
    public string AccessibleLabel
    {
        get { return accessibleLabel; }
        set { accessibleLabel = value; UpdateAccessible(); }
    }
    private void UpdateAccessible()
    {
        string value = selectedIndex >= 0 && selectedIndex < Items.Count
            ? Items[selectedIndex] : "";
        AccessibleName = String.IsNullOrEmpty(accessibleLabel)
            ? value : accessibleLabel + ": " + value;
        AccessibleDescription = value;
    }
    private double hoverValue;
    private double chevronPos;
    private System.Windows.Forms.Timer hoverTimer;
    private System.Windows.Forms.Timer chevronTimer;

    // 外部直接改 Items（清空/重填）后刷新无障碍名，避免读到旧值；
    // 同时递增代次，菜单延后选择据此识别清单已换
    public void RefreshAccessible()
    {
        itemsGeneration++;
        UpdateAccessible();
        Invalidate();
    }

    public int SelectedIndex
    {
        get { return selectedIndex; }
        set
        {
            // 同索引也刷新无障碍名：Items 内容可能已换（设备清单
            // 重填后同索引是另一台设备），旧名不能残留
            if (selectedIndex == value)
            { UpdateAccessible(); Invalidate(); return; }
            selectedIndex = value;
            UpdateAccessible();
            Invalidate();
            EventHandler handler = SelectedIndexChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }

    public DarkCombo()
    {
        Height = 34;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        DoubleBuffered = true;
        A11y.TrackInput(this);
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = Design.UiFont(9.5f,false);
    }

    public void AddItems(string[] items)
    {
        Items.AddRange(items);
        foreach (string item in items) ItemKeys.Add(null);
        itemsGeneration++;
        UpdateAccessible();
        Invalidate();
    }

    // 应用菜单延后选择：有稳定键按key定位（重填后索引变了
    // 仍选同一设备，设备已消失则丢弃）；无键要求代次与文本
    // 都未变。代次变过且定位到同索引时强制通知一次——同
    // 索引已是另一台设备，处理方必须按新设备刷新控件。
    private void ApplyMenuSelection(int index, string key,
        string text, int generation)
    {
        int target = -1;
        if (!String.IsNullOrEmpty(key))
        {
            for (int i = 0; i < ItemKeys.Count && i < Items.Count; i++)
                if (String.Equals(ItemKeys[i], key,
                        StringComparison.OrdinalIgnoreCase))
                { target = i; break; }
            if (target < 0) return;
        }
        else
        {
            if (generation != itemsGeneration
                || index < 0 || index >= Items.Count
                || Items[index] != text) return;
            target = index;
        }
        if (target == selectedIndex
            && generation != itemsGeneration)
        {
            UpdateAccessible();
            Invalidate();
            EventHandler handler = SelectedIndexChanged;
            if (handler != null) handler(this, EventArgs.Empty);
            return;
        }
        SelectedIndex = target;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.TextRenderingHint =
            System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
        // 高对比度：底色 Window、描边 WindowText，键盘焦点改
        // Highlight 2px；普通模式键盘焦点 2px 主题色描边，与
        // hover 描边区分，鼠标点击聚焦只保留常规描边不画环
        Color fieldNow = A11y.HighContrast ? SystemColors.Window
            : Anim.Blend(FieldColor, HoverColor, hoverValue * 0.6);
        bool keyboardFocus = A11y.ShowFocus(this);
        using (GraphicsPath path = CardPanel.RoundedPath(rect, Design.RadiusControl))
        using (SolidBrush brush = new SolidBrush(fieldNow))
        {
            e.Graphics.FillPath(brush, path);
            Color borderColor = keyboardFocus
                ? A11y.RingColor(AccentColor, fieldNow, ForeColor)
                : A11y.HighContrast ? SystemColors.WindowText
                : Color.FromArgb(56 + (int)(72 * hoverValue), ForeColor);
            using (Pen border = new Pen(borderColor,
                keyboardFocus ? 2f : A11y.HighContrast ? 1.4f : 1f))
                e.Graphics.DrawPath(border, path);
        }
        string text = selectedIndex >= 0 && selectedIndex < Items.Count
            ? Items[selectedIndex] : "";
        // SingleLine 必须显式加：长类别名等超宽文案只许单行省略号，
        // 不许在 34px 高的框里折成两行把字挤变形
        TextRenderer.DrawText(e.Graphics, text, Font,
            new Rectangle(12, 0, Width - 40, Height),
            A11y.HighContrast ? SystemColors.WindowText : ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            | TextFormatFlags.SingleLine);
        // 小箭头：菜单展开时平滑翻转朝上，收起翻回
        int cx = Width - 18;
        int cy = Height / 2;
        // chevronPos 本身已是缓动后的值，绘制直接用（勿再套一层缓动）
        float dy = (float)(3 - 6 * chevronPos);
        using (Pen pen = new Pen(A11y.HighContrast
            ? SystemColors.WindowText : ForeColor, 1.6f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            e.Graphics.DrawLine(pen, cx - 5, cy - dy, cx, cy + dy);
            e.Graphics.DrawLine(pen, cx, cy + dy, cx + 5, cy - dy);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        OpenMenu();
        base.OnClick(e);
    }

    // Hover 时底色/描边平滑过渡（微交互档 140ms ease-out），移开退回；
    // 从当前值续接、时长按距离缩放，快速进出不跳变不拖沓
    protected override void OnMouseEnter(EventArgs e) { AnimateHover(1.0); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { AnimateHover(0.0); base.OnMouseLeave(e); }
    private void AnimateHover(double target)
    {
        Anim.Stop(ref hoverTimer);
        if (Anim.ReducedMotion || !IsHandleCreated)
        { hoverValue = target; Invalidate(); return; }
        double from = hoverValue;
        int duration = Math.Max(60, (int)Math.Round(
            Anim.DurationMicro * Math.Abs(target - from)));
        hoverTimer = Anim.Run(duration, delegate(double t)
        {
            hoverValue = from + (target - from) * Anim.EaseOut(t);
            Invalidate();
        }, null);
    }

    // 当前下拉菜单。关闭后不立即 Dispose：WinForms 在 Closed 之后还要
    // 继续处理菜单项 Click，立刻释放会抛 ObjectDisposedException 并
    // 打断选择生效（语言下拉点选无反应就是这个原因）。菜单保留到
    // 下次打开或控件释放时再 Dispose，每个下拉最多留一份，不会累积。
    private ContextMenuStrip openMenu;
    private System.Windows.Forms.Timer menuFadeTimer;

    private void OpenMenu()
    {
        if (Items.Count == 0 || !Enabled) return;
        if (openMenu != null) { openMenu.Dispose(); openMenu = null; }
        ContextMenuStrip menu = new ContextMenuStrip();
        openMenu = menu;
        menu.ShowCheckMargin = true;
        menu.ShowImageMargin = false;
        if (A11y.HighContrast)
        {
            // 高对比度：系统菜单色 + 默认渲染器，选中项由系统
            // Highlight/HighlightText 成对呈现，不自绘低对比底色
            menu.BackColor = SystemColors.Menu;
            menu.ForeColor = SystemColors.MenuText;
        }
        else
        {
            menu.BackColor = MenuColor;
            menu.ForeColor = ForeColor;
            // 菜单项 hover 底色过渡（与托盘菜单同一渲染器）；色表按当前
            // 主题色现建，hover 色取菜单底与前景的混色，深浅主题都成立
            Color menuHover = Anim.Blend(MenuColor, ForeColor, 0.12);
            menu.Renderer = new AnimatedMenuRenderer(
                new MenuColorTableFor(MenuColor, menuHover), MenuColor, menuHover);
        }
        menu.Font = Font;
        menu.Padding = new Padding(6, 6, 6, 6);
        menu.MinimumSize = new Size(Width, 0);
        for (int i = 0; i < Items.Count; i++)
        {
            int index = i;
            string itemText = Items[i];
            string itemKey = i < ItemKeys.Count ? ItemKeys[i] : null;
            int generation = itemsGeneration;
            ToolStripMenuItem item = new ToolStripMenuItem(Items[i].Replace("&","&&"));
            item.BackColor = A11y.HighContrast
                ? SystemColors.Menu : MenuColor;
            item.ForeColor = A11y.HighContrast
                ? SystemColors.MenuText : ForeColor;
            item.Padding = new Padding(6, 5, 18, 5);
            item.Checked = i == selectedIndex;
            item.Click += delegate
            {
                // 先关菜单，再延后一拍应用选择：选择处理可能关闭并重开
                // 设置窗口（语言/主题），不能在菜单 Click 处理中途做。
                menu.Close();
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (!IsDisposed) ApplyMenuSelection(
                            index, itemKey, itemText, generation);
                    }));
                else if (!IsDisposed) ApplyMenuSelection(
                    index, itemKey, itemText, generation);
            };
            menu.Items.Add(item);
        }
        // 下拉菜单淡入（微交互档）；减少动画时直接显示。
        // Timer 持有在字段里：关闭即停，快速重开不叠加、不抢 Opacity。
        if (!Anim.ReducedMotion) menu.Opacity = 0.0;
        menu.Opened += delegate
        {
            if (Anim.ReducedMotion) { menu.Opacity = 1.0; return; }
            Anim.Stop(ref menuFadeTimer);
            menuFadeTimer = Anim.Run(Anim.DurationMicro, delegate(double t)
            {
                if (!menu.IsDisposed) menu.Opacity = Anim.EaseOut(t);
            }, delegate
            {
                menuFadeTimer = null;
                if (!menu.IsDisposed) menu.Opacity = 1.0;
            });
        };
        menu.Opened += delegate { AnimateChevron(1.0); };
        menu.Closed += delegate
        {
            Anim.Stop(ref menuFadeTimer);
            if (!menu.IsDisposed) menu.Opacity = 1.0;
            AnimateChevron(0.0);
            // 清渲染器对已关闭菜单条目的悬垂引用
            AnimatedMenuRenderer renderer =
                menu.Renderer as AnimatedMenuRenderer;
            if (renderer != null) renderer.Reset();
        };
        menu.Show(this, new Point(0, Height + 2));
    }

    private void AnimateChevron(double target)
    {
        Anim.Stop(ref chevronTimer);
        if (Anim.ReducedMotion || !IsHandleCreated)
        { chevronPos = target; Invalidate(); return; }
        double from = chevronPos;
        int duration = Math.Max(70, (int)Math.Round(
            Anim.DurationChevron * Math.Abs(target - from)));
        chevronTimer = Anim.Run(duration, delegate(double t)
        {
            chevronPos = from + (target - from) * Anim.EaseInOut(t);
            Invalidate();
        }, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Anim.Stop(ref hoverTimer);
            Anim.Stop(ref chevronTimer);
            Anim.Stop(ref menuFadeTimer);
            if (openMenu != null) { openMenu.Dispose(); openMenu = null; }
        }
        base.Dispose(disposing);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete)
        {
            e.Handled = true; e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
        {
            OpenMenu(); e.Handled = true; e.SuppressKeyPress = true;
        }
        else if ((e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && Items.Count > 0)
        {
            SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, selectedIndex + (e.KeyCode == Keys.Up ? -1 : 1)));
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}

internal struct ThemePalette
{
    public bool Dark;
    public Color Bg, Card, Fg, Muted, Accent, Field;

    public static ThemePalette Resolve()
    {
        // 高对比度模式：整套改用系统颜色（Window/WindowText/
        // Highlight），muted 也不降灰，保证所有文字可读；
        // Dark 按 Window 亮度判断，供状态色等分支参考
        if (A11y.HighContrast)
        {
            Color window = SystemColors.Window;
            return new ThemePalette
            {
                Dark = (0.299 * window.R + 0.587 * window.G
                    + 0.114 * window.B) <= 170,
                Bg = window,
                Card = window,
                Fg = SystemColors.WindowText,
                Muted = SystemColors.WindowText,
                Accent = SystemColors.Highlight,
                Field = window
            };
        }
        // 设置窗跟随应用主题（AppsUseLightTheme），不误用
        // 任务栏主题（SystemUsesLightTheme，托盘菜单专用）
        bool dark = Program.Config.Theme == "dark"
            || (Program.Config.Theme != "light" && Program.AppsIsLight() == false);
        ThemePalette p = new ThemePalette
        {
            Dark = dark,
            Bg = dark ? Color.FromArgb(28, 30, 33) : Color.FromArgb(242, 243, 245),
            Card = dark ? Color.FromArgb(44, 46, 50) : Color.White,
            Fg = dark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(25, 25, 27),
            Muted = dark ? Color.FromArgb(160, 162, 168) : Color.FromArgb(110, 112, 117),
            Accent = Program.SystemAccentColor(),
            Field = dark ? Color.FromArgb(18, 19, 22) : Color.FromArgb(245, 245, 247)
        };
        if (Program.Config.AccentMode == "custom")
        {
            try { p.Accent = ColorTranslator.FromHtml(Program.Config.AccentHex); } catch { }
        }
        return p;
    }
}


// ---------- 内置日志查看器（替代记事本：等宽字体、跟随深浅色、只读尾部防卡） ----------
internal class LogViewerForm : Form
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    private static LogViewerForm instance;
    private TextBox textBox;
    private Label headingLabel; // 工具栏标题（窄窗判断是否与按钮同行用）
    private Label statusLabel;
    private TextBox findBox;
    private Panel toolbarPanel, findBarPanel, hostPanel;
    private CardPanel findHost;
    private Label logEmptyLabel; // 空日志时居中显示的空状态文案层
    private Button findButton;
    private Button[] toolbarButtons;

    public static void ShowSingleton()
    {
        if (instance == null || instance.IsDisposed)
        {
            instance = new LogViewerForm();
            instance.Show();
        }
        else
        {
            instance.Reload();
            instance.WindowState = FormWindowState.Normal;
            instance.Activate();
        }
    }

    private LogViewerForm()
    {
        ThemePalette theme = ThemePalette.Resolve();
        Text = I18n.T("查看日志") + " · DevicePilot";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true; MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        ClientSize = new Size(Math.Min(860, work.Width - 40), Math.Min(600, work.Height - 40));
        MinimumSize = new Size(520, 360);
        BackColor = theme.Bg; ForeColor = theme.Fg;
        Font = Design.UiFont(9f,false);
        Anim.FadeInForm(this);
        Shown += delegate { SettingsForm.ApplyWindowFrame(Handle); };
        FormClosed += delegate { if (instance == this) instance = null; };

        // 顶部工具栏：标题 + 状态（左），操作按钮（右对齐成一列）；
        // 窗口窄到标题/状态与按钮放不下同一行时按钮整行下移
        // （见 LayoutLogPanels），不再压住标题或溢出左边缘
        Panel toolbar = new Panel { Height = 56, BackColor = theme.Bg };
        headingLabel = new Label
        {
            Text = I18n.T("运行日志"),
            Font = Design.UiFont(12f,true),
            ForeColor = theme.Fg, AutoSize = true, Left = 20, Top = 10
        };
        toolbar.Controls.Add(headingLabel);
        statusLabel = new Label
        {
            Font = Design.UiFont(8.5f,false),
            ForeColor = theme.Muted, AutoSize = true, Left = 20, Top = 34
        };
        toolbar.Controls.Add(statusLabel);
        // 状态文案变宽/变窄（行数位数、查找结果）后重排工具栏，
        // 窄窗下及时在单行/双行之间切换
        statusLabel.TextChanged += delegate { LayoutLogPanels(); };
        string[] actions = new string[] { "刷新", "复制全部", "清空日志", "打开日志文件夹" };
        Button[] buttons = new Button[actions.Length];
        for (int i = 0; i < actions.Length; i++)
        {
            Button button = new Button
            {
                Text = I18n.T(actions[i]),
                FlatStyle = FlatStyle.Flat,
                // 填充用 card 色（浅色纯白/深色亮于底色），不再与底色糊成一片；
                // hairline 边框以填充色为基混前景色，深浅都清晰可辨
                FlatAppearance = { BorderSize = 1,
                    BorderColor = Design.Hairline(theme.Card, theme.Fg) },
                BackColor = theme.Card, ForeColor = theme.Fg,
                Font = Design.UiFont(9f,false),
                Cursor = Cursors.Hand, Height = 34,
                Top = 12, Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            Size measured = TextRenderer.MeasureText(button.Text, button.Font);
            button.Width = Math.Max(76, measured.Width + 28);
            HoverFx.Attach(button, Design.RadiusControl);
            // 圆角 10（与设置页按钮一致），尺寸变化时重算 Region
            Button captured = button;
            button.SizeChanged += delegate { SettingsForm.ApplyCorners(captured, Design.RadiusControl); };
            SettingsForm.ApplyCorners(button, Design.RadiusControl);
            toolbar.Controls.Add(button);
            buttons[i] = button;
        }
        toolbarButtons = buttons;
        // 最小窗宽按当前语言按钮总宽算：德/法按钮行本身就超过
        // 520，固定最小宽会让首个按钮溢出窗口左边缘
        int buttonsTotal = 0;
        foreach (Button b in buttons) buttonsTotal += b.Width;
        buttonsTotal += 8 * (buttons.Length - 1);
        MinimumSize = new Size(Math.Max(520, buttonsTotal + 40), 360);
        buttons[0].Click += delegate { Reload(); };
        buttons[1].Click += delegate
        {
            if (textBox.TextLength == 0)
            {
                statusLabel.Text = I18n.T("暂无日志。运行和设备操作记录会显示在这里。");
                return;
            }
            try
            {
                // 复制是分享出口：再脱敏一次，旧版本日志里已写入的
                // 完整设备 ID/用户路径也不会随复制泄露出去
                Clipboard.SetText(Program.ScrubLogText(textBox.Text));
                statusLabel.Text = I18n.T("已复制到剪贴板（设备 ID 和用户路径已隐藏）");
            }
            catch { statusLabel.Text = I18n.T("复制失败，请重试"); }
        };
        buttons[2].Click += delegate
        {
            if (!ConfirmDialog.Ask(this,
                    I18n.T("确定清空全部日志吗？清空后无法恢复，但不影响设备状态和设置。"),
                    "DevicePilot", true)) return;
            if (Program.ClearLog()) Reload();
            else statusLabel.Text = I18n.T("清空日志失败，请稍后重试");
        };
        buttons[3].Click += delegate
        {
            try
            {
                string logPath = Program.LogPath;
                string args = File.Exists(logPath)
                    ? "/select,\"" + logPath + "\""
                    : "\"" + Path.GetDirectoryName(logPath) + "\"";
                using (Process.Start("explorer.exe", args)) { }
            }
            catch
            {
                statusLabel.Text = I18n.T("打开日志文件夹失败，请稍后重试");
            }
        };
        toolbarPanel = toolbar;
        Controls.Add(toolbar);

        Panel findBar = new Panel { Height = 44, BackColor = theme.Bg };
        // 查找输入框：圆角容器 + hairline 边框（与设备搜索框一致），内含放大镜图标；
        // 浅色下 field 与底色几乎同色，改用 card 纯白面，深色保持内凹 field
        Color findSurface = theme.Dark ? theme.Field : theme.Card;
        findHost = new CardPanel
        {
            CornerRadius = Design.RadiusControl, CardColor = findSurface,
            BorderColor = Anim.Blend(findSurface, theme.Fg, theme.Dark ? 0.14 : 0.30),
            BackColor = theme.Bg, Left = 20, Top = 5, Height = 34
        };
        SearchIcon findIcon = new SearchIcon { Left = 10, Top = 7, ForeColor = theme.Muted };
        findHost.Controls.Add(findIcon);
        findBox = new TextBox
        {
            Left = 36, Top = 7, Height = 20,
            Font = Design.UiFont(9.5f,false),
            BackColor = findSurface, ForeColor = theme.Fg,
            BorderStyle = BorderStyle.None,
            AccessibleName = I18n.T("在日志中查找…")
        };
        A11y.TrackInput(findBox);
        findHost.Controls.Add(findBox);
        findBox.HandleCreated += delegate
        {
            try { SendMessage(findBox.Handle, 0x1501, IntPtr.Zero, I18n.T("在日志中查找…")); } catch { }
        };
        findButton = new Button
        {
            Text = I18n.T("查找"),
            FlatStyle = FlatStyle.Flat,
            // 与工具栏按钮一致：card 填充 + hairline 边框
            FlatAppearance = { BorderSize = 1,
                BorderColor = Design.Hairline(theme.Card, theme.Fg) },
            BackColor = theme.Card, ForeColor = theme.Fg,
            Font = Design.UiFont(9f,false), Cursor = Cursors.Hand,
            // 与查找输入框同高 34、同一 Top 对齐；宽按文案实测
            // （法语 Rechercher 在固定 76 里贴边）
            Width = Math.Max(76, TextRenderer.MeasureText(
                I18n.T("查找"), Design.UiFont(9f,false)).Width + 28),
            Height = 34, Top = 5
        };
        HoverFx.Attach(findButton, Design.RadiusControl);
        findButton.SizeChanged += delegate { SettingsForm.ApplyCorners(findButton, Design.RadiusControl); };
        SettingsForm.ApplyCorners(findButton, Design.RadiusControl);
        findButton.Click += delegate { FindNext(); };
        findBox.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                FindNext();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        findBar.Controls.Add(findHost);
        findBar.Controls.Add(findButton);
        findBarPanel = findBar;
        Controls.Add(findBar);

        Panel host = new Panel
        {
            BackColor = theme.Bg,
            Padding = new Padding(20, 4, 20, 20)
        };
        // 日志文本区：圆角 CardPanel 容器 + hairline 边框（与查找框同一套
        // 填充/边框公式）；内边距让文本与滚动条都避开圆角，不被裁掉
        CardPanel logCard = new CardPanel
        {
            Dock = DockStyle.Fill, CornerRadius = Design.RadiusCard,
            CardColor = theme.Card,
            BorderColor = Design.Hairline(theme.Card, theme.Fg),
            BackColor = theme.Bg, Padding = new Padding(12, 10, 8, 10)
        };
        textBox = new TextBox
        {
            // MaxLength=0 表示不设上限（默认 32767 会静默截断日志）
            MaxLength = 0,
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = Design.UiFont("Consolas",9.5f,FontStyle.Regular),
            BackColor = theme.Card, ForeColor = theme.Fg,
            BorderStyle = BorderStyle.None,
            AccessibleName = I18n.T("运行日志")
        };
        A11y.TrackInput(textBox);
        logCard.Controls.Add(textBox);
        // 空状态层：居中显示文案并盖住空文本框的禁用滚动条，
        // 有日志时隐藏；手动定位不参与 Dock，避免挤压文本框。
        // 底色用不透明卡片色（透明标签压在文本框上不保证绘制），
        // 内缩 6px 让方角落在卡片圆角之内、不露出直角
        logEmptyLabel = new Label
        {
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Design.UiFont(10f,false), ForeColor = theme.Muted,
            BackColor = theme.Card, Visible = false
        };
        logCard.Controls.Add(logEmptyLabel);
        logEmptyLabel.BringToFront();
        logCard.Resize += delegate
        {
            logEmptyLabel.SetBounds(6, 6,
                Math.Max(0, logCard.ClientSize.Width - 12),
                Math.Max(0, logCard.ClientSize.Height - 12));
        };
        host.Controls.Add(logCard);
        hostPanel = host;
        Controls.Add(host);
        // 显式定位（不用 Dock 顺序，避免上下颠倒）：工具栏 0 / 查找栏 56 / 内容区 100 起
        Resize += delegate { LayoutLogPanels(); };
        LayoutLogPanels();
        Reload();
        // Tab 顺序：工具栏按钮→查找框→查找按钮→日志正文；
        // Esc 先清查找词，再按关窗
        A11y.ApplyTabOrder(this);
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs e)
        {
            A11y.NoteKeyboard();
            if (e.KeyCode != Keys.Escape) return;
            e.Handled = true; e.SuppressKeyPress = true;
            if (findBox.Focused && findBox.Text.Length > 0)
                findBox.Text = "";
            else Close();
        };
    }

    // 日志窗口三段显式排布：工具栏、查找栏、日志区，查找行控件统一高 34。
    // 工具栏单行放不下（标题/状态 + 按钮行 + 边距 > 窗宽）时按钮
    // 整行下移到标题下方，工具栏随之增高、下面两段顺延；
    // 最小窗宽已保证按钮行本身放得下，不会溢出左边缘
    private void LayoutLogPanels()
    {
        if (toolbarPanel == null || findBarPanel == null
            || hostPanel == null || toolbarButtons == null
            || findButton == null || findHost == null || findBox == null)
            return;
        int width = ClientSize.Width;
        int buttonsTotal = 0;
        foreach (Button b in toolbarButtons) buttonsTotal += b.Width;
        buttonsTotal += 8 * (toolbarButtons.Length - 1);
        int leftBlock = 20 + Math.Max(
            headingLabel == null ? 0 : headingLabel.Width,
            statusLabel == null ? 0 : statusLabel.Width);
        bool twoRows = leftBlock + 12 + buttonsTotal + 20 > width;
        // 兜底：窗宽连按钮行本身都放不下时（小屏工作区小于
        // 最小宽等）按钮 2+2 换行，任何宽度都不溢出左边缘
        bool wrapButtons = buttonsTotal + 40 > width;
        int toolbarHeight = wrapButtons ? 142 : twoRows ? 100 : 56;
        toolbarPanel.SetBounds(0, 0, width, toolbarHeight);
        findBarPanel.SetBounds(0, toolbarHeight, width, 44);
        hostPanel.SetBounds(0, toolbarHeight + 44, width,
            Math.Max(0, ClientSize.Height - toolbarHeight - 44));
        if (wrapButtons)
        {
            for (int row = 0; row < 2; row++)
            {
                int right = width - 20;
                for (int i = row * 2 + 1; i >= row * 2; i--)
                {
                    right -= toolbarButtons[i].Width;
                    toolbarButtons[i].Left = right;
                    toolbarButtons[i].Top = 58 + row * 42;
                    right -= 8;
                }
            }
        }
        else
        {
            int right = width - 20;
            for (int i = toolbarButtons.Length - 1; i >= 0; i--)
            {
                right -= toolbarButtons[i].Width;
                toolbarButtons[i].Left = right;
                toolbarButtons[i].Top = twoRows ? 58 : 12;
                right -= 8;
            }
        }
        findButton.Left = width - 20 - findButton.Width;
        findHost.Width = Math.Max(160, findButton.Left - 28);
        findBox.Width = Math.Max(80, findHost.Width - 48);
    }

    // 从当前光标处往下查找，找不到从头再找一遍；状态行报
    // 第几处/共几处/第几行（原先只报字符位置，对排查没用）
    private void FindNext()
    {
        string keyword = findBox.Text.Trim();
        if (keyword.Length == 0)
        {
            statusLabel.Text = I18n.T("在日志中查找…");
            findBox.Focus();
            return;
        }
        if (textBox.TextLength == 0)
        {
            statusLabel.Text = I18n.T("暂无日志。运行和设备操作记录会显示在这里。");
            return;
        }
        string text = textBox.Text;
        int start = textBox.SelectionStart + Math.Max(1, textBox.SelectionLength);
        int index = text.IndexOf(keyword, Math.Min(start, text.Length),
            StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            index = text.IndexOf(keyword, 0, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            statusLabel.Text = I18n.T("未找到匹配内容，换个关键词试试");
            return;
        }
        // 数总匹配数与当前是第几处（512KB 内全量数一遍很便宜）
        int total = 0, ordinal = 0, scan = 0;
        while (scan <= text.Length - keyword.Length)
        {
            int hit = text.IndexOf(keyword, scan,
                StringComparison.OrdinalIgnoreCase);
            if (hit < 0) break;
            total++;
            if (hit <= index) ordinal = total;
            scan = hit + keyword.Length;
        }
        int line = 1;
        for (int i = 0; i < index; i++) if (text[i] == '\n') line++;
        textBox.Focus();
        textBox.Select(index, keyword.Length);
        textBox.ScrollToCaret();
        statusLabel.Text = String.Format(
            I18n.T("第 {0}/{1} 处匹配 · 第 {2} 行"), ordinal, total, line);
    }

    private void Reload()
    {
        bool truncated;
        long totalBytes;
        string text = Program.ReadLogTail(512 * 1024,
            out truncated, out totalBytes);
        string sizeKb = (totalBytes / 1024.0).ToString("0.0",
            CultureInfo.CurrentCulture);
        if (text == null)
        {
            // 读取失败与暂无日志分开提示，不把错误当正文显示/复制
            textBox.Text = "";
            logEmptyLabel.Text = I18n.T("日志读取失败，请稍后重试");
            logEmptyLabel.Visible = true;
            logEmptyLabel.BringToFront();
            statusLabel.Text = I18n.T("日志读取失败，请稍后重试");
            return;
        }
        // 日志文件只剩 BOM（清空后写入失败等）也算空日志：
        // Trim 不去掉 U+FEFF，不处理会显示空白区且无空状态文案
        if (text.Trim(' ', '\t', '\r', '\n', '\uFEFF').Length == 0)
        {
            // 空日志：正文区居中显示空状态文案，副标题只报行数不重复文案；
            // 文本框保持真空，复制/查找不会拿到空状态占位字
            textBox.Text = "";
            textBox.SelectionStart = 0;
            logEmptyLabel.Text = I18n.T("暂无日志。运行和设备操作记录会显示在这里。");
            logEmptyLabel.Visible = true;
            logEmptyLabel.BringToFront();
            statusLabel.Text = String.Format(
                I18n.T("共 {0} 行 · 日志文件 {1} KB"), 0, sizeKb);
            return;
        }
        logEmptyLabel.Visible = false;
        // 去掉文件头 BOM；换行统一成 CRLF（只有 LF 的手工日志
        // 在多行文本框里不分行）；超大单行截断显示并注明，
        // 避免 WordWrap 关闭时一整行 512KB 把滚动/渲染拖死
        string normalized = text.TrimStart('\uFEFF')
            .Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        int lineCount = lines.Length;
        if (lineCount > 0 && lines[lineCount - 1].Length == 0)
            lineCount--; // 末尾换行不算多一行
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Length > 2000)
                lines[i] = lines[i].Substring(0, 1000)
                    + I18n.T("…（本行过长，显示时已截断）")
                    + lines[i].Substring(lines[i].Length - 1000);
        textBox.Text = String.Join("\r\n", lines);
        // 自动滚到底部看最新记录
        textBox.SelectionStart = textBox.TextLength;
        textBox.ScrollToCaret();
        statusLabel.Text = truncated
            ? String.Format(I18n.T(
                "最后 512 KB 内共 {0} 行 · 日志文件 {1} KB · 更早日志未显示"),
                lineCount, sizeKb)
            : String.Format(I18n.T("共 {0} 行 · 日志文件 {1} KB"),
                lineCount, sizeKb);
    }
}

// ---------- 自绘确认框（替代系统 MessageBox 的 Yes/No 确认） ----------
// 与设置页同一套主题/字体/圆角，出现时淡入；危险操作（禁用设备、
// 清空日志）确认按钮为红色，普通确认（导入配置等）为主题色。
// Enter=确定、Esc=取消，与系统确认框习惯一致。
internal class ConfirmDialog : Form
{
    public static bool Ask(string text, string title, bool danger)
    { return Ask(null, text, title, danger); }

    public static bool Ask(IWin32Window owner, string text, string title, bool danger)
    {
        using (ConfirmDialog dialog = new ConfirmDialog(text, title, danger))
            return (owner == null ? dialog.ShowDialog()
                : dialog.ShowDialog(owner)) == DialogResult.OK;
    }

    private ConfirmDialog(string text, string title, bool danger)
    {
        ThemePalette theme = ThemePalette.Resolve();
        Text = title ?? "DevicePilot";
        text = text ?? "";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        // 无 owner 时（托盘菜单禁用设备）CenterParent 无父窗可依，
        // 明确居中屏幕；有 owner 时 ShowDialog(owner) 仍按父窗居中
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = theme.Bg; ForeColor = theme.Fg;
        Font = Design.UiFont(9.5f,false);
        Anim.FadeInForm(this);
        Shown += delegate { SettingsForm.ApplyWindowFrame(Handle); };

        Label message = new Label
        {
            Text = text, UseMnemonic = false,
            // 正文无障碍名与角色：读屏聚焦/浏览时能完整读出确认内容
            AccessibleName = text,
            AccessibleRole = AccessibleRole.StaticText,
            Font = Design.UiFont(9.5f,false), ForeColor = theme.Fg,
            BackColor = Color.Transparent, Left = 24, Top = 22, Width = 392
        };
        Size measured = TextRenderer.MeasureText(text, message.Font,
            new Size(392, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        // 长设备名等极端文案钳高并省略号收尾：弹窗绝不超出屏幕、
        // 按钮始终可见可点（完整设备名在菜单/列表里能看到）
        message.AutoEllipsis = measured.Height > 360;
        message.Height = Math.Max(24, Math.Min(360, measured.Height + 4));
        Controls.Add(message);

        int buttonTop = message.Top + message.Height + 22;
        ClientSize = new Size(440, buttonTop + 38 + 20);
        // 按钮宽按当前语言文案实测（德文 Bestätigen/Abbrechen 等），
        // 确认钮右边缘对齐文案右边缘，取消钮在其左侧，间距 12
        Font buttonFont = Design.UiFont(9f,false);
        int cancelWidth = Math.Max(92,
            TextRenderer.MeasureText(I18n.T("取消"), buttonFont).Width + 28);
        int confirmWidth = Math.Max(92,
            TextRenderer.MeasureText(I18n.T("确定"), buttonFont).Width + 28);
        Button cancel = new Button
        {
            Text = I18n.T("取消"),
            FlatStyle = FlatStyle.Flat,
            // hairline 边框：浅色下 field 与底色接近，无边框时
            // 按钮边界几乎看不见（与日志窗按钮同一公式）
            FlatAppearance = { BorderSize = 1,
                BorderColor = Design.Hairline(theme.Field, theme.Fg) },
            BackColor = theme.Field, ForeColor = theme.Fg,
            Font = buttonFont, Cursor = Cursors.Hand,
            Bounds = new Rectangle(416 - confirmWidth - 12 - cancelWidth,
                buttonTop, cancelWidth, 38),
            DialogResult = DialogResult.Cancel
        };
        Color confirmColor = A11y.HighContrast
            ? SystemColors.Highlight
            : danger
            ? (theme.Dark ? Color.FromArgb(200, 60, 52)
                          : Color.FromArgb(190, 40, 34))
            : theme.Accent;
        Button confirm = new Button
        {
            Text = I18n.T("确定"),
            FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 },
            BackColor = confirmColor,
            ForeColor = Design.OnColor(confirmColor),
            Font = Design.UiFont(9f,true), Cursor = Cursors.Hand,
            Bounds = new Rectangle(416 - confirmWidth, buttonTop,
                confirmWidth, 38),
            DialogResult = DialogResult.OK
        };
        HoverFx.Attach(cancel, Design.RadiusControl);
        HoverFx.Attach(confirm, Design.RadiusControl);
        // HoverFx 只做 hover 染色，圆角要另套 Region（与设置页按钮一致），
        // 否则按钮是直角；SizeChanged 兜住 DPI 缩放后的尺寸变化
        cancel.SizeChanged += delegate
            { SettingsForm.ApplyCorners(cancel, Design.RadiusControl); };
        confirm.SizeChanged += delegate
            { SettingsForm.ApplyCorners(confirm, Design.RadiusControl); };
        SettingsForm.ApplyCorners(cancel, Design.RadiusControl);
        SettingsForm.ApplyCorners(confirm, Design.RadiusControl);
        Controls.Add(cancel);
        Controls.Add(confirm);
        // 危险确认不设默认按钮：Enter 不误触确定，必须明确点选
        // 或 Tab 到确定按钮；非危险确认保留 Enter 快捷确认
        AcceptButton = danger ? null : confirm;
        CancelButton = cancel;
        AccessibleName = (title ?? "DevicePilot") + "。" + text;
        // Tab 顺序自左而右：取消→确定（Enter/Esc 仍走默认按钮）；
        // 初始焦点给取消，危险确认不误触
        A11y.ApplyTabOrder(this);
        ActiveControl = cancel;
    }
}

// ---------- 更新提示弹窗（新版版本号 + 发行说明 + 打开下载页） ----------
internal class UpdateDialog : Form
{
    public UpdateDialog(string version, string notes, string url)
    {
        ThemePalette theme = ThemePalette.Resolve();
        Text = I18n.T("检查更新") + " · DevicePilot";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(520, 420);
        BackColor = theme.Bg; ForeColor = theme.Fg;
        Font = Design.UiFont(9f,false);
        Anim.FadeInForm(this);
        Shown += delegate { SettingsForm.ApplyWindowFrame(Handle); };

        Label heading = new Label
        {
            Text = String.Format(I18n.T("发现新版本 {0}"), version),
            Font = Design.UiFont(14f,true),
            ForeColor = theme.Fg, AutoSize = true, Left = 24, Top = 20
        };
        Controls.Add(heading);
        Label sub = new Label
        {
            Text = String.Format(I18n.T("当前版本 {0}"), Program.CurrentVersion),
            Font = Design.UiFont(8.5f,false),
            ForeColor = theme.Muted, AutoSize = true, Left = 24, Top = 52
        };
        Controls.Add(sub);

        TextBox notesBox = new TextBox
        {
            Left = 24, Top = 84, Width = 472, Height = 252,
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            // 默认 MaxLength=32767 会静默截断长说明；说明已在解析时限长
            MaxLength = 0,
            Font = Design.UiFont(9f,false),
            BackColor = theme.Card, ForeColor = theme.Fg,
            BorderStyle = BorderStyle.None,
            Text = String.IsNullOrEmpty(notes) ? I18n.T("（无发行说明）") : notes
        };
        Controls.Add(notesBox);

        // 按钮宽按当前语言文案实测并右对齐（法/日/西长文案在
        // 固定 104/112 里会截断），与 ConfirmDialog 同一做法；
        // 次按钮加 hairline 边框，浅色下边界才看得见
        int closeWidth = Math.Max(104, TextRenderer.MeasureText(
            I18n.T("稍后再说"), Design.UiFont(9f,false)).Width + 28);
        int openWidth = Math.Max(112, TextRenderer.MeasureText(
            I18n.T("打开下载页"), Design.UiFont(9f,true)).Width + 28);
        Button close = new Button
        {
            Text = I18n.T("稍后再说"),
            FlatStyle = FlatStyle.Flat,
            FlatAppearance = { BorderSize = 1,
                BorderColor = Design.Hairline(theme.Field, theme.Fg) },
            BackColor = theme.Field, ForeColor = theme.Fg,
            Font = Design.UiFont(9f,false), Cursor = Cursors.Hand,
            Bounds = new Rectangle(496 - openWidth - 12 - closeWidth,
                356, closeWidth, 38),
            DialogResult = DialogResult.Cancel
        };
        Button open = new Button
        {
            Text = I18n.T("打开下载页"),
            FlatStyle = FlatStyle.Flat, FlatAppearance = { BorderSize = 0 },
            BackColor = theme.Accent, ForeColor = Design.OnColor(theme.Accent),
            Font = Design.UiFont(9f,true),
            Cursor = Cursors.Hand,
            Bounds = new Rectangle(496 - openWidth, 356, openWidth, 38),
            DialogResult = DialogResult.OK
        };
        HoverFx.Attach(close, Design.RadiusControl);
        HoverFx.Attach(open, Design.RadiusControl);
        // 同 ConfirmDialog：圆角 Region 另套，SizeChanged 兜 DPI 缩放
        close.SizeChanged += delegate
            { SettingsForm.ApplyCorners(close, Design.RadiusControl); };
        open.SizeChanged += delegate
            { SettingsForm.ApplyCorners(open, Design.RadiusControl); };
        SettingsForm.ApplyCorners(close, Design.RadiusControl);
        SettingsForm.ApplyCorners(open, Design.RadiusControl);
        open.Click += delegate
        {
            // 解析时已验过白名单，这里再验一次：弹窗不信任外部传入的 URL
            string target = Program.IsAllowedDownloadUrl(url) ? url
                : "https://github.com/coconutbobo/DevicePilot/releases/latest";
            try { using (Process.Start(target)) { } }
            catch (Exception ex)
            {
                Program.LogError("打开下载页失败：" + ex.Message);
                MessageBox.Show(this,
                    String.Format(I18n.T("出错：{0}。建议：查看日志后重试。"),
                        ex.Message),
                    "DevicePilot", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        };
        Controls.Add(close);
        Controls.Add(open);
        AcceptButton = open;
        CancelButton = close;
        A11y.ApplyTabOrder(this);
    }
}

internal class InstallTrayForm : Form
{
    public bool SelectedTouchpad { get; private set; }
    public bool SelectedMouse { get; private set; }
    public bool SelectedMicrophone { get; private set; }
    public bool SelectedSpeaker { get; private set; }
    public bool SelectedCamera { get; private set; }
    // 是否明确点了「保持当前配置」（与点 X/Esc 取消安装区分，
    // 两者 DialogResult 同为 Cancel）
    public bool SkipRequested { get; private set; }

    public InstallTrayForm()
    {
        ThemePalette theme = ThemePalette.Resolve();
        Text = "DevicePilot";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(440, 392);
        BackColor = theme.Bg;
        ForeColor = theme.Fg;
        Font = Design.UiFont(9f,false);
        Anim.FadeInForm(this);
        Shown += delegate { SettingsForm.ApplyWindowFrame(Handle); };

        Label heading = new Label
        {
            Text = I18n.T("选择托盘图标"),
            Font = Design.UiFont(14f,true),
            ForeColor = theme.Fg,
            AutoSize = true,
            Left = 24,
            Top = 20
        };
        Controls.Add(heading);

        Label subtitle = new Label
        {
            Text = I18n.T("勾选要在托盘显示的设备图标（可多选，稍后也可在设置里调整）："),
            Font = Design.UiFont(8.5f,false),
            ForeColor = theme.Muted,
            Location = new Point(24, 52),
            Size = new Size(392, 36)
        };
        Controls.Add(subtitle);

        string[] keys = new string[] { "触控板", "鼠标", "麦克风", "扬声器", "摄像头" };
        bool[] defaults = new bool[]
        {
            Program.Config.ShowTrayIcon,
            Program.Config.ShowMouseTrayIcon,
            Program.Config.ShowMicrophoneTrayIcon,
            Program.Config.ShowSpeakerTrayIcon,
            Program.Config.ShowCameraTrayIcon
        };
        ToggleSwitch[] switches = new ToggleSwitch[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            int y = 100 + i * 42;
            ToggleSwitch toggle = new ToggleSwitch
            {
                Left = 370,
                Top = y + 1,
                Width = 46,
                Height = 26,
                Checked = defaults[i],
                AccentColor = theme.Accent,
                OffColor = theme.Muted
            };
            Label label = new Label
            {
                Text = I18n.T(keys[i]),
                Font = Design.UiFont(9.5f,false),
                ForeColor = theme.Fg,
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(24, y + 3),
                Cursor = Cursors.Hand
            };
            label.Click += delegate { toggle.Checked = !toggle.Checked; };
            A11y.NameSwitch(toggle,
                String.Format(I18n.T("托盘图标：{0}"), I18n.T(keys[i])));
            Controls.Add(label);
            Controls.Add(toggle);
            switches[i] = toggle;
        }

        Panel divider = new Panel
        {
            Left = 24,
            Top = 316,
            Width = 392,
            Height = 1,
            BackColor = Design.Hairline(theme.Bg, theme.Fg)
        };
        Controls.Add(divider);

        // 按钮宽按文案实测并右对齐（法/德长文案在固定宽里截断），
        // 次按钮加 hairline 边框，浅色下边界才看得见
        int skipWidth = Math.Max(134, TextRenderer.MeasureText(
            I18n.T("保持当前配置"), Design.UiFont(9f,false)).Width + 28);
        int okWidth = Math.Max(124, TextRenderer.MeasureText(
            I18n.T("确定并安装"), Design.UiFont(9f,true)).Width + 28);
        Button skipBtn = new Button
        {
            Text = I18n.T("保持当前配置"),
            FlatStyle = FlatStyle.Flat,
            FlatAppearance = { BorderSize = 1,
                BorderColor = Design.Hairline(theme.Field, theme.Fg) },
            BackColor = theme.Field,
            ForeColor = theme.Fg,
            Font = Design.UiFont(9f,false),
            Cursor = Cursors.Hand,
            Bounds = new Rectangle(416 - okWidth - 12 - skipWidth,
                334, skipWidth, 36),
            DialogResult = DialogResult.Cancel
        };
        Button okBtn = new Button
        {
            Text = I18n.T("确定并安装"),
            FlatStyle = FlatStyle.Flat,
            FlatAppearance = { BorderSize = 0 },
            BackColor = theme.Accent,
            ForeColor = Design.OnColor(theme.Accent),
            Font = Design.UiFont(9f,true),
            Cursor = Cursors.Hand,
            Bounds = new Rectangle(416 - okWidth, 334, okWidth, 36),
            DialogResult = DialogResult.OK
        };
        skipBtn.Click += delegate { SkipRequested = true; };
        okBtn.Click += delegate
        {
            SelectedTouchpad = switches[0].Checked;
            SelectedMouse = switches[1].Checked;
            SelectedMicrophone = switches[2].Checked;
            SelectedSpeaker = switches[3].Checked;
            SelectedCamera = switches[4].Checked;
        };
        HoverFx.Attach(skipBtn, Design.RadiusControl);
        HoverFx.Attach(okBtn, Design.RadiusControl);
        // 同 ConfirmDialog：圆角 Region 另套，SizeChanged 兜 DPI 缩放
        skipBtn.SizeChanged += delegate
            { SettingsForm.ApplyCorners(skipBtn, Design.RadiusControl); };
        okBtn.SizeChanged += delegate
            { SettingsForm.ApplyCorners(okBtn, Design.RadiusControl); };
        SettingsForm.ApplyCorners(skipBtn, Design.RadiusControl);
        SettingsForm.ApplyCorners(okBtn, Design.RadiusControl);
        Controls.Add(skipBtn);
        Controls.Add(okBtn);
        AcceptButton = okBtn;
        // 不设 CancelButton：Esc 若走 skipBtn 的 Click 会误置
        // SkipRequested，把「取消安装」变成「保持配置继续安装」。
        // Esc 由 ProcessCmdKey 直接取消（SkipRequested 保持 false）。
        KeyPreview = true;
        // Tab 顺序：五个开关自上而下→保持当前配置→确定并安装
        A11y.ApplyTabOrder(this);
    }

    // Esc=取消安装（与点 X 同口径），不触发「保持当前配置」
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

internal class SettingsForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);
    private static SettingsForm instance;
    private Button updateButton; // 检查更新按钮（结果投递时恢复）
    // 检查更新结果缓存：检查中关窗、结果回来时无窗可投递则
    // 先缓存，下次打开设置时投递，不静默丢失
    private static readonly object pendingUpdateLock = new object();
    private static bool hasPendingUpdateResult;
    private static string pendingUpdateError, pendingUpdateVersion;
    private static string pendingUpdateNotes, pendingUpdateUrl;
    private static bool reopeningSettings; // 主题/语言重建窗体中，关窗不退出进程
    private static int restorePageIndex = -1;
    private static Point restoreLocation;
    // 重建窗体保留状态（主题/语言/HC 切换、导入后重开共用）：
    // WindowState/搜索词/筛选/视图模式/选中设备/滚动位置
    private static FormWindowState restoreWindowState;
    private static bool hasRestoreWindowState;
    private static bool? restoreRadarMode;
    private static int restoreCategoryIndex = -1;
    private static string restoreDeviceSearch;
    private static string restoreGlobalSearch;
    private static string restoreSelectedDeviceId;
    private static string restoreShortcutDeviceId;
    private static int restoreDeviceFirstIndex = -1;
    private static int[] restorePageScroll; // 每页纵向滚动偏移
    private static string restoreFocusKey; // 重建前焦点控件键（见 FocusKeyOf）
    private static int restoreFocusSelStart, restoreFocusSelLength; // 文本框光标/选区
    private bool restoringState; // 构造恢复期间抑制搜索/筛选 handler
    private bool deviceScanPendingRerun; // 设备扫描中又收到刷新请求
    private bool deviceScanPendingShowError; // 待重跑请求中任一要求报错则报错
    private int lastDeviceScanStartTick; // 上次设备扫描启动时刻（同步节流）
    private bool deviceOperationInFlight; // 设置页发起的设备启停进行中
    private List<DeviceCandidate> lastDeviceSource; // 已同步到类别缓存/快捷键列表的清单引用
    private int[] pendingPageScroll; // 待各页首次显示时应用的滚动偏移
    private readonly int[] pageScrollMemory = new int[5]; // 各页最近滚动偏移（切页前记录）
    private string pendingFocusKey; // Shown 后恢复的焦点控件键
    private int pendingFocusSelStart, pendingFocusSelLength;
    private string constructedLanguage; // 构造时界面语言，变化则重建
    private ToggleSwitch autostartSwitch, autoMouseSwitch; // 常规页两开关（RefreshState 同步）
    private DarkCombo themeCombo, accentModeCombo, languageCombo; // 外观页三下拉
    private Button accentColorButton; // 选择颜色按钮（色块随配置同步）
    private bool accentCustomMode; // 主题色是否为自定义（按钮绘制/样式）
    private Panel powerSceneCard; // 电源场景卡片（电池行显隐调高）
    private Label powerBatteryCaption, powerBatteryNote; // 电池行标签/说明
    private string constructedPaletteKey; // 构造时主题指纹，变化则重建
    private bool themeRebuildQueued; // 主题重建已投递，防重复
    private int constructedDpi; // 构造/首次显示时 DPI，跨屏变化据此重建
    private System.Windows.Forms.Timer dpiRebuildTimer; // DPI 变化防抖重建
    private FlowLayoutPanel currentPage;
    private Button[] navButtons;
    private ToggleSwitch globalHotkeyToggle;
    private DarkCombo startupCombo, permissionCombo, clickCombo;
    private DarkCombo powerPluggedCombo, powerBatteryCombo; // 电源场景两行下拉
    private DarkCombo shortcutDeviceCombo;
    private DarkCombo categoryCombo;
    private DeviceTableView deviceList;
    private DeviceRadarView deviceRadar;
    private Panel devicePagePanel;
    private Label deviceHotkeyGlobalLabel;
    private Button deviceHotkeyButton, deviceHotkeyClearButton, enableDeviceButton, disableDeviceButton, targetDeviceButton;
    private Button deviceScanButton, radarModeButton, tableModeButton;
    private TextBox deviceSearchBox;
    private CardPanel deviceSearchHost;
    private Label deviceSearchClear; // 设备搜索清除按钮（有输入时出现）
    private System.Windows.Forms.Timer deviceSearchBorderTimer; // 设备搜索焦点描边过渡
    private Label deviceCountLabel;
    private Label touchpadStatusLabel;
    private Label touchpadStatusHint; // 状态卡提示行：怎么开关/怎么恢复/未识别怎么办
    private bool touchpadCacheTried;
    // 触控板状态后台查询：-2=尚未查到（显示检测中），
    // 单飞+待重跑只在 UI 线程读写，WMI 查询在后台执行
    private int touchpadStatusCode = -2;
    private bool touchpadStatusQueryRunning;
    private bool touchpadStatusQueryPending;
    private bool historyRefreshPending; // 历史回调到达时句柄未创建，Shown 补渲染
    private Button touchpadToggleButton;
    private Panel hotkeyOverviewPanel;
    private Panel historyCard;       // 常规页「最近操作」卡片
    private Panel historyPanel;      // 卡片内记录行容器
    private string historySignature; // 已渲染内容签名，避免无变化重建
    private long historyNewestTicks; // 已渲染最新记录时间（仅它变了才高亮）
    private System.Windows.Forms.Timer historyAnimTimer;
    private Label deviceHotkeyHint;  // 快捷键录制实时提示行
    private int pendingHotkeyModifiers, pendingHotkeyKey; // 录制中待确认组合键
    private bool pendingHotkeyAvailable; // 待确认组合键是否可用
    private string captureFeedbackKey;   // 当前提示签名，避免重复动画
    private System.Windows.Forms.Timer captureAnimTimer;
    private Color sidebarBg;
    private Label deviceHotkeyEnabledLabel;
    private int deviceScanGeneration; // 扫描代次，超时后迟到结果丢弃
    // 扫描完成时句柄未创建（构造期发起）：结果先存这里，
    // Shown 时补应用，不进按钮永久禁用/正在刷新的死状态
    private bool scanResultPendingApply;
    private int pendingScanGeneration;
    private List<DeviceCandidate> pendingScanResult;
    private Exception pendingScanFailure;
    private bool pendingScanShowError;
    private string pendingScanOriginalText;
    private int pendingScanOperationGeneration;
    private Label pageTitleLabel;
    private int pagePadLeft = 28;
    private System.Windows.Forms.Timer pageAnimTimer;
    private System.Windows.Forms.Timer statusAnimTimer; // 状态文字颜色过渡
    private System.Windows.Forms.Timer scanTimeoutTimer; // 设备扫描超时
    private bool statusColorReady; // 状态色已初始化（首次直接到位不动画）
    private string lastDeviceFilterKey; // 上次分类+搜索词（变化才淡入列表）
    private bool firstPageShow = true;
    private int lastNavIndex = -1;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    private ToggleSwitch deviceHotkeyGlobal;
    private ToggleSwitch deviceHotkeyEnabled;
    private ToolTip deviceToolTip;
    private FlowLayoutPanel page;
    private FlowLayoutPanel pageGeneral, pageDevices, pageAppearance, pageTray, pageAbout;
    private bool capturingDeviceHotkey, loading;
    private string captureDeviceId;
    private Dictionary<string,ToggleSwitch> trayIconSwitches=new Dictionary<string,ToggleSwitch>(StringComparer.OrdinalIgnoreCase);
    // 类别下拉的内部键（顺序与显示项一一对应，过滤逻辑只认内部键）
    private static readonly string[] categoryKeys=new string[]{"全部设备","触控板","鼠标","麦克风","扬声器","音频设备","摄像头","键盘（受保护）","系统/存储（受保护）"};
    private bool radarMode = true;
    private bool deviceScanDone;
    private bool deviceScanFailed; // 最近一次扫描失败/超时（空状态与计数文案据此区分）
    private int allDevicesOperationGeneration; // allDevices 扫描开始时的操作代次
    private bool deviceScanRunning;
    private List<DeviceCandidate> allDevices = new List<DeviceCandidate>();
    private List<DeviceCandidate> candidates = new List<DeviceCandidate>();
    private List<DeviceCandidate> shortcutDevices = new List<DeviceCandidate>();
    private Color bg, card, fg, muted, accent, field;
    // 全局搜索（侧边栏搜索框 + 结果下拉 + 定位高亮）
    private Panel settingsSidebar;
    private CardPanel globalSearchHost;
    private TextBox globalSearchBox;
    private Label globalSearchClear;
    private SearchResultsPanel searchResults;
    private List<SearchEntry> searchEntries;
    private readonly Dictionary<string,Control> searchAnchors =
        new Dictionary<string,Control>();
    private System.Windows.Forms.Timer searchBorderTimer; // 搜索框焦点描边过渡
    private System.Windows.Forms.Timer jumpTimer;         // 等切页动画落定再滚动
    private System.Windows.Forms.Timer highlightTimer;    // 定位行高亮
    private Control highlightHost;                        // 高亮所在卡片
    private Rectangle highlightRect;                      // 高亮行（卡片坐标）
    private double highlightStrength;                     // 高亮强度 0..1
    private bool highlightOutline;                        // 减少动画：静态描边
    private PaintEventHandler highlightPaintHandler;
    private bool suppressSearchShow;                      // 跳转回焦时不重开下拉

    public static void ShowSingleton()
    {
        if (instance == null || instance.IsDisposed) { instance = new SettingsForm(); instance.Show(); }
        else
        {
            instance.RefreshState();
            if (instance.WindowState == FormWindowState.Minimized)
                instance.WindowState = FormWindowState.Normal;
            instance.EnsureOnScreen();
            instance.Activate();
        }
        // 检查更新期间关过窗：缓存的结果在重开时投递一次
        string error, version, notes, url;
        lock (pendingUpdateLock)
        {
            if (!hasPendingUpdateResult) return;
            hasPendingUpdateResult = false;
            error = pendingUpdateError; version = pendingUpdateVersion;
            notes = pendingUpdateNotes; url = pendingUpdateUrl;
            pendingUpdateError = pendingUpdateVersion = null;
            pendingUpdateNotes = pendingUpdateUrl = null;
        }
        SettingsForm target = instance;
        try
        {
            target.BeginInvoke(new MethodInvoker(delegate
            {
                if (!target.IsDisposed)
                    target.ShowUpdateResult(error, version, notes, url);
                else
                    CacheUpdateResult(error, version, notes, url);
            }));
        }
        catch
        {
            // 投递失败把结果放回缓存，下次打开再投
            lock (pendingUpdateLock)
            {
                hasPendingUpdateResult = true;
                pendingUpdateError = error;
                pendingUpdateVersion = version;
                pendingUpdateNotes = notes;
                pendingUpdateUrl = url;
            }
        }
    }

    // 检查更新结果统一投递：当前有设置窗就投给当前窗（可能
    // 已不是发起检查的那个窗），无窗则缓存待重开时投递
    private static void DeliverUpdateResult(string error,
        string version, string notes, string url)
    {
        SettingsForm target = instance;
        if (target != null && !target.IsDisposed
            && target.IsHandleCreated)
        {
            try
            {
                target.BeginInvoke(new MethodInvoker(delegate
                {
                    if (!target.IsDisposed)
                        target.ShowUpdateResult(
                            error, version, notes, url);
                    else
                        CacheUpdateResult(error, version, notes, url);
                }));
                return;
            }
            catch (Exception ex)
            {
                Program.LogError("检查更新回调投递失败，改为缓存："
                    + ex.Message);
            }
        }
        CacheUpdateResult(error, version, notes, url);
    }

    private static void CacheUpdateResult(string error,
        string version, string notes, string url)
    {
        lock (pendingUpdateLock)
        {
            hasPendingUpdateResult = true;
            pendingUpdateError = error;
            pendingUpdateVersion = version;
            pendingUpdateNotes = notes;
            pendingUpdateUrl = url;
        }
    }
    // 窗口完全落在所有显示器工作区之外（拔屏/改分辨率后）时钳回可见区，
    // 否则第二实例/托盘点击只 Activate 一个看不见的窗口；部分露在
    // 屏幕边缘是用户自己拖的，不干预
    private void EnsureOnScreen()
    {
        if (WindowState != FormWindowState.Normal) return;
        foreach (Screen screen in Screen.AllScreens)
            if (screen.WorkingArea.IntersectsWith(Bounds)) return;
        Location = ClampToWorkingArea(Location, Size);
    }
    public static void RefreshIfOpen() { if (instance != null && !instance.IsDisposed) instance.RefreshState(); }

    // 设置保存统一口径：保存失败先回滚 Config 与控件再提示，
    // 副作用（重注册快捷键/重开窗口/自动化/图标显隐）只在
    // 保存成功后由调用方执行，绝不留「界面已变、磁盘没变」
    private bool SaveOrRollback(Action rollback)
    {
        if (Program.Config.Save()) return true;
        try { if (rollback != null) rollback(); }
        catch (Exception ex)
        {
            // 回滚本身失败必须留痕：内存/控件可能与磁盘不一致，
            // 静默吞掉会让后续排查无从下手
            Program.LogError("配置保存失败后回滚异常："
                + ex.Message);
        }
        Program.NotifyConfigSaveFailure();
        return false;
    }

    private void RollbackCombo(DarkCombo combo, int oldIndex)
    {
        if (combo == null) return;
        bool wasLoading = loading;
        loading = true;
        try { combo.SelectedIndex = oldIndex; }
        finally { loading = wasLoading; }
    }

    private void RollbackSwitch(ToggleSwitch toggle, bool oldValue)
    {
        if (toggle == null) return;
        bool wasLoading = loading;
        loading = true;
        try { toggle.Checked = oldValue; }
        finally { loading = wasLoading; }
    }

    private bool GetTrayIconConfig(string category)
    {
        if (category == "触控板") return Program.Config.ShowTrayIcon;
        if (category == "鼠标") return Program.Config.ShowMouseTrayIcon;
        if (category == "麦克风") return Program.Config.ShowMicrophoneTrayIcon;
        if (category == "扬声器") return Program.Config.ShowSpeakerTrayIcon;
        return Program.Config.ShowCameraTrayIcon;
    }

    private void SetTrayIconConfig(string category, bool value)
    {
        if (category == "触控板") Program.Config.ShowTrayIcon = value;
        else if (category == "鼠标") Program.Config.ShowMouseTrayIcon = value;
        else if (category == "麦克风") Program.Config.ShowMicrophoneTrayIcon = value;
        else if (category == "扬声器") Program.Config.ShowSpeakerTrayIcon = value;
        else Program.Config.ShowCameraTrayIcon = value;
    }

    private void OnTrayIconSwitch(string category, bool value)
    {
        bool oldValue = GetTrayIconConfig(category);
        SetTrayIconConfig(category, value);
        ToggleSwitch toggle;
        trayIconSwitches.TryGetValue(category, out toggle);
        if (!SaveOrRollback(delegate
            {
                SetTrayIconConfig(category, oldValue);
                RollbackSwitch(toggle, oldValue);
            })) return;
        if (category == "触控板") Program.SetTrayIconVisible(value);
        else Program.SetCategoryTrayIconVisible(category, value);
    }
    // 独立设置进程 UiPost 回退：无托盘句柄时经设置窗投递 UI 线程
    public static bool TryBeginInvoke(Action action)
    {
        if (instance == null || instance.IsDisposed
            || !instance.IsHandleCreated) return false;
        try { instance.BeginInvoke(action); return true; }
        catch { return false; }
    }
    // 独立设置进程没有托盘气泡：警告/错误改弹窗告知（UI 线程调用）
    public static void ShowStandaloneNotice(string text, ToolTipIcon icon)
    {
        if (instance == null || instance.IsDisposed) return;
        try
        {
            MessageBox.Show(instance, text, I18n.T("DevicePilot"),
                MessageBoxButtons.OK,
                icon == ToolTipIcon.Error ? MessageBoxIcon.Error
                    : MessageBoxIcon.Warning);
        }
        catch { }
    }
    // 操作完成后台线程经 Program.UiPost 投递到 UI 线程后调用，只刷历史卡片
    public static void RefreshHistoryIfOpen()
    {
        // 捕获局部引用：检查与使用之间 instance 可能被
        // 关窗置空/换成新窗，委托内再判空防 NRE/刷错窗
        SettingsForm target = instance;
        if (target == null || target.IsDisposed) return;
        if (target.InvokeRequired)
        {
            try
            {
                target.BeginInvoke(new MethodInvoker(delegate
                {
                    if (!target.IsDisposed) target.UpdateHistoryCard();
                }));
            }
            catch { }
        }
        else target.UpdateHistoryCard();
    }
    public static void ApplyWindowFrame(IntPtr handle)
    {
        if (A11y.HighContrast) return;
        try
        {
            int backdrop = 3;
            DwmSetWindowAttribute(handle, 38, ref backdrop, sizeof(int));
            int corners = 2;
            DwmSetWindowAttribute(handle, 33, ref corners, sizeof(int));
        }
        catch { }
    }
    private SettingsForm()
    {
        ThemePalette palette = ThemePalette.Resolve();
        constructedPaletteKey = PaletteKey(palette);
        constructedLanguage = I18n.Current;
        bool dark = palette.Dark;
        bg = palette.Bg; card = palette.Card; fg = palette.Fg; muted = palette.Muted; accent = palette.Accent; field = palette.Field;
        // 设置窗口固定外框 1100×900（用户真机定的尺寸），不可拉伸、
        // 无最大化（双击标题栏也不最大化），保留最小化/关闭。
        // 布局是固定像素 + pt 字体，尺寸取物理像素原样复现真机
        // 截图；不按 DPI 放大外框——只放大外框不放大布局只会
        // 多出空白。工作区比固定尺寸还小时钳到工作区，免得
        // 窗口溢出屏幕拖不回来（钳后仍是固定尺寸不可拉伸）
        Text = "DevicePilot"; FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;MinimizeBox=true;
        Rectangle work=Screen.PrimaryScreen.WorkingArea;
        Size=new Size(Math.Min(1100,work.Width),Math.Min(900,work.Height));
        MinimumSize=Size; MaximumSize=Size;
        StartPosition = FormStartPosition.CenterScreen; BackColor = bg; ForeColor = fg;
        Shown += delegate { ApplyWindowFrame(Handle); constructedDpi = CurrentWindowDpi(); if(currentPage!=null)CenterPage(currentPage); ApplyRestoreScroll(); ApplyRestoreFocus();
            // 构造期历史重读回调因句柄未创建被记待补：首次
            // 显示时补渲染，不让历史卡片停在构造时的空快照
            if (historyRefreshPending)
            { historyRefreshPending = false; UpdateHistoryCard(); }
            // 构造期扫描在句柄创建前完成：补应用结果；
            // 无待应用结果但扫描已结束、按钮还停在禁用态
            // （投递失败等死状态）则恢复按钮并按需重扫
            if (scanResultPendingApply)
            {
                scanResultPendingApply = false;
                ApplyDeviceScanResult(pendingScanGeneration,
                    pendingScanResult, pendingScanFailure,
                    pendingScanShowError, pendingScanOriginalText,
                    pendingScanOperationGeneration);
                pendingScanResult = null;
                pendingScanFailure = null;
            }
            else if (!deviceScanRunning && deviceScanButton != null
                && !deviceScanButton.Enabled && !deviceScanDone)
            {
                deviceScanButton.Enabled = true;
                deviceScanButton.Text = I18n.T("刷新设备");
                LoadDeviceCategoryAsync(false);
            }
            // 设备操作回调曾投递失败复位过标志：Shown 时
            // 按当前状态刷新启停按钮，不永久禁用
            UpdateDeviceActionButtons();
            QueueTouchpadStatusQuery();
        };
        // 系统主题/高对比度中途切换：监听偏好变化，主题指纹变了
        // 就重建窗体保留页面与状态；FormClosed 必须退订防泄漏/误触发
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        Deactivate+=delegate{heldLocalHotkeyKey=0;if(capturingDeviceHotkey){capturingDeviceHotkey=false;captureDeviceId=null;Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();}};
        FormClosed+=delegate{if(capturingDeviceHotkey){capturingDeviceHotkey=false;Program.EndDeviceHotkeyCapture();}Anim.Stop(ref pageAnimTimer);Anim.Stop(ref historyAnimTimer);Anim.Stop(ref captureAnimTimer);Anim.Stop(ref statusAnimTimer);Anim.Stop(ref scanTimeoutTimer);Anim.Stop(ref dpiRebuildTimer);Anim.Stop(ref searchBorderTimer);Anim.Stop(ref deviceSearchBorderTimer);Anim.Stop(ref jumpTimer);Anim.Stop(ref highlightTimer);ClearSearchHighlight();SystemEvents.UserPreferenceChanged-=OnSystemPreferenceChanged;if(instance==this)instance=null;if(deviceToolTip!=null){deviceToolTip.Dispose();deviceToolTip=null;}if(Program.StandaloneSettings&&!reopeningSettings)Application.Exit();};
        Font = Design.UiFont(9f,false); KeyPreview = true; KeyDown += OnCaptureKeyDown; KeyUp += OnCaptureKeyUp;
        Panel header = new Panel { Dock=DockStyle.Top, Height=74, BackColor=bg };
        Font titleFont = Design.UiFont(17,true);
        // 标题高度按字体实测 + 余量：Windows 雅黑行高比 Mono QA 大，
        // 写死/AutoSize 会把字顶裁掉（真机截图「设备」只剩半截）
        int titleHeight = TextRenderer.MeasureText("设备Ag", titleFont).Height + 18;
        Label title = new Label { UseMnemonic=false, Text=I18n.T("常规"), Font=titleFont, ForeColor=fg, AutoSize=false, Left=28, Top=(74-titleHeight)/2, Width=640, Height=titleHeight, TextAlign=ContentAlignment.MiddleLeft, BackColor=Color.Transparent };
        pageTitleLabel = title;
        header.Controls.Add(title);
        pageGeneral = NewPage(); pageDevices = NewPage(); pageAppearance = NewPage(); pageTray = NewPage(); pageAbout = NewPage();
        page=pageGeneral;
        Panel pageHost=new Panel{Dock=DockStyle.Fill,BackColor=bg};
        pageHost.Controls.Add(pageAbout);pageHost.Controls.Add(pageTray);pageHost.Controls.Add(pageAppearance);pageHost.Controls.Add(pageDevices);pageHost.Controls.Add(pageGeneral);
        pageGeneral.BringToFront();
        Panel content=new Panel{Dock=DockStyle.Fill,BackColor=bg};content.Controls.Add(pageHost);content.Controls.Add(header);
        // 窗体级 Tab 顺序：侧边栏（搜索→导航）先于内容区（页面控件）；
        // WinForms 按同级 TabIndex 递归，故这里必须显式定序
        content.TabIndex=1;content.TabStop=false;
        header.TabIndex=0;header.TabStop=false;
        pageHost.TabIndex=1;pageHost.TabStop=false;
        sidebarBg=A11y.HighContrast?SystemColors.Window:dark?Color.FromArgb(32,34,37):Color.FromArgb(232,233,236);
        Panel sidebar = new Panel { Dock=DockStyle.Left, Width=220, BackColor=sidebarBg };
        sidebar.TabIndex=0;sidebar.TabStop=false;
        Controls.Add(content);Controls.Add(sidebar);
        // 品牌区：拉丁字标用 Segoe UI Semibold（比雅黑 Bold 轻一档、
        // 字形更收），13pt + 0.4px 字距；版本号紧贴字标下方左对齐，
        // 与搜索框（Top=80）留约 17px 呼吸感。版本号走 CurrentVersion，
        // 不再硬编码，免得发版时漏改侧边栏
        BrandMark brandMark = new BrandMark { Left=16, Top=16, MarkColor=accent };
        sidebar.Controls.Add(brandMark);
        BrandLabel brand = new BrandLabel { Text="DevicePilot", AccessibleName="DevicePilot", Left=64,Top=11,Width=154,Height=34,Font=Design.UiFont("Segoe UI Semibold",13.5f,FontStyle.Regular),ForeColor=fg };
        sidebar.Controls.Add(brand);
        Label versionLabel=new Label{Text="v"+Program.CurrentVersion,Left=65,Top=46,Width=140,Height=20,Font=Design.UiFont("Segoe UI",8.5f,FontStyle.Regular),ForeColor=muted,BackColor=Color.Transparent};sidebar.Controls.Add(versionLabel);
        settingsSidebar=sidebar;
        // 全局搜索框（macOS 系统设置式）：圆角容器 + 自绘放大镜 + 占位文案，
        // 样式与设备页搜索框同一套（field 底 + hairline 描边，聚焦时描边
        // 向主题色过渡）；导航区随之下移 38px，固定窗高 900 放得下
        globalSearchHost=new CardPanel{Left=12,Top=80,Width=196,Height=34,CornerRadius=Design.RadiusControl,CardColor=field,BorderColor=Design.Hairline(field,fg),BackColor=sidebarBg};
        SearchIcon globalSearchIcon=new SearchIcon{Left=10,Top=7,ForeColor=muted};
        globalSearchHost.Controls.Add(globalSearchIcon);
        // 空输入时输入框占满清除按钮的位置（宽 152），德/法占位文案
        // （Einstellungen suchen / Rechercher un réglage）才放得下不截断；
        // 有输入时收窄到 130，给右侧 ✕ 让位
        globalSearchBox=new TextBox{Font=Design.UiFont(9.5f,false),BackColor=field,ForeColor=fg,BorderStyle=BorderStyle.None,Left=36,Top=7,Width=152,Height=20,AccessibleName=I18n.T("搜索设置"),AccessibleDescription=I18n.T("输入关键词搜索设置，上下键选择，Enter 打开")};
        A11y.TrackInput(globalSearchBox);
        globalSearchBox.HandleCreated+=delegate{try{SendMessage(globalSearchBox.Handle,0x1501,IntPtr.Zero,I18n.T("搜索设置"));}catch{}};
        globalSearchBox.TextChanged+=delegate{
            if(restoringState)return;
            Anim.Stop(ref jumpTimer); // 改词取消旧搜索跳转
            bool hasText=globalSearchBox.Text.Length>0;
            if(globalSearchClear!=null)globalSearchClear.Visible=hasText;
            globalSearchBox.Width=hasText?130:152;
            UpdateSearchResults();
        };
        globalSearchBox.GotFocus+=delegate{
            AnimateSearchBorder(true);
            if(!suppressSearchShow&&globalSearchBox.Text.Trim().Length>0)UpdateSearchResults();
        };
        globalSearchBox.LostFocus+=delegate{AnimateSearchBorder(false);HideSearchResults();};
        globalSearchBox.PreviewKeyDown+=delegate(object sender,PreviewKeyDownEventArgs e){
            if(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down||e.KeyCode==Keys.Enter||e.KeyCode==Keys.Escape
                ||e.KeyCode==Keys.PageUp||e.KeyCode==Keys.PageDown
                ||e.KeyCode==Keys.Home||e.KeyCode==Keys.End)e.IsInputKey=true;
        };
        globalSearchBox.KeyDown+=OnGlobalSearchKeyDown;
        globalSearchHost.Controls.Add(globalSearchBox);
        // 清除按钮：有输入时出现，点击清空并保持焦点
        globalSearchClear=new Label{Text="✕",UseMnemonic=false,Font=Design.UiFont(9.5f,false),ForeColor=muted,BackColor=Color.Transparent,Left=168,Top=6,Width=22,Height=22,TextAlign=ContentAlignment.MiddleCenter,Cursor=Cursors.Hand,Visible=false,TabStop=false,AccessibleName=I18n.T("清空搜索"),AccessibleRole=AccessibleRole.PushButton};
        globalSearchClear.MouseEnter+=delegate{globalSearchClear.ForeColor=fg;};
        globalSearchClear.MouseLeave+=delegate{globalSearchClear.ForeColor=muted;};
        globalSearchClear.MouseDown+=delegate{globalSearchBox.Text="";globalSearchBox.Focus();};
        globalSearchHost.Controls.Add(globalSearchClear);
        sidebar.Controls.Add(globalSearchHost);
        // 结果下拉：自绘浮层（不进侧边栏，避免被导航选中态逻辑误认成按钮），
        // 样式对齐 DarkCombo 菜单（卡片底 + hairline + 圆角 + hover 过渡）
        searchResults=new SearchResultsPanel{
            Left=12,Top=118,Width=340,Height=56,Visible=false,
            SurfaceColor=card,TextColor=fg,MutedColor=muted,AccentColor=accent,
            HoverColor=Anim.Blend(card,fg,0.12),AccessibleName=I18n.T("搜索结果"),AccessibleRole=AccessibleRole.List};
        searchResults.Activated+=delegate(int index){
            if(index>=0&&index<searchResults.Items.Count)
                ActivateSearchEntry(searchResults.Items[index]);
        };
        Controls.Add(searchResults);
        Deactivate+=delegate{HideSearchResults();};
        Resize+=delegate{if(searchResults!=null&&searchResults.Visible)LayoutSearchResults();};
        // 选中态底色直接画在导航按钮自身（旧 pill 在按钮下层会被盖住看不见）
        Button navGeneral=NavButton(I18n.T("常规"),126,true,0); sidebar.Controls.Add(navGeneral);
        Button navDevices=NavButton(I18n.T("设备"),178,false,1); sidebar.Controls.Add(navDevices);
        Button navAppearance=NavButton(I18n.T("外观与语言"),230,false,2);sidebar.Controls.Add(navAppearance);
        Button navTray=NavButton(I18n.T("托盘与快捷键"),282,false,3);sidebar.Controls.Add(navTray);
        Button navAbout=NavButton(I18n.T("关于"),334,false,4);sidebar.Controls.Add(navAbout);

        Panel dev=PlainSection(pageDevices,716);devicePagePanel=dev;
        AddCaption(dev,I18n.T("本机硬件清单 · 受保护设备只能查看，不能开关"),18,8,true);
        deviceCountLabel=new Label{Text=I18n.T("正在刷新…"),AccessibleName=I18n.T("正在刷新…"),Font=Design.UiFont(8.5f,false),ForeColor=muted,BackColor=Color.Transparent,AutoSize=true,Top=8};
        dev.Controls.Add(deviceCountLabel);
        categoryCombo=new DarkCombo{Left=18,Top=34,Width=200,Font=Font,ForeColor=fg,FieldColor=field,MenuColor=card,HoverColor=ActiveNavColor(),AccentColor=accent,AccessibleLabel=I18n.T("类别")};
        categoryCombo.AddItems(Array.ConvertAll(categoryKeys,delegate(string k){return I18n.T(k);}));categoryCombo.SelectedIndex=0;dev.Controls.Add(categoryCombo);
        deviceScanButton=ActionButton(I18n.T("刷新设备"),false);dev.Controls.Add(deviceScanButton);
        deviceSearchHost=new CardPanel{CornerRadius=Design.RadiusControl,CardColor=field,BorderColor=Design.Hairline(field,fg),BackColor=card};
        SearchIcon deviceSearchIcon=new SearchIcon{Left=10,Top=7,ForeColor=muted};
        deviceSearchHost.Controls.Add(deviceSearchIcon);
        deviceSearchBox=new TextBox{Font=Design.UiFont(9.5f,false),BackColor=field,ForeColor=fg,BorderStyle=BorderStyle.None,Left=36,Top=7,Height=20,AccessibleName=I18n.T("搜索设备…"),AccessibleDescription=I18n.T("输入关键词筛选设备")};
        A11y.TrackInput(deviceSearchBox);
        deviceSearchBox.HandleCreated+=delegate{try{SendMessage(deviceSearchBox.Handle,0x1501,IntPtr.Zero,I18n.T("搜索设备…"));}catch{}};
        deviceSearchBox.TextChanged+=delegate{
            if(restoringState)return;
            // 有输入时出现清除按钮，输入区收窄给它让位（布局统一算宽）；
            // 空输入时输入区占满，占位文案才放得下不截断
            if(deviceSearchClear!=null)deviceSearchClear.Visible=deviceSearchBox.Text.Length>0;
            LayoutDeviceSearchBox();
            LoadDeviceCategory(false);
        };
        deviceSearchBox.GotFocus+=delegate{AnimateDeviceSearchBorder(true);};
        deviceSearchBox.LostFocus+=delegate{AnimateDeviceSearchBorder(false);};
        deviceSearchHost.Controls.Add(deviceSearchBox);
        // 清除按钮：与全局搜索同一套（✕ 标签、有输入才出现、点击清空保焦点）
        deviceSearchClear=new Label{Text="✕",UseMnemonic=false,Font=Design.UiFont(9.5f,false),ForeColor=muted,BackColor=Color.Transparent,Top=6,Width=22,Height=22,TextAlign=ContentAlignment.MiddleCenter,Cursor=Cursors.Hand,Visible=false,TabStop=false,AccessibleName=I18n.T("清空搜索"),AccessibleRole=AccessibleRole.PushButton};
        deviceSearchClear.MouseEnter+=delegate{deviceSearchClear.ForeColor=fg;};
        deviceSearchClear.MouseLeave+=delegate{deviceSearchClear.ForeColor=muted;};
        deviceSearchClear.MouseDown+=delegate{deviceSearchBox.Text="";deviceSearchBox.Focus();};
        deviceSearchHost.Controls.Add(deviceSearchClear);
        dev.Controls.Add(deviceSearchHost);
        radarModeButton=ActionButton(I18n.T("雷达"),true);dev.Controls.Add(radarModeButton);
        tableModeButton=ActionButton(I18n.T("列表"),false);dev.Controls.Add(tableModeButton);
        deviceRadar=new DeviceRadarView{Font=Font,SurfaceColor=card,MutedColor=muted,TextColor=fg,AccentColor=accent};
        deviceRadar.Categories.AddRange(new string[]{"触控板","鼠标","麦克风","扬声器","摄像头","键盘（受保护）","系统/存储（受保护）","音频设备"});dev.Controls.Add(deviceRadar);
        deviceList=new DeviceTableView{Font=Font,SurfaceColor=card,HeaderColor=card,TextColor=fg,MutedColor=muted,AccentColor=accent,ScrollColor=muted,EmptyText=I18n.T("正在刷新…")};dev.Controls.Add(deviceList);
        enableDeviceButton=ActionButton(I18n.T("启用设备"),true);dev.Controls.Add(enableDeviceButton);
        disableDeviceButton=ActionButton(I18n.T("禁用设备"),false);dev.Controls.Add(disableDeviceButton);
        targetDeviceButton=ActionButton(I18n.T("设为目标触控板"),false);dev.Controls.Add(targetDeviceButton);
        targetDeviceButton.Click+=delegate{SetTargetTouchpad(SelectedDevice());};
        deviceToolTip=new ToolTip{OwnerDraw=true,BackColor=card,ForeColor=fg,IsBalloon=false,AutoPopDelay=5000};
        deviceToolTip.Popup+=delegate(object sender,PopupEventArgs e){string text=deviceToolTip.GetToolTip(deviceList);Size size=TextRenderer.MeasureText(text,Font,new Size(520,300),TextFormatFlags.WordBreak);e.ToolTipSize=new Size(Math.Min(520,size.Width+18),size.Height+12);};
        deviceToolTip.Draw+=delegate(object sender,DrawToolTipEventArgs e){using(SolidBrush brush=new SolidBrush(card))e.Graphics.FillRectangle(brush,e.Bounds);using(Pen border=new Pen(muted))e.Graphics.DrawRectangle(border,e.Bounds.Left,e.Bounds.Top,e.Bounds.Width-1,e.Bounds.Height-1);TextRenderer.DrawText(e.Graphics,e.ToolTipText,Font,Rectangle.Inflate(e.Bounds,-8,-5),fg,TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);};
        categoryCombo.SelectedIndexChanged+=delegate{if(!restoringState)LoadDeviceCategory(false);};deviceScanButton.Click+=delegate{LoadDeviceCategoryAsync(true);};
        radarModeButton.Click+=delegate{radarMode=true;LayoutDevicePage();};tableModeButton.Click+=delegate{radarMode=false;LayoutDevicePage();deviceList.AnimateContentIn();};
        deviceRadar.CategorySelected+=delegate{radarMode=false;LayoutDevicePage();for(int i=0;i<categoryKeys.Length;i++)if(categoryKeys[i]==deviceRadar.SelectedCategory){categoryCombo.SelectedIndex=i;break;}};
        enableDeviceButton.Click+=delegate{ChangeSelectedDevice(true);};disableDeviceButton.Click+=delegate{ChangeSelectedDevice(false);};
        // 列表 Enter：切换选中设备启停，走同一确认流程
        deviceList.ItemActivated+=delegate{ToggleSelectedDevice();};
        deviceList.SelectedIndexChanged+=delegate{UpdateDeviceActionButtons();DeviceCandidate selected=SelectedDevice();if(deviceToolTip!=null)deviceToolTip.SetToolTip(deviceList,selected==null?"":selected.Name+"  ·  "+I18n.T(selected.Category)+"  ·  "+(selected.Protected?I18n.T("受保护"):selected.Code==0?I18n.T("已启用"):selected.Code==22?I18n.T("已禁用"):Program.UiStateText(selected.Code)));};
        pageDevices.SizeChanged+=delegate{LayoutDevicePage();};

        // 状态卡三行按实测字体高度排：雅黑行高比 Mono 大，
        // 写死 Top/Height 会让大字与提示行重叠、提示行被裁上半
        int captionH=TextRenderer.MeasureText("触控板Ag",Design.UiFont(9.5f,false)).Height+6;
        int statusH=TextRenderer.MeasureText("已关闭Ag",Design.UiFont(11f,true)).Height+10;
        int hintLineH=TextRenderer.MeasureText("提示Ag",Design.UiFont(8.5f,false)).Height+8;
        int statusTop=14+captionH+4;
        int hintTop=statusTop+statusH+6;
        Panel statusCard=PlainSection(page,hintTop+hintLineH+16);
        AddCaption(statusCard,I18n.T("触控板"),18,14);
        touchpadStatusLabel=new Label{Left=18,Top=statusTop,Width=420,Height=statusH,Font=Design.UiFont(11f,true),ForeColor=fg,BackColor=Color.Transparent,TextAlign=ContentAlignment.MiddleLeft};
        statusCard.Controls.Add(touchpadStatusLabel);
        // 提示行：首次打开设置就说清托盘开关方式与恢复入口；
        // 未识别/状态未知时换成可操作指引（ApplyTouchpadStatusCode 同步）
        touchpadStatusHint=new Label{Left=18,Top=hintTop,Width=620,Height=hintLineH,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,Font=Design.UiFont(8.5f,false),ForeColor=muted,BackColor=Color.Transparent,TabStop=false};
        statusCard.Controls.Add(touchpadStatusHint);
        touchpadToggleButton=ActionButton(I18n.T("切换触控板"),true);
        touchpadToggleButton.SetBounds(462,(statusCard.Height-40)/2,176,40);
        touchpadToggleButton.Click+=delegate{Program.ToggleFromTray(null,"settings");};
        statusCard.Controls.Add(touchpadToggleButton);
        // 最近操作卡片：状态卡下方，最多 8 条，高度随条数伸缩（页面可滚动）
        historyCard=Section(page,I18n.T("最近操作"));
        historyPanel=new Panel{Left=18,Top=44,Width=620,Height=32,BackColor=Color.Transparent,TabStop=false,AccessibleName=I18n.T("最近操作"),AccessibleRole=AccessibleRole.List};
        historyCard.Controls.Add(historyPanel);
        UpdateHistoryCard();
        Panel general=PlainSection(page,286);
        AddCaption(general,I18n.T("开机默认状态"),18,30);
        startupCombo=Choice(general,360,22,I18n.T("开机默认状态"),new string[]{I18n.T("保持原状态"),I18n.T("默认开启"),I18n.T("默认关闭")},Program.Config.StartupState=="enable"?1:Program.Config.StartupState=="disable"?2:0);
        startupCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.StartupState;int oldIndex=oldValue=="enable"?1:oldValue=="disable"?2:0;Program.Config.StartupState=startupCombo.SelectedIndex==1?"enable":startupCombo.SelectedIndex==2?"disable":"keep";SaveOrRollback(delegate{Program.Config.StartupState=oldValue;RollbackCombo(startupCombo,oldIndex);});};
        AddDivider(general,68);
        AddCaption(general,I18n.T("权限模式（仅触控板）"),18,84);
        permissionCombo=Choice(general,360,76,I18n.T("权限模式（仅触控板）"),new string[]{I18n.T("计划任务（免 UAC）"),I18n.T("每次操作都确认（UAC）")},Program.Config.PermissionMode=="uac"?1:0);
        permissionCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.PermissionMode;int oldIndex=oldValue=="uac"?1:0;Program.Config.PermissionMode=permissionCombo.SelectedIndex==1?"uac":"task";if(SaveOrRollback(delegate{Program.Config.PermissionMode=oldValue;RollbackCombo(permissionCombo,oldIndex);}))Program.OnPermissionModeChanged();};
        AddDivider(general,122);
        AddCaption(general,I18n.T("点击托盘图标切换"),18,138);
        clickCombo=Choice(general,360,130,I18n.T("点击托盘图标切换"),new string[]{I18n.T("鼠标中键"),I18n.T("鼠标左键")},Program.Config.ClickButton=="left"?1:0);
        clickCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.ClickButton;int oldIndex=oldValue=="left"?1:0;Program.Config.ClickButton=clickCombo.SelectedIndex==1?"left":"middle";if(SaveOrRollback(delegate{Program.Config.ClickButton=oldValue;RollbackCombo(clickCombo,oldIndex);}))Program.RefreshTrayClickButton();};
        AddDivider(general,176);
        autostartSwitch=(ToggleSwitch)RegisterSearchAnchor("autostart",AddSwitch(general,I18n.T("开机自启"),190,Program.IsAutostartEnabled(),delegate(bool v){if(!Program.SetAutostart(v)){bool wasLoading=loading;loading=true;autostartSwitch.Checked=!v;loading=wasLoading;MessageBox.Show(I18n.T("开机自启设置失败，未做更改。请检查注册表权限后重试。"),"DevicePilot",MessageBoxButtons.OK,MessageBoxIcon.Warning);}}));
        autoMouseSwitch=(ToggleSwitch)RegisterSearchAnchor("autoMouse",AddSwitch(general,I18n.T("外接鼠标时自动禁用触控板"),234,Program.Config.AutoDisableWithMouse,delegate(bool v){bool oldValue=Program.Config.AutoDisableWithMouse;Program.Config.AutoDisableWithMouse=v;if(SaveOrRollback(delegate{Program.Config.AutoDisableWithMouse=oldValue;RollbackSwitch(autoMouseSwitch,oldValue);}))Program.OnAutoMouseOptionChanged();}));

        // 电源场景卡片：插电/用电池各一行三选下拉（保持不变/自动开启/自动关闭）。
        // 无电池设备（台式机）时电池行下拉禁用+标签变灰+说明行，
        // 插电行照常可用；已保存的电池规则保留不清空，换到笔记本仍生效。
        Panel powerScene=Section(page,I18n.T("电源"));powerSceneCard=powerScene;
        string[] powerSceneItems=new string[]{I18n.T("保持不变"),I18n.T("自动开启"),I18n.T("自动关闭")};
        AddCaption(powerScene,I18n.T("插电时触控板"),18,50);
        powerPluggedCombo=Choice(powerScene,360,42,I18n.T("插电时触控板"),powerSceneItems,Program.Config.PowerPluggedTouchpad=="enable"?1:Program.Config.PowerPluggedTouchpad=="disable"?2:0);
        RegisterSearchAnchor("powerPlugged",powerPluggedCombo);
        powerPluggedCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.PowerPluggedTouchpad;int oldIndex=oldValue=="enable"?1:oldValue=="disable"?2:0;Program.Config.PowerPluggedTouchpad=powerPluggedCombo.SelectedIndex==1?"enable":powerPluggedCombo.SelectedIndex==2?"disable":"keep";if(SaveOrRollback(delegate{Program.Config.PowerPluggedTouchpad=oldValue;RollbackCombo(powerPluggedCombo,oldIndex);}))Program.OnPowerSceneOptionChanged(true);};
        AddDivider(powerScene,88);
        bool hasBattery=Program.HasSystemBattery();
        powerBatteryCaption=TextLabel(I18n.T("用电池时触控板"),9.5f,false);
        powerBatteryCaption.Location=new Point(18,104);
        if(!hasBattery)powerBatteryCaption.ForeColor=muted;
        powerScene.Controls.Add(powerBatteryCaption);
        powerBatteryCombo=Choice(powerScene,360,96,I18n.T("用电池时触控板"),powerSceneItems,Program.Config.PowerBatteryTouchpad=="enable"?1:Program.Config.PowerBatteryTouchpad=="disable"?2:0);
        RegisterSearchAnchor("powerBattery",powerBatteryCombo);
        powerBatteryCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.PowerBatteryTouchpad;int oldIndex=oldValue=="enable"?1:oldValue=="disable"?2:0;Program.Config.PowerBatteryTouchpad=powerBatteryCombo.SelectedIndex==1?"enable":powerBatteryCombo.SelectedIndex==2?"disable":"keep";if(SaveOrRollback(delegate{Program.Config.PowerBatteryTouchpad=oldValue;RollbackCombo(powerBatteryCombo,oldIndex);}))Program.OnPowerSceneOptionChanged(false);};
        powerBatteryNote=TextLabel(I18n.T("未检测到电池，此项不可用。"),8.5f,false);
        powerBatteryNote.ForeColor=muted;
        powerBatteryNote.Location=new Point(18,140);
        powerScene.Controls.Add(powerBatteryNote);
        SyncPowerBatteryRow(hasBattery);

        Panel appearance=Section(pageAppearance,I18n.T("显示"));
        AddCaption(appearance,I18n.T("明暗模式"),18,42);
        themeCombo=Choice(appearance,360,36,I18n.T("明暗模式"),new string[]{I18n.T("跟随系统"),I18n.T("浅色"),I18n.T("深色")},Program.Config.Theme=="light"?1:Program.Config.Theme=="dark"?2:0);
        RegisterSearchAnchor("theme",themeCombo);
        themeCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.Theme;int oldIndex=oldValue=="light"?1:oldValue=="dark"?2:0;Program.Config.Theme=themeCombo.SelectedIndex==1?"light":themeCombo.SelectedIndex==2?"dark":"system";if(SaveOrRollback(delegate{Program.Config.Theme=oldValue;RollbackCombo(themeCombo,oldIndex);}))ReopenSettings();};
        AddCaption(appearance,I18n.T("主题色"),18,86);
        // 下拉 144 + 按钮 124 是固定行宽：法/西的「自定义颜色/
        // 选择颜色」译文已缩短（Personnalisée/Choisir… 等），
        // 否则两处都会省略号截断。下拉最长项（法 Personnalisée）
        // 余量充足，挪 6px 给按钮，英/德 Choose color/Farbe wählen
        // 右侧边距从 4-6px 增到 10px 以上，换字体也不贴边
        accentModeCombo=Choice(appearance,360,80,I18n.T("主题色"),new string[]{I18n.T("跟随系统"),I18n.T("自定义颜色")},Program.Config.AccentMode=="custom"?1:0);accentModeCombo.Width=144;
        accentColorButton=ActionButton(I18n.T("选择颜色"),false);accentColorButton.SetBounds(514,80,124,34);
        accentColorButton.FlatAppearance.BorderSize=1;
        accentColorButton.TextAlign=ContentAlignment.MiddleLeft;
        // 色块+内边距收紧 2px，给英/德长文案右侧留出边距
        accentColorButton.Padding=new Padding(30,0,0,0);
        accentColorButton.Paint+=delegate(object sender,PaintEventArgs e){
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            Rectangle swatch=new Rectangle(11,(accentColorButton.Height-14)/2,14,14);
            using(GraphicsPath path=CardPanel.RoundedPath(swatch,4))
            using(SolidBrush fill=new SolidBrush(accent))
            using(Pen border=new Pen(accentCustomMode?Design.OnColor(accent):Design.Hairline(field,fg)))
            {e.Graphics.FillPath(fill,path);e.Graphics.DrawPath(border,path);}
        };
        appearance.Controls.Add(accentColorButton);
        RegisterSearchAnchor("accentMode",accentModeCombo);
        RegisterSearchAnchor("accentColor",accentColorButton);
        SyncAccentColorButton();
        accentModeCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.AccentMode;int oldIndex=oldValue=="custom"?1:0;Program.Config.AccentMode=accentModeCombo.SelectedIndex==1?"custom":"system";if(SaveOrRollback(delegate{Program.Config.AccentMode=oldValue;RollbackCombo(accentModeCombo,oldIndex);SyncAccentColorButton();}))ReopenSettings();};
        accentColorButton.Click+=delegate{using(ColorDialog cd=new ColorDialog()){try { cd.Color=ColorTranslator.FromHtml(Program.Config.AccentHex); } catch { cd.Color=accent; }if(cd.ShowDialog()==DialogResult.OK){string oldHex=Program.Config.AccentHex;string oldMode=Program.Config.AccentMode;int oldIndex=oldMode=="custom"?1:0;Program.Config.AccentHex=String.Format("#{0:X2}{1:X2}{2:X2}",cd.Color.R,cd.Color.G,cd.Color.B);Program.Config.AccentMode="custom";if(SaveOrRollback(delegate{Program.Config.AccentHex=oldHex;Program.Config.AccentMode=oldMode;RollbackCombo(accentModeCombo,oldIndex);SyncAccentColorButton();}))ReopenSettings();}}};
        AddCaption(appearance,I18n.T("界面语言"),18,130);
        languageCombo=Choice(appearance,360,124,I18n.T("界面语言"),new string[]{I18n.T("跟随系统"),"简体中文","繁體中文","English","日本語","한국어","Español","Français","Deutsch"},LanguageIndex(Program.Config.Language));
        RegisterSearchAnchor("language",languageCombo);
        languageCombo.SelectedIndexChanged+=delegate{if(loading)return;string oldValue=Program.Config.Language;int oldIndex=LanguageIndex(oldValue);Program.Config.Language=LanguageCode(languageCombo.SelectedIndex);if(SaveOrRollback(delegate{Program.Config.Language=oldValue;RollbackCombo(languageCombo,oldIndex);})) { Program.RefreshTrayLanguage(); ReopenSettings(); }};
        appearance.Height=170;
        Panel trayOptions=Section(pageTray,I18n.T("托盘图标"));
        trayIconSwitches["触控板"]=AddSwitch(trayOptions,I18n.T("触控板"),String.Format(I18n.T("托盘图标：{0}"),I18n.T("触控板")),44,Program.Config.ShowTrayIcon,delegate(bool v){OnTrayIconSwitch("触控板",v);});
        trayIconSwitches["鼠标"]=AddSwitch(trayOptions,I18n.T("鼠标"),String.Format(I18n.T("托盘图标：{0}"),I18n.T("鼠标")),88,Program.Config.ShowMouseTrayIcon,delegate(bool v){OnTrayIconSwitch("鼠标",v);});
        trayIconSwitches["麦克风"]=AddSwitch(trayOptions,I18n.T("麦克风"),String.Format(I18n.T("托盘图标：{0}"),I18n.T("麦克风")),132,Program.Config.ShowMicrophoneTrayIcon,delegate(bool v){OnTrayIconSwitch("麦克风",v);});
        trayIconSwitches["扬声器"]=AddSwitch(trayOptions,I18n.T("扬声器"),String.Format(I18n.T("托盘图标：{0}"),I18n.T("扬声器")),176,Program.Config.ShowSpeakerTrayIcon,delegate(bool v){OnTrayIconSwitch("扬声器",v);});
        trayIconSwitches["摄像头"]=AddSwitch(trayOptions,I18n.T("摄像头"),String.Format(I18n.T("托盘图标：{0}"),I18n.T("摄像头")),220,Program.Config.ShowCameraTrayIcon,delegate(bool v){OnTrayIconSwitch("摄像头",v);});
        AddDivider(trayOptions,264);
        AddCaption(trayOptions,I18n.T("快捷键"),18,280,false,true);
        globalHotkeyToggle=new ToggleSwitch{Left=592,Top=312,Checked=Program.Config.HotkeyEnabled,AccentColor=accent,OffColor=muted};trayOptions.Controls.Add(globalHotkeyToggle);
        Label globalHotkeyLabel=TextLabel(I18n.T("快捷键总开关"),9.5f,false);globalHotkeyLabel.Location=new Point(18,316);globalHotkeyLabel.Cursor=Cursors.Hand;trayOptions.Controls.Add(globalHotkeyLabel);
        globalHotkeyToggle.EnabledChanged+=delegate{globalHotkeyLabel.ForeColor=globalHotkeyToggle.Enabled?fg:muted;};
        globalHotkeyLabel.Click+=delegate{if(globalHotkeyToggle.Enabled)globalHotkeyToggle.Checked=!globalHotkeyToggle.Checked;};
        A11y.NameSwitch(globalHotkeyToggle,I18n.T("快捷键总开关"));
        globalHotkeyToggle.CheckedChanged+=delegate{if(loading)return;bool oldValue=Program.Config.HotkeyEnabled;Program.Config.HotkeyEnabled=globalHotkeyToggle.Checked;if(!SaveOrRollback(delegate{Program.Config.HotkeyEnabled=oldValue;RollbackSwitch(globalHotkeyToggle,oldValue);}))return;Program.RefreshDeviceHotkeys();if(globalHotkeyToggle.Checked&&Program.HasTrayHotkeyWindow&&Program.EnabledGlobalHotkeyCount()>Program.RegisteredHotkeyCount)MessageBox.Show(I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),"DevicePilot",MessageBoxButtons.OK,MessageBoxIcon.Warning);};
        
        AddDivider(trayOptions,360);
        AddCaption(trayOptions,I18n.T("为设备单独设置快捷键"),18,376,false,true);
        shortcutDeviceCombo=new DarkCombo{Left=18,Top=408,Width=316,Font=Font,ForeColor=fg,FieldColor=field,MenuColor=card,HoverColor=ActiveNavColor(),AccentColor=accent,AccessibleLabel=I18n.T("选择设备")};trayOptions.Controls.Add(shortcutDeviceCombo);
        shortcutDeviceCombo.SelectedIndexChanged+=delegate{if(loading)return;if(capturingDeviceHotkey){capturingDeviceHotkey=false;captureDeviceId=null;Program.EndDeviceHotkeyCapture();ClearCaptureFeedback();}UpdateDeviceHotkeyControls();};
        deviceHotkeyButton=ActionButton(I18n.T("设置快捷键"),false);deviceHotkeyButton.SetBounds(346,408,196,34);trayOptions.Controls.Add(deviceHotkeyButton);
        deviceHotkeyClearButton=ActionButton(I18n.T("清空"),false);deviceHotkeyClearButton.SetBounds(552,408,86,34);trayOptions.Controls.Add(deviceHotkeyClearButton);
        deviceHotkeyHint=new Label{Left=18,Top=444,Width=620,Height=24,AutoEllipsis=true,Font=Design.UiFont(8.5f,false),ForeColor=muted,BackColor=Color.Transparent,UseMnemonic=false,Text=""};trayOptions.Controls.Add(deviceHotkeyHint);
        deviceHotkeyEnabled=new ToggleSwitch{Left=592,Top=488,AccentColor=accent,OffColor=muted};trayOptions.Controls.Add(deviceHotkeyEnabled);
        deviceHotkeyEnabledLabel=TextLabel(I18n.T("启用此设备快捷键"),9.5f,false);deviceHotkeyEnabledLabel.Location=new Point(18,492);deviceHotkeyEnabledLabel.Cursor=Cursors.Hand;trayOptions.Controls.Add(deviceHotkeyEnabledLabel);
        deviceHotkeyEnabled.EnabledChanged+=delegate{deviceHotkeyEnabledLabel.ForeColor=deviceHotkeyEnabled.Enabled?fg:muted;};
        deviceHotkeyEnabledLabel.Click+=delegate{if(deviceHotkeyEnabled.Enabled)deviceHotkeyEnabled.Checked=!deviceHotkeyEnabled.Checked;};
        deviceHotkeyGlobal=new ToggleSwitch{Left=592,Top=528,AccentColor=accent,OffColor=muted,Checked=true};trayOptions.Controls.Add(deviceHotkeyGlobal);
        deviceHotkeyGlobalLabel=TextLabel(I18n.T("全局生效"),9.5f,false);deviceHotkeyGlobalLabel.Location=new Point(18,532);deviceHotkeyGlobalLabel.Cursor=Cursors.Hand;trayOptions.Controls.Add(deviceHotkeyGlobalLabel);
        deviceHotkeyGlobal.EnabledChanged+=delegate{deviceHotkeyGlobalLabel.ForeColor=deviceHotkeyGlobal.Enabled?fg:muted;};
        deviceHotkeyGlobalLabel.Click+=delegate{if(deviceHotkeyGlobal.Enabled)deviceHotkeyGlobal.Checked=!deviceHotkeyGlobal.Checked;};
        A11y.NameSwitch(deviceHotkeyEnabled,I18n.T("启用此设备快捷键"));
        A11y.NameSwitch(deviceHotkeyGlobal,I18n.T("全局生效"));
        deviceHotkeyEnabled.CheckedChanged+=delegate{if(loading)return;UpdateSelectedDeviceHotkeyOption(true,deviceHotkeyEnabled.Checked);};
        deviceHotkeyGlobal.CheckedChanged+=delegate{if(loading)return;if(capturingDeviceHotkey){EvaluatePendingHotkey();return;}UpdateSelectedDeviceHotkeyOption(false,deviceHotkeyGlobal.Checked);};
        deviceHotkeyButton.PreviewKeyDown+=delegate(object sender,PreviewKeyDownEventArgs e){e.IsInputKey=true;};
        deviceHotkeyButton.Click+=delegate{if(capturingDeviceHotkey){if(pendingHotkeyAvailable)ConfirmCapturedHotkey();else deviceHotkeyButton.Focus();return;}DeviceCandidate d=SelectedShortcutDevice();if(d==null||d.Protected){MessageBox.Show(I18n.T("请先选择可以开关的设备。"),"DevicePilot");return;}capturingDeviceHotkey=true;captureDeviceId=d.Id;pendingHotkeyModifiers=0;pendingHotkeyKey=0;pendingHotkeyAvailable=false;Program.BeginDeviceHotkeyCapture();deviceHotkeyEnabled.Enabled=false;deviceHotkeyGlobal.Enabled=true;deviceHotkeyClearButton.Enabled=false;globalHotkeyToggle.Enabled=false;deviceHotkeyButton.Text=I18n.T("按下组合键（Esc 取消）");SetCaptureHint(I18n.T("等待主键…（Esc 取消）"),0);deviceHotkeyButton.Focus();};
        deviceHotkeyClearButton.Click+=delegate{DeviceCandidate d=SelectedShortcutDevice();if(d==null)return;string oldBinding;bool hadBinding=Program.Config.TryGetDeviceHotkey(d.Id,out oldBinding);if(hadBinding&&Program.Config.RemoveDeviceHotkey(d.Id)){if(SaveOrRollback(delegate{Program.Config.SetDeviceHotkey(d.Id,oldBinding);}))Program.RefreshDeviceHotkeys();}UpdateDeviceHotkeyControls();};
        AddDivider(trayOptions,568);
        AddCaption(trayOptions,I18n.T("已设置的快捷键"),18,584,false,true);
        hotkeyOverviewPanel=new Panel{Left=18,Top=616,Width=620,Height=24,BackColor=Color.Transparent,Font=Design.UiFont(9f,false)};
        trayOptions.Controls.Add(hotkeyOverviewPanel);
        trayOptions.Height=656;
        if(Program.StandaloneSettings)
        {
            // 独立设置进程没有托盘：类别图标开关禁用并说明需托盘，
            // 配置值保留不动，托盘启动后按配置创建图标
            foreach(string category in new string[]{"鼠标","麦克风","扬声器","摄像头"})
            {
                ToggleSwitch categorySwitch=trayIconSwitches[category];
                categorySwitch.Enabled=false;
                categorySwitch.AccessibleDescription=
                    I18n.T("需先启动托盘程序，才能调整类别图标。");
            }
            Label trayNote=TextLabel(
                I18n.T("需先启动托盘程序，才能调整类别图标。"),8.5f,false);
            trayNote.ForeColor=muted;
            trayNote.Location=new Point(18,248);
            trayOptions.Controls.Add(trayNote);
        }

        Panel aboutInfo=PlainSection(pageAbout,116);
        // 三行按实测高度堆叠：写死 Top 在真机（雅黑行高/DPI
        // 放大）会互相遮挡（截图：大名压版本行、版本压描述）
        Label aboutName=TextLabel("DevicePilot",15,true);aboutName.Location=new Point(18,12);aboutInfo.Controls.Add(aboutName);
        Label aboutVersion=AddCaption(aboutInfo,String.Format(I18n.T("版本 {0}"),Program.CurrentVersion),18,12+aboutName.Height+2,true);
        Label aboutDesc=AddCaption(aboutInfo,I18n.T("设备开关与快捷键管理"),18,aboutVersion.Top+aboutVersion.Height+2,true);
        aboutInfo.Height=aboutDesc.Top+aboutDesc.Height+14;

        Panel aboutTools=Section(pageAbout,I18n.T("支持与维护"));
        FlowLayoutPanel actions=new FlowLayoutPanel { Left=18,Top=46,Width=620,Height=96,BackColor=Color.Transparent,Margin=new Padding(0) };aboutTools.Controls.Add(actions);aboutTools.Height=158;
        Button mgr=ActionButton(I18n.T("设备管理器"),false);mgr.Size=new Size(198,38);mgr.Margin=new Padding(0,0,12,12);mgr.Click+=delegate{try{using(Process.Start("devmgmt.msc")){}}catch(Exception ex){Program.LogError("打开设备管理器失败："+ex.Message);MessageBox.Show(String.Format(I18n.T("出错：{0}。建议：查看日志后重试。"),ex.Message),"DevicePilot",MessageBoxButtons.OK,MessageBoxIcon.Warning);}};actions.Controls.Add(mgr);RegisterSearchAnchor("aboutManager",mgr);
        Button log=ActionButton(I18n.T("查看日志"),false);log.Size=new Size(198,38);log.Margin=new Padding(0,0,12,12);log.Click+=delegate{LogViewerForm.ShowSingleton();};actions.Controls.Add(log);RegisterSearchAnchor("aboutLog",log);
        Button update=ActionButton(I18n.T("检查更新"),true);updateButton=update;update.Size=new Size(200,38);update.Margin=new Padding(0,0,0,12);update.Click+=delegate{CheckForUpdates(update);};actions.Controls.Add(update);RegisterSearchAnchor("aboutUpdate",update);
        Button exportBtn=ActionButton(I18n.T("导出配置"),false);exportBtn.Size=new Size(198,38);exportBtn.Margin=new Padding(0,0,12,0);exportBtn.Click+=delegate{ExportConfig();};actions.Controls.Add(exportBtn);RegisterSearchAnchor("aboutExport",exportBtn);
        Button importBtn=ActionButton(I18n.T("导入配置"),false);importBtn.Size=new Size(198,38);importBtn.Margin=new Padding(0,0,12,0);importBtn.Click+=delegate{ImportConfig();};actions.Controls.Add(importBtn);RegisterSearchAnchor("aboutImport",importBtn);
        Button homeBtn=ActionButton(I18n.T("打开项目主页"),false);homeBtn.Size=new Size(200,38);homeBtn.Margin=new Padding(0);homeBtn.Click+=delegate{try{using(Process.Start("https://github.com/coconutbobo/DevicePilot")){}}catch{}};actions.Controls.Add(homeBtn);RegisterSearchAnchor("aboutHome",homeBtn);
        BuildSearchIndex();
        navButtons=new Button[]{navGeneral,navDevices,navAppearance,navTray,navAbout};
        ApplyRestoreState();
        RefreshState();
        LayoutDevicePage();LoadDeviceCategoryAsync(false);
        FlowLayoutPanel[] pages=new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout};
        int restore=restorePageIndex>=0&&restorePageIndex<pages.Length?restorePageIndex:0;
        ShowPage(pages[restore],title,navButtons[restore],sidebar);
        if(restorePageIndex>=0)
        {
            // 用后清零：下次正常打开设置不残留重建时的页码/位置
            restorePageIndex=-1; restoreLocation=Point.Empty;
        }
        navGeneral.Click+=delegate{ShowPage(pageGeneral,title,navGeneral,sidebar);};
        navDevices.Click+=delegate{ShowPage(pageDevices,title,navDevices,sidebar);LayoutDevicePage();};
        navAppearance.Click+=delegate{ShowPage(pageAppearance,title,navAppearance,sidebar);};
        navTray.Click+=delegate{ShowPage(pageTray,title,navTray,sidebar);};
        navAbout.Click+=delegate{ShowPage(pageAbout,title,navAbout,sidebar);};
        // 设备页同样参与：缩放时它的左右 padding 也要随窗口更新，
        // 否则停在设备页缩到最小窗时旧 padding 会把面板顶出横滚条
        foreach(FlowLayoutPanel centered in new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout})
        {
            FlowLayoutPanel pg=centered;
            pg.Resize+=delegate{CenterPage(pg);};
            CenterPage(pg);
        }
        // Tab 顺序全窗审查：侧边栏搜索→导航，随后当前页面控件
        // 自上而下（隐藏页不可见自动跳过）；装饰控件不可聚焦。
        // 各页分别赋序，切页后顺序仍成立
        A11y.ApplyTabOrder(sidebar);
        foreach(FlowLayoutPanel pg in new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout})
        {
            pg.TabStop=false;
            A11y.ApplyTabOrder(pg);
        }
        searchResults.TabStop=false;
        // 初始焦点落在当前页导航按钮（鼠标模式不画环，Tab 即进页面）
        ActiveControl=navButtons[restore];
    }
    // 内容列（656 宽卡片）在宽窗口中居中，标题左边缘与卡片对齐。
    // 按页面外宽计算并始终预留纵向滚动条宽度：纵滚条出现时占掉的
    // 宽度已提前扣除，左右 padding+卡片宽永远不超过可见宽，
    // 固定窗口 1100×900 不会冒出横向滚动条；
    // 窗口窄到放不下 28 边距时边距随之收缩，优先保证卡片完整可见
    // ---------- 全局搜索（macOS 系统设置式） ----------
    // 静态索引表：设置项 i18n 键 + 页面索引 + 锚点名 + 中文别名。
    // 匹配同时看当前界面语言文案与简体中文源串（外语界面也能用中文搜），
    // 别名补口语说法（如「自启动」「深色模式」）；定位靠锚点登记的控件
    // 引用，行高亮范围按 Wide（整行）/窄（控件本身）+ 上下扩展计算。
    private class SearchEntry
    {
        public string Key;        // 设置项 i18n 键（简体中文源串）
        public int Page;          // 页面索引 0常规 1设备 2外观 3托盘 4关于
        public string Anchor;     // 锚点名，BuildSearchIndex 时解析为控件
        public string Extra;      // 中文别名（空格分隔，只参与匹配不显示）
        public string PrefixKey;  // 显示名前缀键（如托盘图标 · 触控板）
        public bool Wide;         // 高亮整行（标签+控件）还是只框控件
        public int PadTop;        // 高亮向上扩展（把分组标题包进来）
        public int PadBottom;     // 高亮向下扩展（把提示行包进来）
        public string Mode;       // 设备页视图要求：radar/table/null
        public Control Target;    // 运行时解析的定位控件（静态表里为空）
        public int Order;         // 索引表顺序（同分时保持页面自上而下）
        public SearchEntry(string key, int page, string anchor, string extra, bool wide)
        {
            Key = key; Page = page; Anchor = anchor; Extra = extra; Wide = wide;
        }
        public SearchEntry Clone() { return (SearchEntry)MemberwiseClone(); }
        public string DisplayName
        {
            get
            {
                return String.IsNullOrEmpty(PrefixKey)
                    ? I18n.T(Key) : I18n.T(PrefixKey) + " · " + I18n.T(Key);
            }
        }
    }
    private static readonly string[] SearchPageKeys =
        new string[] { "常规", "设备", "外观与语言", "托盘与快捷键", "关于" };
    private static readonly SearchEntry[] SearchIndex = new SearchEntry[]
    {
        // 常规
        new SearchEntry("切换触控板", 0, "touchpadToggle", "开启触控板 关闭触控板 触控板开关", true) { PadTop = 12, PadBottom = 8 },
        new SearchEntry("最近操作", 0, "history", "操作记录 历史记录", true),
        new SearchEntry("开机默认状态", 0, "startupState", "开机默认 启动默认 默认开启 默认关闭", true),
        new SearchEntry("权限模式（仅触控板）", 0, "permission", "权限 UAC 计划任务 管理员", true),
        new SearchEntry("点击托盘图标切换", 0, "clickButton", "中键 左键 点击切换 托盘点击", true),
        new SearchEntry("开机自启", 0, "autostart", "自启动 开机启动 启动项", true),
        new SearchEntry("外接鼠标时自动禁用触控板", 0, "autoMouse", "外接鼠标 自动禁用 鼠标", true),
        new SearchEntry("插电时触控板", 0, "powerPlugged", "电源场景 插电 充电 电源 自动开启 自动关闭", true),
        new SearchEntry("用电池时触控板", 0, "powerBattery", "电源场景 电池 拔电 断电 自动开启 自动关闭", true),
        // 设备
        new SearchEntry("搜索设备…", 1, "deviceSearch", "搜索设备 查找设备 筛选设备", false),
        new SearchEntry("全部设备", 1, "category", "设备分类 类别 分类筛选", false),
        new SearchEntry("刷新设备", 1, "deviceScan", "重新扫描 扫描设备 刷新", false),
        new SearchEntry("雷达", 1, "radarMode", "视图切换 显示方式 雷达图", false) { Mode = "radar" },
        new SearchEntry("列表", 1, "tableMode", "视图切换 显示方式 表格 清单", false) { Mode = "table" },
        new SearchEntry("启用设备", 1, "enableDevice", "启用 开启设备", false) { Mode = "table" },
        new SearchEntry("禁用设备", 1, "disableDevice", "禁用 关闭设备 停用", false) { Mode = "table" },
        new SearchEntry("设为目标触控板", 1, "targetDevice", "目标触控板 指定触控板 手动选择", false) { Mode = "table" },
        // 外观与语言
        new SearchEntry("明暗模式", 2, "theme", "深色模式 浅色模式 暗色模式 外观模式 主题", true),
        new SearchEntry("主题色", 2, "accentMode", "强调色 自定义颜色 颜色 外观", true),
        new SearchEntry("选择颜色", 2, "accentColor", "自定义颜色 主题色 颜色 外观", false),
        new SearchEntry("界面语言", 2, "language", "语言 中文 英文 日文 外观", true),
        // 托盘与快捷键
        new SearchEntry("触控板", 3, "trayTouchpad", "托盘图标 显示图标", true) { PrefixKey = "托盘图标" },
        new SearchEntry("鼠标", 3, "trayMouse", "托盘图标 显示图标", true) { PrefixKey = "托盘图标" },
        new SearchEntry("麦克风", 3, "trayMicrophone", "托盘图标 显示图标", true) { PrefixKey = "托盘图标" },
        new SearchEntry("扬声器", 3, "traySpeaker", "托盘图标 显示图标", true) { PrefixKey = "托盘图标" },
        new SearchEntry("摄像头", 3, "trayCamera", "托盘图标 显示图标", true) { PrefixKey = "托盘图标" },
        new SearchEntry("快捷键总开关", 3, "globalHotkey", "全局快捷键 热键总开关", true),
        new SearchEntry("为设备单独设置快捷键", 3, "shortcutDevice", "设备快捷键 单独快捷键 绑定快捷键", true) { PadTop = 36, PadBottom = 26 },
        new SearchEntry("设置快捷键", 3, "deviceHotkeyButton", "录制快捷键 修改快捷键 组合键", false),
        new SearchEntry("清空", 3, "deviceHotkeyClear", "清空快捷键 删除绑定 清除绑定 解绑", false) { PrefixKey = "快捷键" },
        new SearchEntry("启用此设备快捷键", 3, "deviceHotkeyEnabled", "启用快捷键", true),
        new SearchEntry("全局生效", 3, "deviceHotkeyGlobal", "全局快捷键 仅设置页", true),
        new SearchEntry("已设置的快捷键", 3, "hotkeyOverview", "快捷键一览 已绑定 查看快捷键", true) { PadTop = 36, PadBottom = 8 },
        // 关于
        new SearchEntry("设备管理器", 4, "aboutManager", "打开设备管理器", false),
        new SearchEntry("查看日志", 4, "aboutLog", "日志 运行日志", false),
        new SearchEntry("检查更新", 4, "aboutUpdate", "更新 新版本 升级", false),
        new SearchEntry("导出配置", 4, "aboutExport", "导出 备份配置 保存配置", false),
        new SearchEntry("导入配置", 4, "aboutImport", "导入 恢复配置 还原配置", false),
        new SearchEntry("打开项目主页", 4, "aboutHome", "项目主页 GitHub 主页 仓库", false),
    };

    // 登记锚点控件并原样返回，方便在构造处内联包裹
    private Control RegisterSearchAnchor(string name, Control control)
    {
        if (control != null) searchAnchors[name] = control;
        return control;
    }

    // 字段控件统一登记 + 静态表克隆解析（静态表不持有控件引用，
    // 主题/语言重建窗体时旧控件随旧窗体释放，不会串到新窗体）
    private void BuildSearchIndex()
    {
        RegisterSearchAnchor("touchpadToggle", touchpadToggleButton);
        RegisterSearchAnchor("history", historyCard);
        RegisterSearchAnchor("startupState", startupCombo);
        RegisterSearchAnchor("permission", permissionCombo);
        RegisterSearchAnchor("clickButton", clickCombo);
        RegisterSearchAnchor("deviceSearch", deviceSearchHost);
        RegisterSearchAnchor("category", categoryCombo);
        RegisterSearchAnchor("deviceScan", deviceScanButton);
        RegisterSearchAnchor("radarMode", radarModeButton);
        RegisterSearchAnchor("tableMode", tableModeButton);
        RegisterSearchAnchor("enableDevice", enableDeviceButton);
        RegisterSearchAnchor("disableDevice", disableDeviceButton);
        RegisterSearchAnchor("targetDevice", targetDeviceButton);
        RegisterSearchAnchor("trayTouchpad", trayIconSwitches["触控板"]);
        RegisterSearchAnchor("trayMouse", trayIconSwitches["鼠标"]);
        RegisterSearchAnchor("trayMicrophone", trayIconSwitches["麦克风"]);
        RegisterSearchAnchor("traySpeaker", trayIconSwitches["扬声器"]);
        RegisterSearchAnchor("trayCamera", trayIconSwitches["摄像头"]);
        RegisterSearchAnchor("globalHotkey", globalHotkeyToggle);
        RegisterSearchAnchor("shortcutDevice", shortcutDeviceCombo);
        RegisterSearchAnchor("deviceHotkeyButton", deviceHotkeyButton);
        RegisterSearchAnchor("deviceHotkeyClear", deviceHotkeyClearButton);
        RegisterSearchAnchor("deviceHotkeyEnabled", deviceHotkeyEnabled);
        RegisterSearchAnchor("deviceHotkeyGlobal", deviceHotkeyGlobal);
        RegisterSearchAnchor("hotkeyOverview", hotkeyOverviewPanel);
        searchEntries = new List<SearchEntry>();
        for (int i = 0; i < SearchIndex.Length; i++)
        {
            SearchEntry entry = SearchIndex[i].Clone();
            entry.Order = i;
            Control target;
            if (searchAnchors.TryGetValue(entry.Anchor, out target))
                entry.Target = target;
            else
                Program.LogWarn("全局搜索索引锚点缺失：" + entry.Anchor);
            searchEntries.Add(entry);
        }
    }

    // 搜索框焦点描边：hairline 与主题色之间微交互档过渡
    private void AnimateSearchBorder(bool focused)
    {
        if (globalSearchHost == null || globalSearchHost.IsDisposed) return;
        Color hairline = Design.Hairline(field, fg);
        bool keyboard = A11y.KeyboardMode
            && Control.MouseButtons == MouseButtons.None;
        Color target = !focused ? hairline
            : A11y.HighContrast ? SystemColors.Highlight
            : Anim.Blend(hairline, accent, keyboard ? 0.85 : 0.35);
        Color from = globalSearchHost.BorderColor;
        Anim.Stop(ref searchBorderTimer);
        searchBorderTimer = Anim.Run(Anim.DurationMicro, delegate(double t)
        {
            if (!globalSearchHost.IsDisposed)
            {
                globalSearchHost.BorderColor =
                    Anim.Blend(from, target, Anim.EaseOut(t));
                globalSearchHost.Invalidate();
            }
        }, delegate { searchBorderTimer = null; });
    }

    private void HideSearchResults()
    {
        if (searchResults != null && !searchResults.IsDisposed)
            searchResults.Visible = false;
    }

    // 输入实时过滤：多关键词（空格分隔）须全部命中；排序按
    // 名称前缀 > 名称包含 > 中文源串 > 别名/前缀 > 整页名，同分保持表序
    private void UpdateSearchResults()
    {
        if (globalSearchBox == null || searchResults == null
            || searchEntries == null) return;
        string query = globalSearchBox.Text.Trim();
        if (query.Length == 0) { HideSearchResults(); return; }
        string[] tokens = query.Split(new char[] { ' ', '\t' },
            StringSplitOptions.RemoveEmptyEntries);
        List<KeyValuePair<int, SearchEntry>> scored =
            new List<KeyValuePair<int, SearchEntry>>();
        foreach (SearchEntry entry in searchEntries)
        {
            int score = SearchScore(entry, query, tokens);
            if (score >= 0)
                scored.Add(new KeyValuePair<int, SearchEntry>(score, entry));
        }
        scored.Sort(delegate(KeyValuePair<int, SearchEntry> a,
                             KeyValuePair<int, SearchEntry> b)
        {
            int byScore = a.Key.CompareTo(b.Key);
            return byScore != 0 ? byScore
                : a.Value.Order.CompareTo(b.Value.Order);
        });
        List<SearchEntry> matches = new List<SearchEntry>();
        foreach (KeyValuePair<int, SearchEntry> pair in scored)
            matches.Add(pair.Value);
        searchResults.Items = matches;
        searchResults.EmptyText = I18n.T("没有匹配的设置，换个关键词试试");
        LayoutSearchResults();
        searchResults.Visible = true;
        searchResults.BringToFront();
        searchResults.SelectedIndex = matches.Count > 0 ? 0 : -1;
    }

    // 单项匹配评分，-1 为不匹配；名称同时看当前语言与中文源串。
    // 页面名只在关键词等于完整页面名时整页命中，避免搜「快捷键」
    // 把托盘图标开关等同页无关项一并带出来
    private int SearchScore(SearchEntry entry, string query, string[] tokens)
    {
        string name = entry.DisplayName;
        string zhName = String.IsNullOrEmpty(entry.PrefixKey)
            ? entry.Key : entry.PrefixKey + entry.Key;
        string page = I18n.T(SearchPageKeys[entry.Page]);
        string zhPage = SearchPageKeys[entry.Page];
        string extra = entry.Extra ?? "";
        foreach (string token in tokens)
        {
            if (name.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0
                && zhName.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0
                && extra.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0
                && !String.Equals(token, page, StringComparison.OrdinalIgnoreCase)
                && !String.Equals(token, zhPage, StringComparison.OrdinalIgnoreCase))
                return -1;
        }
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)
            || zhName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            return 1;
        if (zhName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            return 2;
        if (extra.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            return 3;
        return 4;
    }

    // 下拉尺寸：宽 340 探出侧边栏（最长条目名如法文 299px 也放得下，
    // 不靠省略号截断），行数随窗口高 3..8 行，超出部分在下拉内滚动；
    // 底边恒在客户区底边上方约 10px，最小窗 940×640 也不溢出
    private void LayoutSearchResults()
    {
        if (searchResults == null) return;
        int visibleRows = Math.Max(3, Math.Min(8,
            (ClientSize.Height - 140) / SearchResultsPanel.RowHeight));
        searchResults.VisibleRows = visibleRows;
        int rows = Math.Max(1, Math.Min(searchResults.Items.Count, visibleRows));
        searchResults.SetBounds(12, 118, 340,
            12 + rows * SearchResultsPanel.RowHeight);
    }

    private void OnGlobalSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
        {
            e.Handled = true; e.SuppressKeyPress = true;
            MoveSearchSelection(e.KeyCode == Keys.Down ? 1 : -1);
        }
        else if ((e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp
                || e.KeyCode == Keys.Home || e.KeyCode == Keys.End)
            && searchResults != null && searchResults.Visible
            && searchResults.Items.Count > 0)
        {
            // 翻页/首尾只在下拉开着时接管；关着时 Home/End 仍是
            // 文本框光标键，不抢
            e.Handled = true; e.SuppressKeyPress = true;
            int count = searchResults.Items.Count;
            int index = searchResults.SelectedIndex;
            if (e.KeyCode == Keys.Home) index = 0;
            else if (e.KeyCode == Keys.End) index = count - 1;
            else index = Math.Max(0, Math.Min(count - 1,
                (index < 0 ? 0 : index)
                + (e.KeyCode == Keys.PageDown ? 1 : -1)
                    * searchResults.VisibleRows));
            searchResults.SelectedIndex = index;
            globalSearchBox.AccessibleDescription =
                searchResults.Items[index].DisplayName;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true; e.SuppressKeyPress = true;
            if (searchResults != null && searchResults.Visible
                && searchResults.Items.Count > 0)
            {
                int index = searchResults.SelectedIndex;
                if (index < 0) index = 0;
                ActivateSearchEntry(searchResults.Items[index]);
            }
        }
        else if (e.KeyCode == Keys.Escape)
        {
            // Esc 清空并收起结果，焦点留在搜索框
            e.Handled = true; e.SuppressKeyPress = true;
            globalSearchBox.Text = "";
            HideSearchResults();
        }
    }

    // 上下键循环移动选中（下拉未开时先按当前关键词打开）
    private void MoveSearchSelection(int delta)
    {
        A11y.NoteKeyboard();
        if (searchResults == null) return;
        if (!searchResults.Visible) { UpdateSearchResults(); return; }
        int count = searchResults.Items.Count;
        if (count == 0) return;
        int index = searchResults.SelectedIndex;
        index = index < 0 ? (delta > 0 ? 0 : count - 1)
                          : (index + delta + count) % count;
        searchResults.SelectedIndex = index;
        if (index >= 0 && index < searchResults.Items.Count)
            globalSearchBox.AccessibleDescription =
                searchResults.Items[index].DisplayName;
    }

    // 跳转：切页（复用现有切页动画与导航选中态）→ 滚动到设置项 → 高亮该行。
    // 同页跳转不重放切页动画；异页等动画落定再滚动，避免 padding 位移顶偏。
    private void ActivateSearchEntry(SearchEntry entry)
    {
        HideSearchResults();
        if (entry == null || entry.Target == null || entry.Target.IsDisposed)
            return;
        // 设备页视图相关项先切到对应视图，保证目标控件可见
        if (entry.Mode == "radar" && !radarMode)
        {
            radarMode = true; LayoutDevicePage();
        }
        else if (entry.Mode == "table" && radarMode)
        {
            radarMode = false; LayoutDevicePage();
            if (deviceList != null) deviceList.AnimateContentIn();
        }
        FlowLayoutPanel[] pages = new FlowLayoutPanel[]
            { pageGeneral, pageDevices, pageAppearance, pageTray, pageAbout };
        FlowLayoutPanel targetPage = pages[entry.Page];
        bool pageChanged = currentPage != targetPage;
        if (pageChanged)
            ShowPage(targetPage, pageTitleLabel,
                     navButtons[entry.Page], settingsSidebar);
        Anim.Stop(ref jumpTimer);
        if (pageChanged && !Anim.ReducedMotion)
        {
            jumpTimer = new System.Windows.Forms.Timer();
            jumpTimer.Interval = Anim.DurationPage + 20;
            jumpTimer.Tick += delegate
            {
                Anim.Stop(ref jumpTimer);
                ScrollToSearchEntry(entry, targetPage);
            };
            jumpTimer.Start();
        }
        else ScrollToSearchEntry(entry, targetPage);
        // 焦点回搜索框并全选关键词，方便接着改搜；回焦不重开下拉
        if (globalSearchBox != null && !globalSearchBox.IsDisposed)
        {
            suppressSearchShow = true;
            try
            {
                globalSearchBox.Focus();
                globalSearchBox.SelectAll();
            }
            finally { suppressSearchShow = false; }
        }
    }

    // 把目标行滚到视口上方约 72px 处（留上下文），再高亮
    private void ScrollToSearchEntry(SearchEntry entry, FlowLayoutPanel targetPage)
    {
        if (entry.Target == null || entry.Target.IsDisposed
            || targetPage == null || targetPage.IsDisposed) return;
        // 向上找到页面直属的卡片，行范围换算到卡片坐标
        Control host = entry.Target;
        while (host.Parent != null && host.Parent != targetPage)
            host = host.Parent;
        if (host.Parent != targetPage) return;
        for (Control c = entry.Target.Parent; c != null; c = c.Parent)
        {
            c.PerformLayout();
            if (c == targetPage) break;
        }
        Rectangle rect = SearchRowRect(entry, host);
        int contentTop = host.Top + targetPage.VerticalScroll.Value + rect.Top;
        int maxScroll = Math.Max(0, targetPage.VerticalScroll.Maximum
            - targetPage.VerticalScroll.LargeChange + 1);
        int desired = Math.Max(0, Math.Min(maxScroll, contentTop - 72));
        targetPage.AutoScrollPosition = new Point(0, desired);
        HighlightSearchRow(host, rect);
    }

    // 高亮行范围（卡片坐标）：Wide 整行内缩 10，窄项只框控件外扩 4，
    // 再按 PadTop/PadBottom 把分组标题/提示行包进来，最后钳进卡片内
    private Rectangle SearchRowRect(SearchEntry entry, Control host)
    {
        Control target = entry.Target;
        if (target == host)
            return new Rectangle(2, 2, host.Width - 4, host.Height - 4);
        int x = target.Left, y = target.Top;
        Control parent = target.Parent;
        while (parent != null && parent != host)
        {
            x += parent.Left; y += parent.Top;
            parent = parent.Parent;
        }
        Rectangle rect;
        if (entry.Wide)
            rect = new Rectangle(10, y - entry.PadTop - 4, host.Width - 20,
                target.Height + entry.PadTop + entry.PadBottom + 8);
        else
        {
            rect = new Rectangle(x, y, target.Width, target.Height);
            rect.Inflate(4, 4);
        }
        int left = Math.Max(2, rect.Left);
        int top = Math.Max(2, rect.Top);
        int right = Math.Min(host.Width - 2, rect.Right);
        int bottom = Math.Min(host.Height - 2, rect.Bottom);
        return new Rectangle(left, top,
            Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    // 高亮画在卡片 Paint 层（子控件之下、卡片底色之上）：底色淡入淡出
    // 约 1.2 秒且不遮挡控件；减少动画时静态描边 2 秒
    private void HighlightSearchRow(Control host, Rectangle rect)
    {
        ClearSearchHighlight();
        highlightHost = host;
        highlightRect = rect;
        highlightStrength = 1.0;
        highlightOutline = Anim.ReducedMotion || A11y.HighContrast;
        highlightPaintHandler = delegate(object sender, PaintEventArgs e)
        {
            PaintSearchHighlight(e.Graphics);
        };
        host.Paint += highlightPaintHandler;
        host.Invalidate(rect);
        if (highlightOutline)
        {
            highlightTimer = new System.Windows.Forms.Timer();
            highlightTimer.Interval = 2000;
            highlightTimer.Tick += delegate { ClearSearchHighlight(); };
            highlightTimer.Start();
        }
        else
        {
            highlightTimer = Anim.Run(Anim.DurationSearchHighlight,
                delegate(double t)
                {
                    // 淡入（前 18%）→ 保持 → 淡出（后 45%）包络
                    highlightStrength = t < 0.18
                        ? Anim.EaseOut(t / 0.18)
                        : t > 0.55 ? 1.0 - Anim.EaseOut((t - 0.55) / 0.45)
                        : 1.0;
                    if (highlightHost != null && !highlightHost.IsDisposed)
                        highlightHost.Invalidate(highlightRect);
                },
                delegate { highlightTimer = null; ClearSearchHighlight(); });
        }
    }

    private void PaintSearchHighlight(Graphics graphics)
    {
        if (highlightHost == null || highlightStrength <= 0.01) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = highlightRect.Height > 60
            ? Design.RadiusCard : Design.RadiusSmall;
        using (GraphicsPath path = CardPanel.RoundedPath(highlightRect, radius))
        {
            if (!highlightOutline)
                using (SolidBrush fill = new SolidBrush(Anim.Blend(
                    card, accent, 0.20 * highlightStrength)))
                    graphics.FillPath(fill, path);
            using (Pen border = new Pen(A11y.HighContrast
                ? SystemColors.Highlight : Color.FromArgb(
                (int)Math.Round(170 * highlightStrength), accent),
                highlightOutline ? 2f : 1.2f))
                graphics.DrawPath(border, path);
        }
    }

    private void ClearSearchHighlight()
    {
        Anim.Stop(ref highlightTimer);
        if (highlightHost != null && highlightPaintHandler != null)
        {
            if (!highlightHost.IsDisposed)
            {
                highlightHost.Paint -= highlightPaintHandler;
                highlightHost.Invalidate(highlightRect);
            }
        }
        highlightHost = null;
        highlightPaintHandler = null;
        highlightStrength = 0.0;
    }

    // 结果下拉（自绘）：卡片底 + hairline + 圆角，行 hover/键盘选中底色
    // 140ms 过渡，与 DarkCombo 菜单同一套；不可聚焦，点击不抢搜索框焦点
    private class SearchResultsPanel : Control
    {
        public const int RowHeight = 44;
        public Color SurfaceColor = Color.FromArgb(44, 46, 50);
        public Color TextColor = Color.White;
        public Color MutedColor = Color.FromArgb(160, 162, 168);
        public Color AccentColor = Color.FromArgb(10, 132, 255);
        public Color HoverColor = Color.FromArgb(60, 64, 70);
        public string EmptyText = "";
        private int visibleRows = 8;
        public int VisibleRows
        {
            get { return visibleRows; }
            set
            {
                visibleRows = Math.Max(1, value);
                int maxOffset = Math.Max(0, items.Count - visibleRows);
                scrollOffset = Math.Max(0, Math.Min(maxOffset, scrollOffset));
                Invalidate();
            }
        }
        public event Action<int> Activated;

        private List<SearchEntry> items = new List<SearchEntry>();
        private int selectedIndex = -1;
        private int previousIndex = -1;   // 刚移开的行（淡出中）
        private double currentProgress;   // 选中行底色进度 0..1
        private double previousProgress;
        private int scrollOffset;
        private System.Windows.Forms.Timer hoverTimer;

        public List<SearchEntry> Items
        {
            get { return items; }
            set
            {
                items = value ?? new List<SearchEntry>();
                selectedIndex = -1;
                previousIndex = -1;
                currentProgress = 0.0;
                previousProgress = 0.0;
                scrollOffset = 0;
                Anim.Stop(ref hoverTimer);
                Invalidate();
            }
        }

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                if (selectedIndex == value)
                {
                    EnsureVisible();
                    Invalidate();
                    return;
                }
                previousIndex = selectedIndex;
                previousProgress = currentProgress;
                selectedIndex = value;
                // 首选（输入后自动选中第一项）直接到位不闪；
                // hover/键盘移动时从中间值续接过渡
                // 高对比度不做底色过渡：旧行残留 Highlight 底配
                // 普通文字对比度不足，选中行直接到位、旧行立即清
                currentProgress = previousIndex < 0 || Anim.ReducedMotion
                    || A11y.HighContrast
                    ? 1.0 : Math.Min(currentProgress, 0.35);
                if (Anim.ReducedMotion || A11y.HighContrast)
                    previousProgress = 0.0;
                EnsureVisible();
                StartHoverTimer();
                Invalidate();
            }
        }

        public SearchResultsPanel()
        {
            TabStop = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, false);
            Font = Design.UiFont(9.5f, false);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width > 0 && Height > 0)
                ApplyCorners(this, Design.RadiusControl);
        }

        private void EnsureVisible()
        {
            if (selectedIndex < scrollOffset) scrollOffset = selectedIndex;
            else if (selectedIndex >= scrollOffset + VisibleRows)
                scrollOffset = selectedIndex - VisibleRows + 1;
            int maxOffset = Math.Max(0, items.Count - VisibleRows);
            scrollOffset = Math.Max(0, Math.Min(maxOffset, scrollOffset));
        }

        private int IndexAt(int y)
        {
            // 上下各 6px 内边距不算行：底部边距若不挡，会误命中
            // 可见区外下一项（点空白边距却跳到没露出来的设置）
            if (y < 6 || y >= 6 + VisibleRows * RowHeight) return -1;
            int index = scrollOffset + (y - 6) / RowHeight;
            return index >= 0 && index < items.Count ? index : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = IndexAt(e.Y);
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            if (index >= 0 && index != selectedIndex) SelectedIndex = index;
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int index = IndexAt(e.Y);
            if (index >= 0 && Activated != null) Activated(index);
            base.OnMouseDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int maxOffset = Math.Max(0, items.Count - VisibleRows);
            if (maxOffset > 0)
            {
                scrollOffset = Math.Max(0, Math.Min(maxOffset,
                    scrollOffset - Math.Sign(e.Delta)));
                Invalidate();
            }
            base.OnMouseWheel(e);
        }

        // 选中底色淡入/旧行淡出（微交互档，与菜单渲染器同一手感）
        private void StartHoverTimer()
        {
            if (Anim.ReducedMotion || hoverTimer != null) return;
            if (currentProgress >= 1.0 && previousProgress <= 0.0) return;
            hoverTimer = new System.Windows.Forms.Timer();
            hoverTimer.Interval = 16;
            hoverTimer.Tick += delegate
            {
                double step = 16.0 / Anim.DurationMicro;
                bool busy = false;
                if (selectedIndex >= 0 && currentProgress < 1.0)
                {
                    currentProgress = Math.Min(1.0, currentProgress + step);
                    busy = true;
                }
                if (previousIndex >= 0 && previousProgress > 0.0)
                {
                    previousProgress = Math.Max(0.0, previousProgress - step);
                    busy = true;
                }
                Invalidate();
                if (!busy)
                {
                    Anim.Stop(ref hoverTimer);
                    if (previousProgress <= 0.0) previousIndex = -1;
                }
            };
            hoverTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Anim.Stop(ref hoverTimer);
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint =
                System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Rectangle bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = CardPanel.RoundedPath(
                bounds, Design.RadiusControl))
            using (SolidBrush fill = new SolidBrush(SurfaceColor))
            {
                g.FillPath(fill, path);
                // 浮层边框比卡片内 hairline 略深一档（0.20）：浅色下
                // 白底下拉压在浅灰侧栏/内容上，0.12 时边缘几乎看不见
                using (Pen border = new Pen(A11y.HighContrast
                    ? SystemColors.WindowText
                    : Anim.Blend(SurfaceColor, TextColor, 0.20), 1f))
                    g.DrawPath(border, path);
            }
            if (items.Count == 0)
            {
                TextRenderer.DrawText(g, EmptyText, Font,
                    new Rectangle(16, 6, Width - 32, RowHeight), MutedColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.SingleLine);
                return;
            }
            Font pageFont = Design.UiFont(8.5f, false);
            int last = Math.Min(items.Count, scrollOffset + VisibleRows);
            for (int i = scrollOffset; i < last; i++)
            {
                int y = 6 + (i - scrollOffset) * RowHeight;
                double progress = i == selectedIndex ? currentProgress
                    : i == previousIndex && !A11y.HighContrast
                        ? previousProgress : 0.0;
                if (progress > 0.01)
                {
                    Rectangle row = new Rectangle(6, y + 1, Width - 12,
                        RowHeight - 2);
                    using (GraphicsPath rowPath =
                        CardPanel.RoundedPath(row, 6))
                    using (SolidBrush hover = new SolidBrush(A11y.HighContrast
                        ? SystemColors.Highlight
                        : Anim.Blend(SurfaceColor, HoverColor,
                            Anim.EaseOut(progress))))
                        g.FillPath(hover, rowPath);
                }
                bool rowSelected = A11y.HighContrast && i == selectedIndex;
                TextRenderer.DrawText(g, items[i].DisplayName, Font,
                    new Rectangle(16, y + 4, Width - 36, 20),
                    rowSelected ? SystemColors.HighlightText : TextColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g,
                    I18n.T(SearchPageKeys[items[i].Page]), pageFont,
                    new Rectangle(16, y + 24, Width - 36, 16),
                    rowSelected ? SystemColors.HighlightText : MutedColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.SingleLine);
            }
            // 超出可见行时右侧细滚动条（与设备表同风格）
            if (items.Count > VisibleRows)
            {
                int trackHeight = Height - 16;
                int thumbHeight = Math.Max(24,
                    trackHeight * VisibleRows / items.Count);
                int maxOffset = items.Count - VisibleRows;
                int thumbTop = 8 + (trackHeight - thumbHeight)
                    * scrollOffset / Math.Max(1, maxOffset);
                using (GraphicsPath thumb = CardPanel.RoundedPath(
                    new Rectangle(Width - 7, thumbTop, 4, thumbHeight), 2))
                using (SolidBrush brush = new SolidBrush(
                    Color.FromArgb(120, MutedColor)))
                    g.FillPath(brush, thumb);
            }
            base.OnPaint(e);
        }
    }

    private void CenterPage(FlowLayoutPanel pg)
    {
        int avail=pg.Width-SystemInformation.VerticalScrollBarWidth;
        int left=Math.Max(0,(avail-656)/2);
        pagePadLeft=left;
        if(pageAnimTimer==null
            && (pg.Padding.Left!=left||pg.Padding.Right!=left
                ||pg.Padding.Top!=20||pg.Padding.Bottom!=28))
            pg.Padding=new Padding(left,20,left,28);
        if((currentPage==null||pg==currentPage)
            &&pageTitleLabel!=null&&pageTitleLabel.Left!=left)
            pageTitleLabel.Left=left;
        // 设备面板宽随 padding 变，padding 更新后立刻重排（不靠下一次缩放）
        if(pg==pageDevices)LayoutDevicePage();
    }


    // 最近操作卡片：最多 8 条（最新在上），时间/设备/启停结果/来源四列。
    // 内容没变不重建；新记录进来时首行底色淡出高亮（Anim 引擎，
    // 减少动画时直接到位）。行高 32、卡片圆角 14，沿用 Design 令牌。
    // 历史卡片刷新：UI 线程只读内存快照立即渲染，后台重读文件
    // 拾取其它进程记录后投递回 UI 再渲染一次。绝不在 UI 线程
    // 持锁读文件/等跨进程 Mutex，界面不冻结。
    private void UpdateHistoryCard()
    {
        RenderHistoryCard();
        OperationHistory.ReloadInBackground(delegate
        {
            if (IsDisposed) return;
            if (!IsHandleCreated)
            {
                // 首次构造时句柄还没创建：记待补，Shown 时
                // 补渲染。旧口径直接丢弃，历史卡片会停在
                // 构造时内存快照（常为空）直到下一次刷新
                historyRefreshPending = true;
                return;
            }
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    if (!IsDisposed) RenderHistoryCard();
                }));
            }
            catch { }
        });
    }

    private void RenderHistoryCard()
    {
        if (historyPanel == null || historyCard == null) return;
        List<OperationHistoryEntry> recent =
            OperationHistory.SnapshotRecent(8);
        StringBuilder sig = new StringBuilder();
        sig.Append(DateTime.Today.Ticks);
        foreach (OperationHistoryEntry e in recent)
            sig.Append('|').Append(e.Time.Ticks).Append(e.Name).Append(e.Category)
               .Append(e.Enabled ? '1' : '0').Append(e.Success ? '1' : '0')
               .Append(e.Source);
        string signature = sig.ToString();
        if (signature == historySignature && historyPanel.Controls.Count > 0)
            return;
        // 仅最新记录真的变了才高亮：跨午夜日期签名变化、旧记录
        // 被轮转挤出等重建不误闪首行
        bool animate = historySignature != null && recent.Count > 0
            && recent[0].Time.Ticks != historyNewestTicks;
        historyNewestTicks = recent.Count > 0 ? recent[0].Time.Ticks : 0;
        historySignature = signature;
        Anim.Stop(ref historyAnimTimer);
        while (historyPanel.Controls.Count > 0)
        {
            Control old = historyPanel.Controls[0];
            historyPanel.Controls.RemoveAt(0);
            // 先摘掉行内标签的 tooltip 再释放：ToolTip 内部按控件
            // 登记，不摘会随每次重建累积已释放控件的条目
            if (deviceToolTip != null)
                foreach (Control child in old.Controls)
                    deviceToolTip.SetToolTip(child, null);
            old.Dispose();
        }
        bool lightCard = (0.299 * card.R + 0.587 * card.G + 0.114 * card.B) > 170;
        Color successColor = A11y.HighContrast ? SystemColors.WindowText
            : lightCard ? Color.FromArgb(27, 122, 67)
                                       : Color.FromArgb(49, 170, 105);
        Color failureColor = A11y.HighContrast ? SystemColors.WindowText
            : lightCard ? Color.FromArgb(180, 35, 35)
                                       : Color.FromArgb(255, 105, 97);
        if (recent.Count == 0)
        {
            Label empty = new Label
            {
                Text = I18n.T("暂无操作记录。设备启用或禁用后会显示在这里。"),
                UseMnemonic = false, Font = Design.UiFont(9f, false),
                ForeColor = muted, BackColor = Color.Transparent,
                Left = 0, Top = 2, Width = 620, Height = 36,
                TabStop = false
            };
            empty.AccessibleName = empty.Text;
            historyPanel.Controls.Add(empty);
            historyPanel.Height = 40;
            historyCard.Height = 44 + 40 + 12;
            return;
        }
        Panel firstRow = null;
        for (int i = 0; i < recent.Count; i++)
        {
            OperationHistoryEntry e = recent[i];
            Panel row = new Panel
            {
                Left = 0, Top = i * 32, Width = 620, Height = 32,
                BackColor = Color.Transparent,
                // 历史行可 Tab 聚焦（Tag 供 ApplyTabOrder 识别），
                // TabIndex 与同级赋序步长一致，重建后顺序不变
                Tag = "focusable", TabStop = true, TabIndex = i * 10,
                AccessibleRole = AccessibleRole.ListItem
            };
            A11y.TrackInput(row);
            Panel capturedRow = row;
            row.Paint += delegate(object sender, PaintEventArgs pe)
            {
                if (!A11y.ShowFocus(capturedRow)) return;
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath ring = CardPanel.RoundedPath(
                    new Rectangle(1, 1, capturedRow.Width - 3,
                        capturedRow.Height - 3), Design.RadiusSmall))
                using (Pen ringPen = new Pen(A11y.RingColor(
                    accent, card, fg), 2f))
                    pe.Graphics.DrawPath(ringPen, ring);
            };
            row.KeyDown += delegate(object sender, KeyEventArgs ke)
            {
                // 上下键在历史行间移动，Delete 无动作
                if (ke.KeyCode == Keys.Delete)
                { ke.Handled = true; ke.SuppressKeyPress = true; return; }
                if (ke.KeyCode != Keys.Up && ke.KeyCode != Keys.Down) return;
                int next = capturedRow.TabIndex / 10
                    + (ke.KeyCode == Keys.Down ? 1 : -1);
                foreach (Control sibling in historyPanel.Controls)
                    if (sibling.TabStop && sibling.TabIndex == next * 10)
                    { sibling.Focus(); break; }
                ke.Handled = true; ke.SuppressKeyPress = true;
            };
            Color resultColor = e.Success ? successColor : failureColor;
            Label dot = new Label
            {
                Text = "●", UseMnemonic = false,
                Font = Design.UiFont(8.5f, false), ForeColor = resultColor,
                BackColor = Color.Transparent, Left = 0, Top = 7,
                Width = 16, Height = 18, TextAlign = ContentAlignment.MiddleCenter
            };
            row.Controls.Add(dot);
            Label time = new Label
            {
                Text = FormatHistoryTime(e.Time), UseMnemonic = false,
                Font = Design.UiFont(8.5f, false), ForeColor = muted,
                BackColor = Color.Transparent, Left = 20, Top = 6,
                Width = 128, Height = 20
            };
            row.Controls.Add(time);
            string displayName = String.IsNullOrEmpty(e.Name)
                ? (String.IsNullOrEmpty(e.Category)
                    ? I18n.T("未知设备") : I18n.T(e.Category))
                : e.Name;
            // 列宽按最长语言（德文动作列）分配：设备名可省略号+悬停看全，
            // 启停结果是核心信息不能截断，故动作列加宽、设备名列让位
            Label name = new Label
            {
                Text = displayName, UseMnemonic = false, AutoEllipsis = true,
                Font = Design.UiFont(9f, false), ForeColor = fg,
                BackColor = Color.Transparent, Left = 152, Top = 5,
                Width = 168, Height = 22
            };
            row.Controls.Add(name);
            if (deviceToolTip != null)
                deviceToolTip.SetToolTip(name, displayName
                    + (String.IsNullOrEmpty(e.Category) ? ""
                        : "  ·  " + I18n.T(e.Category)));
            Label action = new Label
            {
                Text = I18n.T(e.Enabled ? "启用" : "禁用") + " · "
                    + I18n.T(e.Success ? "成功" : "失败"),
                UseMnemonic = false, Font = Design.UiFont(9f, true),
                ForeColor = resultColor, BackColor = Color.Transparent,
                Left = 328, Top = 5, Width = 168, Height = 22,
                AutoEllipsis = true
            };
            row.Controls.Add(action);
            Label source = new Label
            {
                Text = HistorySourceText(e.Source), UseMnemonic = false,
                Font = Design.UiFont(8.5f, false), ForeColor = muted,
                BackColor = Color.Transparent, Left = 504, Top = 6,
                Width = 116, Height = 20, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleRight
            };
            row.Controls.Add(source);
            if (deviceToolTip != null)
            {
                deviceToolTip.SetToolTip(action, action.Text);
                deviceToolTip.SetToolTip(source, source.Text);
            }
            // 整行无障碍名：时间 设备 启停结果 来源，一次读完；
            // 行内标签只是视觉分列，不单独进 Tab 顺序
            row.AccessibleName = time.Text + " " + displayName + " "
                + action.Text + " " + source.Text;
            foreach (Control child in row.Controls) child.TabStop = false;
            if (i < recent.Count - 1)
            {
                Panel divider = new Panel
                {
                    Left = 20, Top = 31, Width = 600, Height = 1,
                    BackColor = Design.Hairline(card, fg)
                };
                row.Controls.Add(divider);
            }
            historyPanel.Controls.Add(row);
            if (i == 0) firstRow = row;
        }
        historyPanel.Height = recent.Count * 32;
        historyCard.Height = 44 + historyPanel.Height + 16;
        if (animate && firstRow != null)
        {
            // 新记录首行高亮淡出：主题色混入卡片色，高亮档 240ms ease-out
            Panel row = firstRow;
            Color highlight = Anim.Blend(card, accent, 0.16);
            row.BackColor = highlight;
            ApplyCorners(row, Design.RadiusSmall);
            historyAnimTimer = Anim.Run(Anim.DurationHighlight, delegate(double t)
            {
                if (!row.IsDisposed)
                    row.BackColor = Anim.Blend(highlight, card, Anim.EaseOut(t));
            }, delegate
            {
                historyAnimTimer = null;
                if (!row.IsDisposed)
                {
                    row.BackColor = Color.Transparent;
                    Region old = row.Region; row.Region = null;
                    if (old != null) old.Dispose();
                }
            });
        }
    }

    // 历史时间：今天只显 HH:mm:ss，非今天加语言文化短日期
    private static string FormatHistoryTime(DateTime time)
    {
        CultureInfo culture;
        try { culture = CultureInfo.GetCultureInfo(I18n.Current); }
        catch { culture = CultureInfo.CurrentCulture; }
        string clock = time.ToString("HH:mm:ss", culture);
        return time.Date == DateTime.Today
            ? clock
            : time.ToString("d", culture) + " " + clock;
    }

    private static string HistorySourceText(string source)
    {
        switch (source)
        {
            case "hotkey": return I18n.T("快捷键");
            case "settings": return I18n.T("设置页");
            case "restore": return I18n.T("恢复全部");
            case "automouse": return I18n.T("外接鼠标");
            case "startup": return I18n.T("开机默认");
            case "powerscene": return I18n.T("电源");
            case "cli": return I18n.T("命令行");
            default: return I18n.T("托盘");
        }
    }

    // 已设置的快捷键一览：设备名 + 组合键 + 范围，方便查冲突；
    // 逐行标签，高度按实际测量（长设备名换行不截断），冲突行橙色警示
    private void UpdateHotkeyOverview()
    {
        if (hotkeyOverviewPanel == null) return;
        List<string> lines = new List<string>();
        List<bool> conflicts = new List<bool>();
        Dictionary<string,int> comboCounts = new Dictionary<string,int>();
        Dictionary<string,string> hotkeys = Program.Config.SnapshotDeviceHotkeys();
        foreach (KeyValuePair<string,string> pair in hotkeys)
        {
            string[] pp = pair.Value.Split(',');
            if (pp.Length >= 4 && pp[3] == "1")
            {
                string combo = pp[0] + "," + pp[1]; // 不分作用域，见下
                int n; comboCounts.TryGetValue(combo, out n);
                comboCounts[combo] = n + 1;
            }
        }
        foreach (KeyValuePair<string,string> pair in hotkeys)
        {
            string[] parts = pair.Value.Split(',');
            int mods, key;
            if (parts.Length < 4 || !Int32.TryParse(parts[0], out mods)
                || !Int32.TryParse(parts[1], out key) || key == 0) continue;
            string name = null;
            foreach (DeviceCandidate d in allDevices)
                if (String.Equals(d.Id, pair.Key, StringComparison.OrdinalIgnoreCase))
                { name = d.Name; break; }
            if (name == null) name = pair.Key.Length > 36
                ? pair.Key.Substring(0, 33) + "…" : pair.Key;
            string scope = parts[2] == "1" ? I18n.T("全局") : I18n.T("仅设置窗口内");
            string state = parts[3] == "1" ? "" : "（" + I18n.T("已停用") + "）";
            int sameCombo;
            // 不分作用域计数：全局与仅设置窗口内同组合在设置窗打开时
            // 会同时触发（WM_HOTKEY + 本地 KeyDown），同样算冲突
            comboCounts.TryGetValue(mods + "," + key, out sameCombo);
            bool conflict = sameCombo > 1 && parts[3] == "1";
            // 已启用+全局但没注册上（被其它程序占用/重复组合被
            // 跳过）：一览直接标出，不让用户以为组合键可用。
            // 独立设置进程/总开关关时未注册属预期，不误标。
            bool registerFailed = !conflict && parts[3] == "1"
                && parts[2] == "1" && Program.Config.HotkeyEnabled
                && Program.HasTrayHotkeyWindow
                && !Program.IsDeviceHotkeyRegistered(pair.Key);
            lines.Add(name + "  ·  " + Program.FormatHotkey(mods, key)
                + "  ·  " + scope + state
                + (conflict ? "  ⚠ " + I18n.T("与其他设备冲突")
                    : registerFailed ? "  ⚠ " + I18n.T("注册失败") : ""));
            conflicts.Add(conflict || registerFailed);
        }
        // 按文本排序，冲突标记跟随行一起排
        List<int> order = new List<int>();
        for (int i = 0; i < lines.Count; i++) order.Add(i);
        order.Sort(delegate(int a, int b) { return String.Compare(lines[a], lines[b], StringComparison.Ordinal); });
        if (lines.Count == 0) { lines.Add(I18n.T("还没有设置任何快捷键。在上方选择设备并设置后，会显示在这里。")); conflicts.Add(false); order.Clear(); order.Add(0); }
        while (hotkeyOverviewPanel.Controls.Count > 0)
        {
            Control old = hotkeyOverviewPanel.Controls[0];
            hotkeyOverviewPanel.Controls.RemoveAt(0);
            old.Dispose();
        }
        bool lightCard = (0.299 * card.R + 0.587 * card.G + 0.114 * card.B) > 170;
        Color conflictColor = A11y.HighContrast ? SystemColors.WindowText
            : lightCard ? Color.FromArgb(166, 94, 0) : Color.FromArgb(218, 163, 78);
        Font lineFont = hotkeyOverviewPanel.Font; // 复用面板字体，不重复创建
        int y = 0;
        foreach (int index in order)
        {
            Size measured = TextRenderer.MeasureText(lines[index], lineFont,
                new Size(hotkeyOverviewPanel.Width, 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int height = Math.Max(24, measured.Height + 4);
            Label line = new Label
            {
                Text = lines[index], UseMnemonic = false,
                Font = lineFont, BackColor = Color.Transparent,
                ForeColor = conflicts[index] ? conflictColor : muted,
                Left = 0, Top = y, Width = hotkeyOverviewPanel.Width, Height = height,
                TabStop = false, AccessibleName = lines[index]
            };
            hotkeyOverviewPanel.Controls.Add(line);
            y += height;
        }
        hotkeyOverviewPanel.Height = Math.Max(24, y);
        Control parent = hotkeyOverviewPanel.Parent;
        if (parent != null) parent.Height = hotkeyOverviewPanel.Top + hotkeyOverviewPanel.Height + 20;
    }

    // 检查更新：异步请求 GitHub，按钮显示进度，结果弹窗/提示，不假报。
    // 结果经 DeliverUpdateResult 投递当前设置窗或缓存：检查中
    // 关窗重开，结果不丢失、不投给已释放的旧窗。
    private void CheckForUpdates(Button button)
    {
        // 按钮禁用防本窗口重复点击；Program 层还有全局防并发，
        // 覆盖检查中关窗重开设置再点的情况（此时旧检查结果
        // 仍会投递到新窗，不重复发起）
        if (!button.Enabled) return;
        button.Enabled = false;
        button.Text = I18n.T("正在检查…");
        bool started = Program.CheckForUpdateAsync(
            delegate(string error, string version, string notes, string url)
            {
                DeliverUpdateResult(error, version, notes, url);
            });
        if (!started)
        {
            button.Enabled = true;
            button.Text = I18n.T("检查更新");
            MessageBox.Show(this, I18n.T("正在检查…"),
                "DevicePilot", MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    // 在当前窗显示检查更新结果（UI 线程）：恢复按钮状态后
    // 按结果弹窗，错误/有新版/已最新三态不混淆
    private void ShowUpdateResult(string error, string version,
        string notes, string url)
    {
        if (updateButton != null && !updateButton.IsDisposed)
        {
            updateButton.Enabled = true;
            // 按当前语言恢复文案（检查期间可能切过语言）
            updateButton.Text = I18n.T("检查更新");
        }
        if (error != null)
        {
            MessageBox.Show(this, I18n.T("检查更新失败。可能是网络连不上 GitHub，稍后再试，或手动打开项目主页查看。"),
                "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else if (Program.IsNewerVersion(version, Program.CurrentVersion))
        {
            using (UpdateDialog dialog = new UpdateDialog(version, notes, url))
                dialog.ShowDialog(this);
        }
        else
        {
            // 走到这里说明 tag 已解析且不比当前新，才敢说已是最新
            MessageBox.Show(this, String.Format(
                I18n.T("已是最新版本（{0}）。"), Program.CurrentVersion),
                "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // 导出配置：先保存当前配置，再复制到用户选的文件
    private void ExportConfig()
    {
        using (SaveFileDialog dialog = new SaveFileDialog())
        {
            dialog.Title = I18n.T("导出配置");
            dialog.Filter = I18n.T("DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*");
            dialog.FileName = "DevicePilot-config.ini";
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                // 保存失败就中止导出，绝不把旧配置文件冒充当前配置导出
                if (!Program.Config.Save())
                    throw new Exception(I18n.T("配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。"));
                // 导出目标就是配置文件本身：刚保存完即已是最新，
                // 同文件复制只会抛错误报失败
                if (!String.Equals(Path.GetFullPath(dialog.FileName),
                        Path.GetFullPath(AppConfig.ConfigFilePath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // 原子导出：先复制到目标目录临时文件再替换，
                    // 中途失败/崩溃不把用户上一份导出截断成半截
                    string exportTemp = dialog.FileName + "."
                        + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(AppConfig.ConfigFilePath, exportTemp, false);
                        if (File.Exists(dialog.FileName))
                            File.Replace(exportTemp, dialog.FileName, null);
                        else
                            File.Move(exportTemp, dialog.FileName);
                    }
                    catch
                    {
                        try { File.Delete(exportTemp); } catch { }
                        throw;
                    }
                }
                MessageBox.Show(I18n.T("配置已导出。"), "DevicePilot",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Program.LogError("导出配置失败：" + ex.Message);
                MessageBox.Show(String.Format(I18n.T("导出失败：{0}"), ex.Message),
                    "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    // 导入配置：校验格式→确认→备份当前→应用并刷新（语言/主题/快捷键/托盘）
    // 校验不过或中途失败都不动现有配置。
    private void ImportConfig()
    {
        // 操作进行中整表替换配置会让在途操作的目标/权限模式漂移，
        // 先拒绝导入，操作完成后再导
        if (Program.IsOperationInFlight)
        {
            MessageBox.Show(I18n.T("操作进行中，请稍候。"), "DevicePilot",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = I18n.T("导入配置");
            dialog.Filter = I18n.T("DevicePilot 配置 (*.ini)|*.ini|所有文件 (*.*)|*.*");
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            int recognized; bool hasCoreKey; bool readFailed;
            AppConfig imported = AppConfig.LoadFromFile(dialog.FileName,
                out recognized, out hasCoreKey, out readFailed);
            if (readFailed)
            {
                MessageBox.Show(I18n.T("无法读取这个文件，未做任何更改。请检查文件是否被占用或没有读取权限。"),
                    "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (recognized < 3 || !hasCoreKey)
            {
                MessageBox.Show(I18n.T("这个文件不是 DevicePilot 配置，未做任何更改。"),
                    "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!ConfirmDialog.Ask(this,
                    I18n.T("导入将覆盖当前配置（当前配置会先自动备份，之后可重新导入备份文件恢复）。导入的自动化规则与快捷键将立即生效。确定导入吗？"),
                    "DevicePilot", false)) return;
            // 原子守卫：确认后、落盘前取得操作锁并持有到换
            // 引用+同步完成。入口的忙闲检查只是快速失败，
            // 对话框期间启动的操作在这里被挡住，忙时中止
            // 导入且不改任何配置（TOCTOU 闭环）
            if (!Program.TryBeginConfigMutation())
            {
                MessageBox.Show(I18n.T("操作进行中，请稍候。"), "DevicePilot",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string importMessage = null;
            List<string> duplicateCombos = null;
            try
            {
                // 先把当前内存配置落盘，备份才等于当前实际配置
                // （含尚未保存的改动）；保存失败就中止导入，
                // 绝不在备份不完整的情况下覆盖
                if (!Program.Config.Save())
                    throw new Exception(I18n.T("配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。"));
                string backupName = null;
                if (File.Exists(AppConfig.ConfigFilePath))
                {
                    // 备份名带毫秒且绝不覆盖已有备份（同秒连导两次
                    // 不能把第一次的原配置备份冲掉）
                    string backupBase = "TouchpadTray.ini.bak-"
                        + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                    backupName = backupBase;
                    int suffix = 2;
                    while (File.Exists(Path.Combine(
                        Path.GetDirectoryName(AppConfig.ConfigFilePath),
                        backupName)))
                        backupName = backupBase + "-" + (suffix++);
                    File.Copy(AppConfig.ConfigFilePath, Path.Combine(
                        Path.GetDirectoryName(AppConfig.ConfigFilePath),
                        backupName), false);
                }
                // 先把导入配置整表落盘，成功后才切换内存引用：
                // 落盘失败时现有配置（内存与文件）都没动，
                // 失败文案与实际一致
                if (!imported.SaveForImport())
                    throw new Exception(I18n.T("配置保存失败，设置可能未生效。建议：检查程序所在文件夹的写入权限。"));
                Program.Config = imported;
                Program.Log("已导入配置：" + dialog.FileName
                    + (backupName != null ? "，原配置备份为 " + backupName : ""));
                // 同步托盘图标显隐、语言、快捷键，再重开设置应用主题/语言；
                // 此后失败只记日志，不再报「现有配置未更改」（已实际生效）
                try
                {
                    Program.SetTrayIconVisible(imported.ShowTrayIcon);
                    Program.SetCategoryTrayIconVisible("鼠标", imported.ShowMouseTrayIcon);
                    Program.SetCategoryTrayIconVisible("麦克风", imported.ShowMicrophoneTrayIcon);
                    Program.SetCategoryTrayIconVisible("扬声器", imported.ShowSpeakerTrayIcon);
                    Program.SetCategoryTrayIconVisible("摄像头", imported.ShowCameraTrayIcon);
                    Program.RefreshTrayLanguage();
                    Program.RefreshDeviceHotkeys();
                    // 导入可能换了目标设备：清触控板缓存/状态键/
                    // 状态键并异步刷新，不沿用旧目标状态
                    Program.InvalidateTouchpadCacheAndRefresh();
                    // 自动化仲裁在守卫释放后调用（见下），持有
                    // 操作锁时下发会被自己挡住/排队错序
                }
                catch (Exception syncEx)
                {
                    Program.LogError("导入后同步托盘/快捷键失败（配置已生效）："
                        + syncEx.Message);
                }
                importMessage = backupName == null
                    ? I18n.T("配置已导入并生效。")
                    : String.Format(I18n.T("配置已导入并生效。原配置已备份为 {0}。"), backupName);
                // 导入的已启用快捷键有重复组合时明确提示，
                // 不让冲突绑定静默失效
                duplicateCombos =
                    Program.FindDuplicateHotkeyCombos(imported);
                if (duplicateCombos.Count > 0)
                {
                    Program.LogWarn("导入配置含重复快捷键组合："
                        + String.Join("、", duplicateCombos.ToArray()));
                    importMessage += "\r\n" + String.Format(
                        I18n.T("⚠ 导入的配置中有重复的快捷键组合：{0}。请在“托盘与快捷键”里修改，否则可能无法同时生效。"),
                        String.Join("、", duplicateCombos.ToArray()));
                }
            }
            catch (Exception ex)
            {
                importMessage = null;
                Program.LogError("导入配置失败：" + ex.Message);
                MessageBox.Show(String.Format(I18n.T("导入失败，现有配置未更改：{0}"), ex.Message),
                    "DevicePilot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { Program.EndConfigMutation(); }
            if (importMessage == null) return;
            // 两项自动化串行仲裁唯一目标，不并发下发两次操作；
            // 导入为全关/keep 时也调用，清旧状态跟踪并更新
            // 电源状态基准，日后开启自动化不拿旧状态误判
            Program.ApplyImportedAutomation();
            MessageBox.Show(importMessage,
                "DevicePilot", MessageBoxButtons.OK,
                duplicateCombos != null && duplicateCombos.Count > 0
                    ? MessageBoxIcon.Warning
                    : MessageBoxIcon.Information);
            ReopenSettings();
        }
    }

    // 把窗口位置钳制到所在屏幕的可见工作区内（显示器拔掉/分辨率变化后
    // 恢复位置可能落在屏幕外，窗口会看不见也拖不回来）
    private static Point ClampToWorkingArea(Point location, Size size)
    {
        Rectangle area = Screen.FromPoint(location).WorkingArea;
        int x = Math.Max(area.Left, Math.Min(location.X, area.Right - size.Width));
        int y = Math.Max(area.Top, Math.Min(location.Y, area.Bottom - size.Height));
        return new Point(x, y);
    }
    // 主题指纹：高对比度/深浅/关键色任一变化都需重建窗体，
    // 否则已构造控件停留在旧主题（HC 下尤其不可读）
    private static string PaletteKey(ThemePalette palette)
    {
        return A11y.HighContrast + "|" + palette.Dark + "|"
            + palette.Bg.ToArgb() + "|" + palette.Card.ToArgb() + "|"
            + palette.Fg.ToArgb() + "|" + palette.Accent.ToArgb();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    // 当前窗口 DPI（读不到按 96）：跨屏 WM_DPICHANGED 后
    // 与 constructedDpi 比较，变了才防抖重建
    private int CurrentWindowDpi()
    {
        try
        {
            if (IsHandleCreated)
            {
                uint dpi = GetDpiForWindow(Handle);
                if (dpi > 0) return (int)dpi;
            }
        }
        catch { }
        try
        {
            using (Graphics graphics = CreateGraphics())
                return (int)Math.Round(graphics.DpiX);
        }
        catch { return 96; }
    }

    // 跨显示器 DPI 变化（PerMonitorV2 的 WM_DPICHANGED）：
    // 不做 AutoScale 自动缩放（固定像素布局会错位），
    // 防抖 350ms 后整窗重建，状态保留走 ReopenSettings；
    // 拖动跨屏期间多次变化只重建一次。建议矩形交给
    // base 处理，位置/尺寸由重建恢复逻辑钳制到工作区。
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x02E0 || IsDisposed) return; // WM_DPICHANGED
        int newDpi = m.WParam.ToInt32() & 0xFFFF;
        if (newDpi <= 0) newDpi = CurrentWindowDpi();
        if (constructedDpi != 0 && newDpi == constructedDpi) return;
        Anim.Stop(ref dpiRebuildTimer);
        dpiRebuildTimer = new System.Windows.Forms.Timer();
        dpiRebuildTimer.Interval = 350;
        dpiRebuildTimer.Tick += delegate
        {
            // 用户还在拖动窗口跨屏：延后再重建，不打断拖动
            if (Control.MouseButtons != MouseButtons.None)
            {
                dpiRebuildTimer.Stop();
                dpiRebuildTimer.Start();
                return;
            }
            Anim.Stop(ref dpiRebuildTimer);
            if (!IsDisposed && Visible
                && CurrentWindowDpi() != constructedDpi)
                ReopenSettings();
        };
        dpiRebuildTimer.Start();
    }

    // 系统偏好变化（主题/高对比度/强调色）：指纹变了才重建，
    // 无关偏好变化（鼠标速度等）不打扰。事件可能在非 UI 线程，
    // 投递回 UI 线程重建；重建保留页面与全部状态（见下）。
    private void OnSystemPreferenceChanged(object sender,
        UserPreferenceChangedEventArgs e)
    {
        if (IsDisposed || themeRebuildQueued) return;
        Program.InvalidateTaskbarThemeCache();
        if (PaletteKey(ThemePalette.Resolve()) == constructedPaletteKey)
            return;
        themeRebuildQueued = true;
        try
        {
            if (IsHandleCreated)
                BeginInvoke(new MethodInvoker(delegate
                {
                    if (!IsDisposed) ReopenSettings();
                }));
            else themeRebuildQueued = false;
        }
        catch { themeRebuildQueued = false; }
    }

    // 构造末尾应用重建保留状态：位置/WindowState/视图模式/
    // 类别筛选/设备与全局搜索词。窗口固定 1049×831 不恢复
    // 尺寸，只记位置。选中设备与列表滚动待设备扫描
    // 完成时消费（LoadDeviceCategory），页面滚动待 Shown 消费。
    private void ApplyRestoreState()
    {
        if (restorePageIndex < 0) return;
        restoringState = true;
        try
        {
            StartPosition = FormStartPosition.Manual;
            Location = ClampToWorkingArea(restoreLocation, Size);
            // 固定尺寸无最大化：旧状态若是 Maximized 映射回 Normal
            if (hasRestoreWindowState)
                WindowState = restoreWindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal : restoreWindowState;
            if (restoreRadarMode.HasValue) radarMode = restoreRadarMode.Value;
            if (categoryCombo != null && restoreCategoryIndex >= 0
                && restoreCategoryIndex < categoryKeys.Length)
                categoryCombo.SelectedIndex = restoreCategoryIndex;
            if (deviceSearchBox != null && restoreDeviceSearch != null)
            {
                deviceSearchBox.Text = restoreDeviceSearch;
                if (deviceSearchClear != null)
                    deviceSearchClear.Visible = restoreDeviceSearch.Length > 0;
            }
            if (globalSearchBox != null && restoreGlobalSearch != null)
            {
                globalSearchBox.Text = restoreGlobalSearch;
                if (globalSearchClear != null)
                    globalSearchClear.Visible = restoreGlobalSearch.Length > 0;
                globalSearchBox.Width = restoreGlobalSearch.Length > 0 ? 130 : 152;
            }
        }
        finally { restoringState = false; }
        pendingFocusKey = restoreFocusKey;
        pendingFocusSelStart = restoreFocusSelStart;
        pendingFocusSelLength = restoreFocusSelLength;
        restoreFocusKey = null;
        hasRestoreWindowState = false;
        restoreRadarMode = null;
        restoreCategoryIndex = -1;
        restoreDeviceSearch = null;
        restoreGlobalSearch = null;
    }

    // Shown 后恢复滚动：当前页立即应用，其余页记 pending 待首次
    // 显示时应用——隐藏页直接设 AutoScrollPosition 会被布局/切页
    // padding 重置吞掉，回来时滚动位置丢失
    private void ApplyRestoreScroll()
    {
        if (restorePageScroll == null) return;
        pendingPageScroll = restorePageScroll;
        restorePageScroll = null;
        if (currentPage != null) ApplyPendingScroll(currentPage, true);
    }
    // clear=false 时只应用不清零：切页动画期间 padding 变化会
    // 顶偏滚动偏移，动画落定后再应用一次并清零才准确
    private void ApplyPendingScroll(FlowLayoutPanel pg, bool clear)
    {
        if (pendingPageScroll == null || pg == null) return;
        FlowLayoutPanel[] pages = new FlowLayoutPanel[]
            { pageGeneral, pageDevices, pageAppearance, pageTray, pageAbout };
        int index = Array.IndexOf(pages, pg);
        if (index < 0 || index >= pendingPageScroll.Length) return;
        int offset = pendingPageScroll[index];
        if (clear) pendingPageScroll[index] = 0;
        if (offset > 0)
        {
            pg.AutoScrollPosition = new Point(0, offset);
            // 读回校正：个别实现 setter 少算顶部 padding，
            // 实际偏移与目标差多少就补多少（正常实现差值为 0）
            int actual = -pg.AutoScrollPosition.Y;
            if (actual >= 0 && actual != offset)
                pg.AutoScrollPosition =
                    new Point(0, offset + (offset - actual));
        }
    }
    // 重建焦点保留：只记主要可聚焦控件的键，回来落回同一控件
    // （语言/主题下拉用方向键切换时焦点不跳回导航、搜索框光标不丢）
    private string FocusKeyOf(Control control)
    {
        if (control == null) return null;
        if (control == globalSearchBox) return "globalSearch";
        if (control == deviceSearchBox) return "deviceSearch";
        if (control == categoryCombo) return "category";
        if (control == shortcutDeviceCombo) return "shortcutDevice";
        if (control == themeCombo) return "theme";
        if (control == accentModeCombo) return "accentMode";
        if (control == languageCombo) return "language";
        if (control == deviceList) return "deviceList";
        if (control == deviceRadar) return "deviceRadar";
        if (navButtons != null)
        {
            int index = Array.IndexOf(navButtons, control as Button);
            if (index >= 0) return "nav" + index;
        }
        return null;
    }
    private Control ControlForFocusKey(string key)
    {
        switch (key)
        {
            case "globalSearch": return globalSearchBox;
            case "deviceSearch": return deviceSearchBox;
            case "category": return categoryCombo;
            case "shortcutDevice": return shortcutDeviceCombo;
            case "theme": return themeCombo;
            case "accentMode": return accentModeCombo;
            case "language": return languageCombo;
            case "deviceList": return deviceList;
            case "deviceRadar": return deviceRadar;
            default:
                int index;
                if (key != null && key.StartsWith("nav")
                    && Int32.TryParse(key.Substring(3), out index)
                    && navButtons != null && index >= 0
                    && index < navButtons.Length)
                    return navButtons[index];
                return null;
        }
    }
    private void ApplyRestoreFocus()
    {
        if (pendingFocusKey == null) return;
        string key = pendingFocusKey;
        pendingFocusKey = null;
        Control target = ControlForFocusKey(key);
        if (target == null || target.IsDisposed || !target.Visible
            || !target.Enabled) return;
        target.Focus();
        TextBox box = target as TextBox;
        if (box != null && box.Text.Length > 0)
        {
            int start = Math.Max(0, Math.Min(box.Text.Length,
                pendingFocusSelStart));
            int length = Math.Max(0, Math.Min(box.Text.Length - start,
                pendingFocusSelLength));
            box.Select(start, length);
        }
    }

    private void ReopenSettings()
    {
        // 主题/语言/HC 切换需重建窗体：保存当前页、位置、
        // WindowState、搜索词、类别筛选、视图模式、选中设备与
        // 滚动位置，回来不跳页、不丢上下文
        FlowLayoutPanel[] pages=new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout};
        restorePageIndex=Array.IndexOf(pages,currentPage);
        restoreLocation=WindowState==FormWindowState.Normal?Location:RestoreBounds.Location;
        restoreWindowState=WindowState;
        hasRestoreWindowState=true;
        restoreRadarMode=radarMode;
        restoreCategoryIndex=categoryCombo==null?-1:categoryCombo.SelectedIndex;
        restoreDeviceSearch=deviceSearchBox==null?null:deviceSearchBox.Text;
        restoreGlobalSearch=globalSearchBox==null?null:globalSearchBox.Text;
        DeviceCandidate selected=SelectedDevice();
        restoreSelectedDeviceId=selected==null?null:selected.Id;
        DeviceCandidate shortcut=SelectedShortcutDevice();
        restoreShortcutDeviceId=shortcut==null?null:shortcut.Id;
        restoreDeviceFirstIndex=deviceList==null?-1:deviceList.FirstIndex;
        restorePageScroll=new int[pages.Length];
        for(int i=0;i<pages.Length;i++)
            restorePageScroll[i]=pages[i]==currentPage
                ?Math.Max(0,-pages[i].AutoScrollPosition.Y)
                :pageScrollMemory[i];
        restoreFocusKey=FocusKeyOf(ActiveControl);
        TextBox focusedBox=ActiveControl as TextBox;
        restoreFocusSelStart=focusedBox==null?0:focusedBox.SelectionStart;
        restoreFocusSelLength=focusedBox==null?0:focusedBox.SelectionLength;
        // 重建期间关窗不触发独立进程退出，标记用完即清
        reopeningSettings=true;
        try { Close(); ShowSingleton(); }
        finally { reopeningSettings=false; }
    }
    private Color ActiveNavColor(){if(A11y.HighContrast)return SystemColors.Highlight;int r=(accent.R*25+bg.R*75)/100,g=(accent.G*25+bg.G*75)/100,b=(accent.B*25+bg.B*75)/100;return Color.FromArgb(r,g,b);}
    // 导航字号：长语言文案（如德文「Infobereich & Tastenkürzel」）
    // 在 196 宽按钮里放不下时逐档缩小，避免尾巴被截断看不见
    private static Font NavFont(string text,bool bold)
    {
        foreach(float size in new float[]{9.5f,8.5f,8f})
        {
            Font font=Design.UiFont(size,bold);
            // 可用宽 = 按钮宽 196 - 左 Padding 46（图标区） - 右侧留白 6
            if(TextRenderer.MeasureText(text,font).Width<=144)return font;
        }
        return Design.UiFont(8f,bold);
    }
    // 导航按钮：选中时自身底色为 ActiveNavColor 并画左侧 accent 竖条，不只靠加粗
    private Button NavButton(string text,int top,bool selected,int pageIndex)
    {
        NavItemButton b=new NavItemButton{IconKind=pageIndex,IconColor=selected?fg:muted,Text=text,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(46,0,0,0),Left=12,Top=top,Width=196,Height=44,FlatStyle=FlatStyle.Flat,ForeColor=fg,Font=NavFont(text,selected),Cursor=Cursors.Hand,Tag=selected};
        b.FlatAppearance.BorderSize=0;
        // 无障碍名只读页名不读图标字形；描述含切页快捷键，
        // 当前页状态由 ShowPage 追加「当前页面」
        b.AccessibleName=I18n.T(SearchPageKeys[pageIndex]);
        b.AccessibleDescription=String.Format(
            I18n.T("按 Ctrl+{0} 切换到此页"),pageIndex+1);
        SetNavBack(b,selected?ActiveNavColor():sidebarBg);
        HoverFx.Attach(b,Design.RadiusControl,accent);
        b.Paint+=delegate(object sender,PaintEventArgs e){
            if(!(b.Tag is bool)||!(bool)b.Tag)return;
            using(SolidBrush bar=new SolidBrush(accent))e.Graphics.FillRectangle(bar,0,10,3,24);
        };
        b.SizeChanged+=delegate{ApplyCorners(b,Design.RadiusControl);};
        ApplyCorners(b,Design.RadiusControl);
        return b;
    }
    // 同步导航按钮底色与 hover/按下底色，避免 Flat 样式在 hover 时盖回旧色
    private void SetNavBack(Button b,Color color){b.BackColor=color;b.FlatAppearance.MouseOverBackColor=color;b.FlatAppearance.MouseDownBackColor=color;}
    private FlowLayoutPanel NewPage(){return new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(28,20,28,28),BackColor=bg,Visible=false};}
    private void ShowPage(FlowLayoutPanel selected,Label title,Button active,Panel sidebar)
    {
        Anim.Stop(ref jumpTimer); // 手动切页取消待执行的搜索跳转
        // 离开当前页前记下滚动偏移：随后全页 padding 重置会顶偏
        // 隐藏页的 AutoScrollPosition，重建时再读就已经不准了
        if(currentPage!=null&&currentPage!=selected)
        {
            FlowLayoutPanel[] allPages=new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout};
            int leaving=Array.IndexOf(allPages,currentPage);
            if(leaving>=0)pageScrollMemory[leaving]=Math.Max(0,-currentPage.AutoScrollPosition.Y);
        }
        // 快速连续切页：记下被打断动画的当前位移/标题色，新动画从
        // 当前值续接，不跳回起点
        bool interrupted = pageAnimTimer != null;
        int currentRise = selected.Padding.Top - 20;
        Color titleFrom = interrupted ? title.ForeColor : muted;
        Anim.Stop(ref pageAnimTimer);
        foreach(FlowLayoutPanel pg in new FlowLayoutPanel[]{pageGeneral,pageDevices,pageAppearance,pageTray,pageAbout})
            pg.Padding=new Padding(pagePadLeft,20,pagePadLeft,28);
        pageGeneral.Visible=false;pageDevices.Visible=false;pageAppearance.Visible=false;pageTray.Visible=false;pageAbout.Visible=false;
        currentPage=selected;selected.Visible=true;selected.BringToFront();
        ApplyPendingScroll(selected,false);
        if(selected==pageGeneral)UpdateHistoryCard(); // 切回常规页先对齐最新记录
        if(selected==pageDevices)SyncDeviceListIfStale(); // 外部启停后切回设备页对齐清单
        if(capturingDeviceHotkey&&selected!=pageTray)
        {
            capturingDeviceHotkey=false;captureDeviceId=null;
            Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();
        }
        title.Text=active.Text.Trim();
        foreach(Control c in sidebar.Controls)if(c is Button){Button b=(Button)c;bool on=b==active;b.Tag=on;b.ForeColor=fg;b.Font=NavFont(b.Text,on);NavItemButton nb=b as NavItemButton;if(nb!=null)nb.IconColor=on?fg:muted;b.Invalidate();}
        if(A11y.HighContrast&&navButtons!=null)
            foreach(Button b in navButtons)
                b.ForeColor=b==active?SystemColors.HighlightText:fg;
        if(navButtons!=null)for(int i=0;i<navButtons.Length;i++)
            navButtons[i].AccessibleDescription=
                (navButtons[i]==active?I18n.T("当前页面")+" · ":"")
                +String.Format(I18n.T("按 Ctrl+{0} 切换到此页"),i+1);
        if(firstPageShow||Anim.ReducedMotion)
        {
            firstPageShow=false;
            ApplyPendingScroll(selected,true);
            lastNavIndex=navButtons==null?-1:Array.IndexOf(navButtons,active);
            foreach(Control c in sidebar.Controls)if(c is Button)SetNavBack((Button)c,c==active?ActiveNavColor():sidebarBg);
            title.ForeColor=fg;
            return;
        }
        // 全部导航按钮底色一起过渡（页面档 220ms ease-out）：快速
        // A→B→C 时 A 也从当前中间色续接到侧栏色，不残留半截底色；
        // 新页面位移淡入，方向按导航顺序（向上切页内容从上方来）
        Button[] navs = navButtons ?? new Button[]{active};
        Color[] navFrom = new Color[navs.Length];
        for (int i = 0; i < navs.Length; i++) navFrom[i] = navs[i].BackColor;
        int navIndex=navButtons==null?-1:Array.IndexOf(navButtons,active);
        int rise=(lastNavIndex>=0&&navIndex>=0&&navIndex<lastNavIndex)?-14:14;
        if (interrupted && currentRise != 0) rise = currentRise;
        lastNavIndex=navIndex;
        pageAnimTimer=Anim.Run(Anim.DurationPage,delegate(double t)
        {
            double e=Anim.EaseOut(t);
            for (int i = 0; i < navs.Length; i++)
                if (!navs[i].IsDisposed)
                    SetNavBack(navs[i], Anim.Blend(navFrom[i],
                        navs[i] == active ? ActiveNavColor() : sidebarBg, e));
            if(!selected.IsDisposed)selected.Padding=new Padding(pagePadLeft,20+(int)Math.Round(rise*(1-e)),pagePadLeft,28);
            if(!title.IsDisposed)title.ForeColor=Anim.Blend(titleFrom,fg,e);
        },delegate
        {
            pageAnimTimer=null;
            for (int i = 0; i < navs.Length; i++)
                if (!navs[i].IsDisposed)
                    SetNavBack(navs[i], navs[i] == active ? ActiveNavColor() : sidebarBg);
            if(!selected.IsDisposed)selected.Padding=new Padding(pagePadLeft,20,pagePadLeft,28);
            if(!title.IsDisposed)title.ForeColor=fg;
            ApplyPendingScroll(selected,true); // 动画 padding 落定后再对齐滚动
            // 动画期间缩放只更新了 pagePadLeft，落定后设备面板按新 padding 重排
            if(selected==pageDevices)LayoutDevicePage();
        });
    }
    private int LanguageIndex(string code){switch(code){case "zh-CN":return 1;case "zh-TW":return 2;case "en":return 3;case "ja":return 4;case "ko":return 5;case "es":return 6;case "fr":return 7;case "de":return 8;default:return 0;}}
    private string LanguageCode(int index){switch(index){case 1:return "zh-CN";case 2:return "zh-TW";case 3:return "en";case 4:return "ja";case 5:return "ko";case 6:return "es";case 7:return "fr";case 8:return "de";default:return "system";}}
    private DeviceCandidate SelectedDevice(){if(deviceList.SelectedIndex<0||deviceList.SelectedIndex>=candidates.Count)return null;return candidates[deviceList.SelectedIndex];}
    private bool IsOtherDevice(DeviceCandidate d){return d.Category!="触控板"&&d.Category!="鼠标"&&d.Category!="麦克风"&&d.Category!="扬声器"&&d.Category!="音频设备"&&d.Category!="摄像头"&&d.Category!="键盘（受保护）"&&d.Category!="系统/存储（受保护）";}
    // 设备清单渲染：只按当前分类+搜索词过滤已扫描清单，绝不在
    // UI 线程同步扫描（WMI 全量可能数秒，首次扫描未完成时打字/
    // 切分类也不能冻窗）——清单未就绪时确保异步扫描在跑，完成
    // 回调会按届时最新的分类/搜索词重新渲染
    private void LoadDeviceCategory(bool refresh)
    {
        if (categoryCombo == null || deviceList == null) return;
        if (refresh) { LoadDeviceCategoryAsync(true); return; }
        // 扫描失败后不自动连环重试（打字/切类别都会走到这里），
        // 等用户点「刷新设备」再扫
        if (!deviceScanDone && !deviceScanRunning && !deviceScanFailed)
            LoadDeviceCategoryAsync(false);
        DeviceCandidate previous = SelectedDevice();
        string previousId = previous != null ? previous.Id
            : restoreSelectedDeviceId;
        // 类别缓存/快捷键设备列表只依赖清单本身：清单引用没变
        // （打字过滤/切分类）时不重建，免得每键都刷托盘图标与
        // 快捷键一览
        if (!Object.ReferenceEquals(lastDeviceSource, allDevices))
        {
            lastDeviceSource = allDevices;
            if (deviceScanDone) Program.SetCategoryDeviceCache(
                allDevices, allDevicesOperationGeneration);
            RefreshShortcutDeviceList();
        }
        string filter = categoryCombo.SelectedIndex >= 0
            && categoryCombo.SelectedIndex < categoryKeys.Length
            ? categoryKeys[categoryCombo.SelectedIndex] : "全部设备";
        string search = deviceSearchBox == null ? ""
            : deviceSearchBox.Text.Trim();
        candidates = new List<DeviceCandidate>();
        foreach (DeviceCandidate d in allDevices)
            if ((filter == "全部设备" || d.Category == filter
                    || (filter == "其他设备" && IsOtherDevice(d)))
                && (search.Length == 0
                    || d.Name.IndexOf(search,
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || d.Category.IndexOf(search,
                        StringComparison.OrdinalIgnoreCase) >= 0
                    || I18n.T(d.Category).IndexOf(search,
                        StringComparison.OrdinalIgnoreCase) >= 0))
                candidates.Add(d);
        // 空状态分清四种：搜索无结果 / 还在扫描（不误报没有
        // 设备）/ 扫描失败 / 扫完确实一台没有；其余才是类别为空
        deviceList.EmptyText = search.Length > 0
            ? I18n.T("没有匹配的设备，换个关键词试试")
            : !deviceScanDone && !deviceScanFailed
                ? I18n.T("正在刷新…")
                : deviceScanFailed && allDevices.Count == 0
                    ? I18n.T("扫描失败，请重试")
                    : deviceScanDone && allDevices.Count == 0
                        ? I18n.T("未扫描到任何设备。点“刷新设备”重试，或在设备管理器中检查。")
                        : null;
        string filterKey = filter + "|" + search;
        bool filterChanged = filterKey != lastDeviceFilterKey;
        lastDeviceFilterKey = filterKey;
        int previousFirst = deviceList.FirstIndex;
        deviceList.ClearItems();
        foreach (DeviceCandidate d in candidates) deviceList.AddItem(d);
        int keep = -1;
        if (candidates.Count > 0)
        {
            keep = previousId == null ? -1 : candidates.FindIndex(
                delegate(DeviceCandidate d)
                {
                    return String.Equals(d.Id, previousId,
                        StringComparison.OrdinalIgnoreCase);
                });
            int firstOperable = candidates.FindIndex(
                delegate(DeviceCandidate d) { return !d.Protected; });
            deviceList.SelectedIndex = keep >= 0 ? keep
                : (firstOperable >= 0 ? firstOperable : 0);
            // 同过滤条件刷新（外部启停后同步）保持列表滚动位置，
            // 不因重建跳回选中行；过滤变化则让选中行可见即可
            if (!filterChanged && keep >= 0)
                deviceList.FirstIndex = previousFirst;
        }
        else if (deviceToolTip != null)
            deviceToolTip.SetToolTip(deviceList, "");
        deviceRadar.SelectedCategory = filter;
        UpdateRadarSummary();
        UpdateDeviceActionButtons();
        SetDeviceCountText(deviceScanDone
            ? String.Format(I18n.T("共 {0} 台 · 显示 {1} 台"),
                allDevices.Count, candidates.Count)
            : deviceScanFailed
                ? I18n.T("扫描失败，请重试")
                : I18n.T("正在刷新…"));
        if (deviceScanDone)
        {
            restoreSelectedDeviceId = null;
            if (restoreDeviceFirstIndex >= 0)
            {
                deviceList.FirstIndex = restoreDeviceFirstIndex;
                restoreDeviceFirstIndex = -1;
            }
        }
        if (filterChanged) deviceList.AnimateContentIn();
    }
    // 计数标签文案+无障碍名+右对齐位置一并更新（文案变宽时
    // 不溢出卡片右边缘）
    private void SetDeviceCountText(string text)
    {
        if (deviceCountLabel == null || deviceCountLabel.IsDisposed) return;
        deviceCountLabel.Text = text;
        deviceCountLabel.AccessibleName = text;
        if (devicePagePanel != null)
            deviceCountLabel.Left = devicePagePanel.Width - 18
                - deviceCountLabel.Width;
    }
    // 外部状态变化（托盘/快捷键/自动化启停）后同步设备清单：
    // 3 秒节流的异步重扫，选中/过滤/滚动由 LoadDeviceCategory
    // 保持。只在设备页可见或切回设备页时调用，不在后台白扫
    private void SyncDeviceListIfStale()
    {
        if (!deviceScanDone || deviceScanRunning || IsDisposed) return;
        int elapsed = unchecked(Environment.TickCount
            - lastDeviceScanStartTick);
        if (lastDeviceScanStartTick != 0 && elapsed >= 0 && elapsed < 3000)
            return;
        LoadDeviceCategoryAsync(false);
    }
    private void UpdateRadarSummary(){if(deviceRadar==null)return;deviceRadar.TotalCount=allDevices.Count;deviceRadar.Counts.Clear();foreach(string category in deviceRadar.Categories){int count=0;foreach(DeviceCandidate d in allDevices)if(d.Category==category||(category=="其他设备"&&IsOtherDevice(d)))count++;deviceRadar.Counts[category]=count;}deviceRadar.RefreshAccessible();deviceRadar.Invalidate();}
    private static int ClampInt(int value,int min,int max)
    { return Math.Max(min,Math.Min(max,value)); }
    // 设备搜索框内布局：空输入时输入区占满清除按钮位置（占位文案
    // 放得下），有输入时收窄 22px 给右侧 ✕ 让位，两者不挤压
    private void LayoutDeviceSearchBox()
    {
        if(deviceSearchHost==null||deviceSearchBox==null)return;
        bool hasText=deviceSearchBox.Text.Length>0;
        if(deviceSearchClear!=null)
            deviceSearchClear.Left=deviceSearchHost.Width-28;
        deviceSearchBox.Width=Math.Max(40,
            deviceSearchHost.Width-(hasText?70:48));
    }
    // 设备搜索焦点描边：与全局搜索同一套微交互过渡
    private void AnimateDeviceSearchBorder(bool focused)
    {
        if(deviceSearchHost==null||deviceSearchHost.IsDisposed)return;
        Color hairline=Design.Hairline(field,fg);
        bool keyboard=A11y.KeyboardMode
            &&Control.MouseButtons==MouseButtons.None;
        Color target=!focused?hairline
            :A11y.HighContrast?SystemColors.Highlight
            :Anim.Blend(hairline,accent,keyboard?0.85:0.35);
        Color from=deviceSearchHost.BorderColor;
        Anim.Stop(ref deviceSearchBorderTimer);
        deviceSearchBorderTimer=Anim.Run(Anim.DurationMicro,delegate(double t)
        {
            if(!deviceSearchHost.IsDisposed)
            {
                deviceSearchHost.BorderColor=
                    Anim.Blend(from,target,Anim.EaseOut(t));
                deviceSearchHost.Invalidate();
            }
        },delegate{deviceSearchBorderTimer=null;});
    }
    // 设备面板宽：按页面外宽预留纵滚条后计算（与 CenterPage 同口径，
    // 不再看 VerticalScroll.Visible 二次扣除）；目标 656 与其它页卡片
    // 对齐，但绝不超过可见宽——极窄时面板收缩，也不冒横滚条
    private void LayoutDevicePage(){if(devicePagePanel==null||categoryCombo==null||deviceScanButton==null||deviceSearchBox==null||radarModeButton==null||tableModeButton==null)return;int avail=pageDevices.Width-SystemInformation.VerticalScrollBarWidth-pageDevices.Padding.Horizontal-devicePagePanel.Margin.Horizontal;int width=Math.Min(Math.Max(656,avail-2),Math.Max(0,avail));int panelHeight=Math.Min(radarMode?620:740,Math.Max(560,pageDevices.Height-pageDevices.Padding.Vertical-8));devicePagePanel.Width=width;
        // 工具栏宽度按当前语言文案实测分配：分类下拉/刷新/雷达/列表
        // 只占文案所需宽，余量全部给搜索框（旧版固定 180/104/88/88
        // 把搜索框挤到 132，德/法/西/日/英占位文案全被截断）。
        // 分类下拉按最长类别名算宽（系统/存储（受保护）等长名选中时
        // 不再只剩省略号；英/德该名仍超工具栏总宽，压到搜索占位
        // 保底后以省略号收尾，菜单里仍是全名）。
        // 刷新按钮按「刷新设备/正在刷新…」较长者算宽，扫描中不跳宽；
        // 窗口变宽时增量也全进搜索框，右边缘恒对齐卡片内边距 18。
        int inner=width-36;
        int longestCategory=0;
        foreach(string categoryKey in categoryKeys)
            longestCategory=Math.Max(longestCategory,
                TextRenderer.MeasureText(I18n.T(categoryKey),
                    categoryCombo.Font).Width);
        int comboWidth=ClampInt(longestCategory+44,146,212);
        int scanTextWidth=Math.Max(
            TextRenderer.MeasureText(I18n.T("刷新设备"),deviceScanButton.Font).Width,
            TextRenderer.MeasureText(I18n.T("正在刷新…"),deviceScanButton.Font).Width);
        int scanWidth=ClampInt(scanTextWidth+18,88,124);
        int modeWidth=ClampInt(Math.Max(
            TextRenderer.MeasureText(I18n.T("雷达"),radarModeButton.Font).Width,
            TextRenderer.MeasureText(I18n.T("列表"),tableModeButton.Font).Width)+24,64,78);
        int searchWidth=inner-32-comboWidth-scanWidth-modeWidth*2;
        // 搜索框保底宽按当前语言占位文案实测（容器开销 48+6 余量）：
        // 不够时依次压模式按钮、刷新按钮、分类下拉的富余内边距，
        // 占位文案不截断优先于最长类别名完整显示
        int searchFloor=ClampInt(TextRenderer.MeasureText(
            I18n.T("搜索设备…"),deviceSearchBox.Font).Width+54,140,178);
        if(searchWidth<searchFloor)
        {
            int shrink=Math.Min(modeWidth-64,(searchFloor-searchWidth+1)/2);
            if(shrink>0){modeWidth-=shrink;searchWidth+=shrink*2;}
        }
        if(searchWidth<searchFloor)
        {
            // 刷新按钮保底同样按两态较长者算，压宽后任一态都不截断
            int scanFloor=Math.Max(80,scanTextWidth+12);
            int shrink=Math.Min(scanWidth-scanFloor,searchFloor-searchWidth);
            if(shrink>0){scanWidth-=shrink;searchWidth+=shrink;}
        }
        if(searchWidth<searchFloor)
        {
            int shrink=Math.Min(comboWidth-140,searchFloor-searchWidth);
            if(shrink>0){comboWidth-=shrink;searchWidth+=shrink;}
        }
        searchWidth=Math.Max(96,searchWidth);
        int toolX=18;
        categoryCombo.SetBounds(toolX,34,comboWidth,34);toolX+=comboWidth+8;
        deviceScanButton.SetBounds(toolX,34,scanWidth,34);toolX+=scanWidth+8;
        if(deviceSearchHost!=null){deviceSearchHost.SetBounds(toolX,34,searchWidth,34);LayoutDeviceSearchBox();}
        toolX+=searchWidth+8;
        int modeLeft=toolX;
        radarModeButton.SetBounds(modeLeft,34,modeWidth,34);tableModeButton.SetBounds(modeLeft+modeWidth+8,34,modeWidth,34);radarModeButton.BackColor=radarMode?accent:field;radarModeButton.FlatAppearance.MouseOverBackColor=radarModeButton.BackColor;radarModeButton.FlatAppearance.MouseDownBackColor=radarModeButton.BackColor;radarModeButton.ForeColor=radarMode?Design.OnColor(accent):fg;radarModeButton.AccessibleDescription=radarMode?I18n.T("当前视图"):"";tableModeButton.AccessibleDescription=radarMode?"":I18n.T("当前视图");tableModeButton.BackColor=radarMode?field:accent;tableModeButton.FlatAppearance.MouseOverBackColor=tableModeButton.BackColor;tableModeButton.FlatAppearance.MouseDownBackColor=tableModeButton.BackColor;tableModeButton.ForeColor=radarMode?fg:Design.OnColor(accent);if(deviceCountLabel!=null)deviceCountLabel.Left=width-18-deviceCountLabel.Width;int viewTop=82;int actionY=panelHeight-52;deviceRadar.SetBounds(18,viewTop,width-36,Math.Max(420,panelHeight-viewTop-20));deviceRadar.Visible=radarMode;int tableHeight=Math.Max(280,actionY-viewTop-12);deviceList.SetBounds(18,viewTop,width-36,tableHeight);deviceList.Visible=!radarMode;int buttonWidth=(width-68)/3;enableDeviceButton.SetBounds(18,actionY,buttonWidth,36);disableDeviceButton.SetBounds(34+buttonWidth,actionY,buttonWidth,36);targetDeviceButton.SetBounds(50+buttonWidth*2,actionY,buttonWidth,36);enableDeviceButton.Visible=!radarMode;disableDeviceButton.Visible=!radarMode;targetDeviceButton.Visible=!radarMode;devicePagePanel.Height=panelHeight;deviceRadar.Invalidate(true);devicePagePanel.Invalidate(true);pageDevices.Invalidate(true);}
    // 异步扫描设备清单：WMI 全量扫描在后台跑，设置窗口打开不卡顿；
    // 15 秒未返回视为超时：恢复按钮并提示失败，迟到结果按代次丢弃不覆盖
    private void LoadDeviceCategoryAsync(bool showError)
    {
        if (deviceScanRunning)
        {
            // 扫描中又收到刷新请求：记待重跑，本轮结束自动再扫，
            // 不让用户的刷新点击被单飞吞掉；任一请求要求报错，
            // 重跑失败就报错（静默同步先到也不能吞掉用户点击的反馈）
            deviceScanPendingRerun = true;
            if (showError) deviceScanPendingShowError = true;
            return;
        }
        deviceScanRunning = true;
        deviceScanFailed = false;
        lastDeviceScanStartTick = Environment.TickCount;
        int generation = ++deviceScanGeneration;
        // 扫描开始时的操作代次：回填类别缓存时校验，扫描
        // 期间完成过设备操作则旧清单不覆盖类别图标状态
        int startOperationGeneration =
            Program.DeviceOperationGeneration;
        string originalText = deviceScanButton == null ? null : deviceScanButton.Text;
        if (deviceScanButton != null)
        {
            deviceScanButton.Enabled = false;
            deviceScanButton.Text = I18n.T("正在刷新…");
        }
        Anim.Stop(ref scanTimeoutTimer);
        System.Windows.Forms.Timer timeout = new System.Windows.Forms.Timer();
        scanTimeoutTimer = timeout;
        timeout.Interval = 15000;
        timeout.Tick += delegate
        {
            timeout.Stop(); timeout.Dispose();
            if (scanTimeoutTimer == timeout) scanTimeoutTimer = null;
            if (generation != deviceScanGeneration) return;
            // 同代次无条件恢复按钮：扫描已在句柄创建前
            // 完成（running 已复位）时也不能留死状态；
            // 待应用的迟到结果一并作废，Shown 不再应用
            if (deviceScanButton != null && !deviceScanButton.IsDisposed)
            {
                deviceScanButton.Enabled = true;
                deviceScanButton.Text = originalText;
            }
            if (!deviceScanRunning && !scanResultPendingApply)
                return;
            scanResultPendingApply = false;
            pendingScanResult = null;
            pendingScanFailure = null;
            deviceScanRunning = false;
            deviceScanGeneration++; // 让在途扫描的迟到结果失效
            deviceScanFailed = true;
            Program.LogWarn("设备清单扫描超时（15 秒），已恢复刷新按钮。");
            if (deviceScanButton != null && !deviceScanButton.IsDisposed)
            {
                deviceScanButton.Enabled = true;
                deviceScanButton.Text = originalText;
            }
            // 首次扫描就超时：列表空状态同步为失败，不留「正在刷新」
            if (!deviceScanDone) LoadDeviceCategory(false);
            SetDeviceCountText(I18n.T("扫描失败，请重试"));
            if (showError && !IsDisposed) MessageBox.Show(
                I18n.T("设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。"),
                I18n.T("设备扫描"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (deviceScanPendingRerun && !IsDisposed)
            {
                deviceScanPendingRerun = false;
                bool rerunShowError = showError || deviceScanPendingShowError;
                deviceScanPendingShowError = false;
                LoadDeviceCategoryAsync(rerunShowError);
            }
        };
        timeout.Start();
        if (!Program.TryQueueWorkItem(delegate
        {
            List<DeviceCandidate> result = null;
            Exception failure = null;
            try { result = Program.ScanAllDevices("全部设备"); }
            catch (Exception ex) { failure = ex; }
            if (IsDisposed)
            {
                if (generation == deviceScanGeneration)
                    deviceScanRunning = false;
                return;
            }
            if (!IsHandleCreated)
            {
                // 句柄未创建（构造期扫描先完成）：存待应用，
                // Shown 补应用；running 保持 true，超时
                // 回调仍可作废迟到结果并恢复按钮
                if (generation == deviceScanGeneration)
                {
                    scanResultPendingApply = true;
                    pendingScanGeneration = generation;
                    pendingScanResult = result;
                    pendingScanFailure = failure;
                    pendingScanShowError = showError;
                    pendingScanOriginalText = originalText;
                    pendingScanOperationGeneration =
                        startOperationGeneration;
                }
                return;
            }
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    ApplyDeviceScanResult(generation, result,
                        failure, showError, originalText,
                        startOperationGeneration);
                }));
            }
            catch
            {
                // 投递失败：句柄竞态销毁等。未 disposed 时
                // 存待应用等 Shown 补应用，不留死状态
                if (generation == deviceScanGeneration
                    && !IsDisposed)
                {
                    scanResultPendingApply = true;
                    pendingScanGeneration = generation;
                    pendingScanResult = result;
                    pendingScanFailure = failure;
                    pendingScanShowError = showError;
                    pendingScanOriginalText = originalText;
                    pendingScanOperationGeneration =
                        startOperationGeneration;
                }
                else if (generation == deviceScanGeneration)
                    deviceScanRunning = false;
            }
        }, "设备清单扫描"))
        {
            timeout.Stop(); timeout.Dispose();
            if (scanTimeoutTimer == timeout) scanTimeoutTimer = null;
            deviceScanRunning = false;
            deviceScanFailed = true;
            if (deviceScanButton != null && !deviceScanButton.IsDisposed)
            {
                deviceScanButton.Enabled = true;
                deviceScanButton.Text = originalText;
            }
            if (!deviceScanDone) LoadDeviceCategory(false);
            SetDeviceCountText(I18n.T("扫描失败，请重试"));
        }
    }

    // 应用扫描结果（UI 线程，BeginInvoke/Shown 补应用共用）：
    // 代次不符（已超时/被新扫描取代）丢弃迟到结果；
    // 无论成败恢复刷新按钮，待重跑请求接着执行
    private void ApplyDeviceScanResult(int generation,
        List<DeviceCandidate> result, Exception failure,
        bool showError, string originalText,
        int startOperationGeneration)
    {
        if (generation != deviceScanGeneration) return;
        Anim.Stop(ref scanTimeoutTimer);
        deviceScanRunning = false;
        if (deviceScanButton != null && !deviceScanButton.IsDisposed)
        {
            deviceScanButton.Enabled = true;
            deviceScanButton.Text = originalText;
        }
        if (failure != null)
        {
            deviceScanFailed = true;
            Program.LogError("设备清单扫描失败：" + failure.Message);
            if (!deviceScanDone) LoadDeviceCategory(false);
            SetDeviceCountText(I18n.T("扫描失败，请重试"));
            if (showError && !IsDisposed) MessageBox.Show(
                I18n.T("设备扫描失败或超时，清单未更新。建议：点“刷新设备”重试，多次失败请查看日志。"),
                I18n.T("设备扫描"), MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        else
        {
            allDevices = result;
            allDevicesOperationGeneration = startOperationGeneration;
            deviceScanDone = true;
            deviceScanFailed = false;
            LoadDeviceCategory(false);
        }
        if (deviceScanPendingRerun && !IsDisposed)
        {
            deviceScanPendingRerun = false;
            bool rerunShowError = showError
                || deviceScanPendingShowError;
            deviceScanPendingShowError = false;
            LoadDeviceCategoryAsync(rerunShowError);
        }
    }

    // 列表 Enter 切换：已启用→禁用、已禁用→启用，均带确认；
    // 受保护/状态未知走 ChangeSelectedDevice 的既有提示
    private void ToggleSelectedDevice()
    {
        DeviceCandidate d=SelectedDevice();
        if(d==null)return;
        ChangeSelectedDevice(d.Code==22);
    }
    // 设为目标触控板：快捷键绑定随目标迁移（新目标已有绑定则
    // 保留其自身绑定，旧绑定留在旧设备上），清触控板缓存并
    // 异步刷新图标/状态，绝不沿用旧目标的状态冒充新目标
    private void SetTargetTouchpad(DeviceCandidate d)
    {
        if (d == null || d.Category != "触控板") return;
        // 原子守卫：取得操作锁并持有到落盘完成，检查与落盘
        // 之间新操作无法启动改目标（旧口径只查一次忙闲，
        // 落盘前操作启动会让计划任务按新配置识别错设备）
        if (!Program.TryBeginConfigMutation())
        {
            MessageBox.Show(I18n.T("操作进行中，请稍候。"), "DevicePilot",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        bool saved = false;
        try
        {
            string oldId = Program.Config.DeviceId;
            bool oldManual = Program.Config.DeviceIdManual;
            string oldBinding, newBinding;
            bool hadOldBinding = Program.Config.TryGetDeviceHotkey(
                oldId, out oldBinding);
            bool hadNewBinding = Program.Config.TryGetDeviceHotkey(
                d.Id, out newBinding);
            if (!String.Equals(oldId, d.Id,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (Program.Config.MoveDeviceHotkey(oldId, d.Id))
                    Program.Log("触控板快捷键绑定已随目标切换迁移到新设备");
                Program.Config.DeviceId = d.Id;
            }
            // 标记为手动指定：该设备日后不可见时保留原选择，不自动改选
            Program.Config.DeviceIdManual = true;
            saved = SaveOrRollback(delegate
            {
                Program.Config.DeviceId = oldId;
                Program.Config.DeviceIdManual = oldManual;
                if (hadOldBinding)
                    Program.Config.SetDeviceHotkey(oldId, oldBinding);
                else Program.Config.RemoveDeviceHotkey(oldId);
                if (!String.Equals(oldId, d.Id,
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (hadNewBinding)
                        Program.Config.SetDeviceHotkey(d.Id, newBinding);
                    else Program.Config.RemoveDeviceHotkey(d.Id);
                }
            });
            // 无论成败都按最终配置重注册并失效缓存；失败时
            // 配置已回滚，注册表与缓存回到原目标
            Program.RefreshDeviceHotkeys();
            Program.InvalidateTouchpadCacheAndRefresh();
        }
        finally { Program.EndConfigMutation(); }
        if (!saved)
        {
            UpdateDeviceHotkeyControls();
            return;
        }
        // 新目标立即按自动化仲裁对齐（鼠标在场/电源规则），
        // 不等下一次插拔边沿才生效；守卫释放后才下发操作
        Program.ApplyAutomationArbitration(true);
        UpdateDeviceHotkeyControls();
        MessageBox.Show(I18n.T("已设为目标触控板。"), "DevicePilot");
    }

    private void ChangeSelectedDevice(bool enabled)
    {
        DeviceCandidate d=SelectedDevice();
        if(d==null){MessageBox.Show(I18n.T("请先选择设备。"),I18n.T("设备管理"));return;}
        if(d.Protected){MessageBox.Show(I18n.T("这是键盘、磁盘或系统关键设备，只能查看，不能禁用。"),I18n.T("设备保护"));return;}
        if(d.Code!=0&&d.Code!=22){MessageBox.Show(String.Format(I18n.T("设备状态未知（ProblemCode={0}），已取消操作。请在设备管理器中检查驱动。"),d.Code),I18n.T("设备管理"),MessageBoxButtons.OK,MessageBoxIcon.Warning);return;}
        if((enabled&&d.Code==0)||(!enabled&&d.Code==22)){MessageBox.Show(I18n.T(enabled?"设备已经处于启用状态。":"设备已经处于禁用状态。"),I18n.T("设备管理"));return;}
        if(!ConfirmDialog.Ask(this,String.Format(I18n.T(enabled?"确定要启用此设备吗？\r\n{0}":"确定要禁用此设备吗？\r\n{0}\r\n禁用后可随时重新启用。"),d.Name),I18n.T("确认设备操作"),!enabled))return;
        // 后台执行，避免 UAC 等待冻结设置窗口；完成后回 UI 线程提示并刷新。
        // 进行中标记让换选中行也不能把启停按钮重新启用（防并发下发）
        deviceOperationInFlight=true;
        UpdateDeviceActionButtons();
        // 目标触控板走 ToggleFromTray 显式目标：与托盘同一权限模式
        // 通道（计划任务免 UAC/严格 UAC），不绕过用户权限设置；
        // 排队/仲裁/历史口径也与托盘一致
        if(d.Category=="触控板"
            &&String.Equals(d.Id,Program.Config.DeviceId,
                StringComparison.OrdinalIgnoreCase))
        {
            Program.ToggleFromTray(enabled,"settings",delegate(bool success){
                if(IsDisposed)return;
                try{BeginInvoke((Action)delegate{
                    deviceOperationInFlight=false;
                    MessageBox.Show(success?I18n.T("操作已完成，设备状态已确认。"):I18n.T("操作失败或已取消。请确认你有管理员权限，且该设备支持开关。"),I18n.T("设备管理"),MessageBoxButtons.OK,success?MessageBoxIcon.Information:MessageBoxIcon.Warning);
                    LoadDeviceCategoryAsync(false);
                    UpdateDeviceActionButtons();
                });}catch{ResetDeviceOperationInFlight();}
            });
            return;
        }
        string deviceName=d.Name, deviceCategory=d.Category;
        bool started=Program.RunDeviceOperationAsync(d.Id,enabled,delegate(int result){
            if(IsDisposed)return;
            try{BeginInvoke((Action)delegate{
                deviceOperationInFlight=false;
                MessageBox.Show(result==0?I18n.T("操作已完成，设备状态已确认。"):I18n.T("操作失败或已取消。请确认你有管理员权限，且该设备支持开关。"),I18n.T("设备管理"),MessageBoxButtons.OK,result==0?MessageBoxIcon.Information:MessageBoxIcon.Warning);
                LoadDeviceCategoryAsync(false);
                UpdateDeviceActionButtons();
            });}catch{ResetDeviceOperationInFlight();}
        },"settings",deviceName,deviceCategory);
        if(!started){deviceOperationInFlight=false;MessageBox.Show(I18n.T("操作进行中，请稍候。"),I18n.T("设备管理"));UpdateDeviceActionButtons();}
    }
    // 设备操作完成回调投递失败（句柄未创建/竞态销毁）：
    // 复位进行中标志并尽量回 UI 线程刷新按钮；句柄未
    // 创建时 Shown 的 UpdateDeviceActionButtons 兜底，
    // 启停按钮不永久禁用
    private void ResetDeviceOperationInFlight()
    {
        deviceOperationInFlight = false;
        try
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke((Action)delegate
                {
                    if (!IsDisposed) UpdateDeviceActionButtons();
                });
        }
        catch { }
    }
    private DeviceCandidate SelectedShortcutDevice(){if(shortcutDeviceCombo==null||shortcutDeviceCombo.SelectedIndex<0||shortcutDeviceCombo.SelectedIndex>=shortcutDevices.Count)return null;return shortcutDevices[shortcutDeviceCombo.SelectedIndex];}
    private bool IsShortcutCategory(string category){return category=="触控板"||category=="鼠标"||category=="麦克风"||category=="扬声器"||category=="摄像头";}
    private void RefreshShortcutDeviceList()
    {
        if (shortcutDeviceCombo == null) return;
        DeviceCandidate previous = SelectedShortcutDevice();
        string previousId = previous != null ? previous.Id
            : restoreShortcutDeviceId;
        bool wasLoading = loading;
        loading = true;
        try
        {
            shortcutDevices.Clear();
            shortcutDeviceCombo.Items.Clear();
            shortcutDeviceCombo.ItemKeys.Clear();
            foreach (DeviceCandidate d in allDevices)
                if (!d.Protected && IsShortcutCategory(d.Category))
                {
                    shortcutDevices.Add(d);
                    shortcutDeviceCombo.Items.Add(d.Name + "  ·  "
                        + I18n.T(d.Category));
                    // 稳定键=设备 ID：菜单延后选择靠它定位，
                    // 清单重填后旧索引不会选到另一台设备
                    shortcutDeviceCombo.ItemKeys.Add(d.Id);
                }
            int selected = 0;
            if (previousId != null)
            {
                int found = shortcutDevices.FindIndex(
                    delegate(DeviceCandidate d)
                    {
                        return String.Equals(d.Id, previousId,
                            StringComparison.OrdinalIgnoreCase);
                    });
                if (found >= 0) selected = found;
            }
            shortcutDeviceCombo.SelectedIndex =
                shortcutDevices.Count == 0 ? -1 : selected;
        }
        finally { loading = wasLoading; }
        if (shortcutDevices.Count > 0) restoreShortcutDeviceId = null;
        shortcutDeviceCombo.RefreshAccessible();
        UpdateDeviceHotkeyControls();
    }
    private void UpdateDeviceActionButtons()
    {
        DeviceCandidate d = SelectedDevice();
        if (d == null || deviceOperationInFlight)
        {
            ApplyButtonState(enableDeviceButton, false, true);
            ApplyButtonState(disableDeviceButton, false, false);
            if (targetDeviceButton != null)
                ApplyButtonState(targetDeviceButton, false, false);
            return;
        }
        bool canOperate = !d.Protected && (d.Code == 0 || d.Code == 22);
        ApplyButtonState(enableDeviceButton, canOperate && d.Code != 0, true);
        ApplyButtonState(disableDeviceButton, canOperate && d.Code != 22, false);
        if (targetDeviceButton != null)
            ApplyButtonState(targetDeviceButton, d.Category == "触控板", false);
    }
    private void UpdateDeviceHotkeyControls()
    {
        if(capturingDeviceHotkey)return; // 录制中不被后台刷新打断
        if(globalHotkeyToggle!=null)globalHotkeyToggle.Enabled=true;
        ClearCaptureFeedback();
        DeviceCandidate d=SelectedShortcutDevice();
        if(d==null)
        {
            deviceHotkeyButton.Text=I18n.T("设置快捷键");ApplyButtonState(deviceHotkeyButton,false,false);ApplyButtonState(deviceHotkeyClearButton,false,false);
            deviceHotkeyEnabled.Enabled=false;deviceHotkeyGlobal.Enabled=false;UpdateHotkeyOverview();return;
        }
        string value;bool has=Program.Config.TryGetDeviceHotkey(d.Id,out value);
        if(has)
        {
            string[] p=value.Split(',');int mods,key;
            deviceHotkeyButton.Text=p.Length>=2&&Int32.TryParse(p[0],out mods)&&Int32.TryParse(p[1],out key)?Program.FormatHotkey(mods,key):I18n.T("设置快捷键");
            ApplyButtonState(deviceHotkeyClearButton,true,false);
            loading=true;
            deviceHotkeyEnabled.Checked=p.Length>=4&&p[3]=="1";
            deviceHotkeyGlobal.Checked=p.Length>=3&&p[2]=="1";
            loading=false;
        }
        else
        {
            deviceHotkeyButton.Text=I18n.T("设置快捷键");ApplyButtonState(deviceHotkeyClearButton,false,false);
            loading=true;deviceHotkeyEnabled.Checked=false;deviceHotkeyGlobal.Checked=true;loading=false;
        }
        ApplyButtonState(deviceHotkeyButton,true,false);
        deviceHotkeyEnabled.Enabled=has;deviceHotkeyGlobal.Enabled=has;
        UpdateHotkeyOverview();
    }
    // 冲突设备显示名（截断防提示行溢出，完整名在一览里可见）
    private string HotkeyConflictName(string deviceId)
    {
        string name = null;
        foreach (DeviceCandidate d in allDevices)
            if (String.Equals(d.Id, deviceId,
                    StringComparison.OrdinalIgnoreCase))
            { name = d.Name; break; }
        return String.IsNullOrEmpty(name) ? I18n.T("未知设备")
            : name.Length > 30 ? name.Substring(0, 29) + "…" : name;
    }

    // 启用/改作用域前查重（与录制评估同一口径）：与已启用绑定
    // 冲突时拒绝变更、开关回弹到原值，不让冲突绑定静默生效。
    // 录制期间两开关已禁用，这里再防御性拒绝录制中调用。
    private void UpdateSelectedDeviceHotkeyOption(bool enabledOption,bool value)
    {
        if (capturingDeviceHotkey) return;
        DeviceCandidate d=SelectedShortcutDevice();string stored;
        if(d==null||!Program.Config.TryGetDeviceHotkey(d.Id,out stored))return;
        string[] p=stored.Split(',');if(p.Length<3)return;
        if(p.Length<4)p=new string[]{p[0],p[1],p[2],"1"};
        bool wasEnabled=p[3]=="1";
        bool wasGlobal=p[2]=="1";
        string[] next=(string[])p.Clone();
        if(enabledOption)next[3]=value?"1":"0";else next[2]=value?"1":"0";
        bool willEnabled=next[3]=="1";
        bool willGlobal=next[2]=="1";
        if(willEnabled&&(!wasEnabled||wasGlobal!=willGlobal))
        {
            int mods,key;
            if(Int32.TryParse(next[0],out mods)
                &&Int32.TryParse(next[1],out key))
            {
                string conflict=Program.FindEnabledHotkeyConflict(
                    d.Id,mods,key);
                if(conflict!=null)
                {
                    loading=true;
                    try
                    {
                        if(enabledOption)
                            deviceHotkeyEnabled.Checked=wasEnabled;
                        else deviceHotkeyGlobal.Checked=wasGlobal;
                    }
                    finally{loading=false;}
                    MessageBox.Show(String.Format(
                        I18n.T("⚠ 与 {0} 的快捷键冲突，请换一个组合键"),
                        HotkeyConflictName(conflict)),
                        "DevicePilot",MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
            }
        }
        if(!Program.Config.SetDeviceHotkey(d.Id,String.Join(",",next)))
        {
            loading=true;
            try
            {
                if(enabledOption)deviceHotkeyEnabled.Checked=wasEnabled;
                else deviceHotkeyGlobal.Checked=wasGlobal;
            }
            finally{loading=false;}
            Program.NotifyConfigSaveFailure();
            return;
        }
        if(!SaveOrRollback(delegate
            {
                Program.Config.SetDeviceHotkey(d.Id,stored);
                loading=true;
                try
                {
                    if(enabledOption)deviceHotkeyEnabled.Checked=wasEnabled;
                    else deviceHotkeyGlobal.Checked=wasGlobal;
                }
                finally{loading=false;}
            }))
        {
            UpdateHotkeyOverview();
            return;
        }
        Program.RefreshDeviceHotkeys();
        UpdateHotkeyOverview();
        // 进入「已启用」或「已启用+全局」状态时的生效反馈：
        // 总开关关/无托盘/注册失败三态区分。原先只在改作用域
        // 时提示，启用一个已是全局的绑定被占用时静默失效。
        bool becameEnabled=willEnabled&&!wasEnabled;
        bool becameGlobal=willEnabled&&willGlobal&&!wasGlobal;
        if(becameEnabled||becameGlobal)
        {
            if(!Program.Config.HotkeyEnabled)
                MessageBox.Show(I18n.T("快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。"),"DevicePilot");
            else if(willGlobal&&!Program.HasTrayHotkeyWindow)
                MessageBox.Show(I18n.T("快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。"),"DevicePilot");
            else if(willGlobal&&!Program.IsDeviceHotkeyRegistered(d.Id))
                MessageBox.Show(I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),"DevicePilot");
        }
    }
    private void ApplyButtonState(Button b,bool available,bool primary){b.Enabled=available;b.BackColor=A11y.HighContrast?(available&&primary?SystemColors.Highlight:SystemColors.Window):available?(primary?accent:field):Anim.Blend(card,field,0.55);b.FlatAppearance.MouseOverBackColor=b.BackColor;b.FlatAppearance.MouseDownBackColor=b.BackColor;b.ForeColor=available?(primary?Design.OnColor(accent):fg):A11y.HighContrast?SystemColors.GrayText:muted;}
    private Panel Section(FlowLayoutPanel page,string heading){CardPanel p=new CardPanel{Width=656,Height=100,CardColor=card,BorderColor=Design.Hairline(card,fg),BackColor=bg,Margin=new Padding(0,0,0,16)};Label h=TextLabel(heading,10.5f,true);h.Location=new Point(18,12);p.Controls.Add(h);page.Controls.Add(p);return p;}
    private Panel PlainSection(FlowLayoutPanel page,int height){CardPanel p=new CardPanel{Width=656,Height=height,CardColor=card,BorderColor=Design.Hairline(card,fg),BackColor=bg,Margin=new Padding(0,0,0,16)};page.Controls.Add(p);return p;}
    internal static void ApplyCorners(Control c,int r){try{using(GraphicsPath gp=CardPanel.RoundedPath(new Rectangle(0,0,c.Width-1,c.Height-1),r)){Region old=c.Region;c.Region=new Region(gp);if(old!=null)old.Dispose();}}catch{}}
    private Label TextLabel(string t,float size,bool bold){Font font=Design.UiFont(size,bold);Size measured=TextRenderer.MeasureText(t,font,new Size(2000,2000),TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding);return new Label{UseMnemonic=false,Text=t,Font=font,ForeColor=fg,BackColor=Color.Transparent,AutoSize=false,Width=measured.Width+12,Height=measured.Height+10,TextAlign=ContentAlignment.MiddleLeft};}
    private Label AddCaption(Control p,string t,int x,int y,bool secondary=false,bool bold=false){Label l=TextLabel(t,secondary?8.5f:9.5f,bold);l.ForeColor=secondary?muted:fg;l.Location=new Point(x,y);p.Controls.Add(l);return l;}
    private Button ActionButton(string text,bool primary){Button b=new Button{Text=text,AutoEllipsis=true,FlatStyle=FlatStyle.Flat,FlatAppearance={BorderSize=0,MouseOverBackColor=primary?accent:field,MouseDownBackColor=primary?accent:field},BackColor=primary?accent:field,ForeColor=primary?Design.OnColor(accent):fg,Font=Design.UiFont(9f,false),Cursor=Cursors.Hand};HoverFx.Attach(b,Design.RadiusControl,accent);b.SizeChanged+=delegate{ApplyCorners(b,Design.RadiusControl);};b.Paint+=delegate(object s,PaintEventArgs e){if(b.Enabled)return;using(SolidBrush fill=new SolidBrush(b.BackColor))e.Graphics.FillRectangle(fill,b.ClientRectangle);TextRenderer.DrawText(e.Graphics,b.Text,b.Font,b.ClientRectangle,A11y.HighContrast?SystemColors.GrayText:muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);};return b;}
    private DarkCombo Choice(Control p,int x,int y,string label,string[] items,int selected){DarkCombo c=new DarkCombo{Left=x,Top=y,Width=278,Height=34,Font=Font,ForeColor=fg,FieldColor=field,MenuColor=card,HoverColor=ActiveNavColor(),AccentColor=accent,AccessibleLabel=label};c.AddItems(items);bool wasLoading=loading;loading=true;c.SelectedIndex=selected;loading=wasLoading;p.Controls.Add(c);return c;}
    private ToggleSwitch AddSwitch(Control p,string text,int y,bool value,Action<bool> change)
    { return AddSwitch(p,text,text,y,value,change); }
    private ToggleSwitch AddSwitch(Control p,string text,string accessibleLabel,int y,bool value,Action<bool> change)
    {
        // 开关右边缘 592+46=638，与右侧下拉框右边缘对齐
        ToggleSwitch toggle=new ToggleSwitch{Left=592,Top=y+1,Width=46,Height=26,Checked=value,AccentColor=accent,OffColor=muted};
        Label label=TextLabel(text,9,false);label.Location=new Point(18,y+3);label.Cursor=Cursors.Hand;
        label.Click+=delegate{if(toggle.Enabled)toggle.Checked=!toggle.Checked;};
        // 开关禁用时左侧标签同步变 muted
        toggle.EnabledChanged+=delegate{label.ForeColor=toggle.Enabled?fg:muted;};
        toggle.CheckedChanged+=delegate{if(!loading)change(toggle.Checked);};
        A11y.NameSwitch(toggle,accessibleLabel);
        label.TabStop=false;
        p.Controls.Add(label);p.Controls.Add(toggle);return toggle;
    }
    private void AddDivider(Control p,int y){Panel d=new Panel{Left=18,Top=y,Width=620,Height=1,BackColor=Design.Hairline(card,fg)};p.Controls.Add(d);}
    // 触控板状态文字颜色过渡：状态变化时从当前颜色 180ms ease-out
    // 过渡到新状态色；首次显示/减少动画/颜色未变时直接到位。
    private void AnimateTouchpadStatusColor(Color target)
    {
        if (touchpadStatusLabel == null) return;
        Anim.Stop(ref statusAnimTimer);
        if (!statusColorReady || Anim.ReducedMotion
            || !touchpadStatusLabel.IsHandleCreated
            || touchpadStatusLabel.ForeColor == target)
        {
            statusColorReady = true;
            touchpadStatusLabel.ForeColor = target;
            return;
        }
        Color from = touchpadStatusLabel.ForeColor;
        statusAnimTimer = Anim.Run(Anim.DurationStatus, delegate(double t)
        {
            if (!touchpadStatusLabel.IsDisposed)
                touchpadStatusLabel.ForeColor = Anim.Blend(from, target, Anim.EaseOut(t));
        }, delegate
        {
            statusAnimTimer = null;
            if (!touchpadStatusLabel.IsDisposed)
                touchpadStatusLabel.ForeColor = target;
        });
    }
    // 主题色按钮样式随配置同步：跟随系统降为 field 样式（不抢
    // 主按钮视觉），自定义时用主题色底；两种都显示当前色块
    private void SyncAccentColorButton()
    {
        if (accentColorButton == null) return;
        accentCustomMode = Program.Config.AccentMode == "custom";
        accentColorButton.BackColor = accentCustomMode ? accent : field;
        accentColorButton.FlatAppearance.MouseOverBackColor =
            accentColorButton.BackColor;
        accentColorButton.FlatAppearance.MouseDownBackColor =
            accentColorButton.BackColor;
        accentColorButton.FlatAppearance.BorderColor =
            Design.Hairline(accentColorButton.BackColor, fg);
        accentColorButton.ForeColor = accentCustomMode
            ? Design.OnColor(accent) : fg;
        accentColorButton.AccessibleDescription = Program.Config.AccentHex;
        accentColorButton.Invalidate();
    }
    // 电池行可用性随电池有无同步（构造与 RefreshState 共用）：
    // 无电池时下拉禁用+标签变灰+说明行显示，已保存规则保留
    private void SyncPowerBatteryRow(bool hasBattery)
    {
        if (powerBatteryCombo == null) return;
        powerBatteryCombo.Enabled = hasBattery;
        powerBatteryCombo.ForeColor = hasBattery ? fg : muted;
        powerBatteryCombo.AccessibleDescription = hasBattery ? ""
            : I18n.T("未检测到电池，此项不可用。");
        if (powerBatteryCaption != null)
            powerBatteryCaption.ForeColor = hasBattery ? fg : muted;
        if (powerBatteryNote != null)
            powerBatteryNote.Visible = !hasBattery;
        if (powerSceneCard != null)
            powerSceneCard.Height = hasBattery ? 142 : 170;
    }
    // 触控板状态渲染（UI 线程）：code=-2 尚未查到显示检测中，
    // -1 未识别，其余按状态文案；fromQuery 时未识别触发一次
    // 后台补齐缓存后重查（与旧同步口径一致）
    private void ApplyTouchpadStatusCode(int code, bool fromQuery)
    {
        if (touchpadStatusLabel == null) return;
        touchpadStatusLabel.Text = code == -2
            ? I18n.T("触控板状态：检测中")
            : code == -1
                ? I18n.T("未识别到触控板") : Program.UiStateText(code);
        touchpadStatusLabel.AccessibleName = String.Format(
            I18n.T("触控板状态：{0}"), touchpadStatusLabel.Text);
        bool lightCard = (0.299 * card.R + 0.587 * card.G
            + 0.114 * card.B) > 170;
        AnimateTouchpadStatusColor(A11y.HighContrast ? fg
            : code == 0 ? (lightCard ? Color.FromArgb(27, 122, 67)
                : Color.FromArgb(49, 170, 105))
            : code == 22 ? (lightCard ? Color.FromArgb(166, 94, 0)
                : Color.FromArgb(218, 163, 78))
            : muted);
        if (touchpadToggleButton != null)
        {
            bool operable = code == 0 || code == 22;
            touchpadToggleButton.Text = I18n.T(code == -1
                ? "未识别到触控板" : code == 22 ? "开启触控板"
                : code == 0 ? "关闭触控板" : "切换触控板");
            ApplyButtonState(touchpadToggleButton, operable, true);
        }
        // 提示行随状态切换：正常时说托盘开关方式与恢复入口，
        // 未识别/未知时给可操作指引，检测中不预设结论
        if (touchpadStatusHint != null)
        {
            touchpadStatusHint.Text = code == -2 ? ""
                : code == -1
                    ? I18n.T("可在“设备”页选中设备后点“设为目标触控板”，或在设备管理器中检查驱动。")
                    : code == 0 || code == 22
                        ? !Program.Config.ShowTrayIcon
                            ? I18n.T("托盘图标已隐藏，可在“托盘与快捷键”页重新显示。")
                            : String.Format(I18n.T(
                                "也可以用{0}单击托盘图标开关触控板；右键图标可恢复全部设备。"),
                                I18n.T(Program.Config.ClickButton == "left"
                                    ? "鼠标左键" : "鼠标中键"))
                        : I18n.T("状态未知时，可右键托盘图标重新扫描，或在设备管理器中检查驱动。");
            touchpadStatusHint.AccessibleName = touchpadStatusHint.Text;
            // 提示行高度按实测换行高自适应：英/德/法/西长文案
            // 单行放不下 620 宽，固定 20 高会把换行的第二行裁掉；
            // 撑高提示行与状态卡（下方卡片由 FlowLayout 自动重排），
            // 短文案恢复一行高/卡高 112，不留空档
            int hintHeight = TextRenderer.MeasureText(
                "提示Ag", touchpadStatusHint.Font).Height + 8;
            if (!String.IsNullOrEmpty(touchpadStatusHint.Text))
            {
                Size hintMeasured = TextRenderer.MeasureText(
                    touchpadStatusHint.Text, touchpadStatusHint.Font,
                    new Size(touchpadStatusHint.Width, 0),
                    TextFormatFlags.WordBreak
                        | TextFormatFlags.NoPrefix);
                hintHeight = Math.Max(hintHeight, hintMeasured.Height + 8);
            }
            if (touchpadStatusHint.Height != hintHeight)
                touchpadStatusHint.Height = hintHeight;
            Control statusCard = touchpadStatusHint.Parent;
            if (statusCard != null)
            {
                int cardHeight = touchpadStatusHint.Top + hintHeight + 16;
                if (statusCard.Height != cardHeight)
                    statusCard.Height = cardHeight;
            }
            if (touchpadToggleButton != null)
                touchpadToggleButton.AccessibleDescription =
                    code == 0 || code == 22
                        ? "" : touchpadStatusHint.Text;
        }
        // 设备页里目标触控板行状态同步对齐，不等整表重扫
        if (code != -1 && code != -2
            && !String.IsNullOrEmpty(Program.Config.DeviceId))
        {
            foreach (DeviceCandidate d in allDevices)
                if (String.Equals(d.Id, Program.Config.DeviceId,
                        StringComparison.OrdinalIgnoreCase)
                    && d.Code != code)
                {
                    d.Code = code;
                    if (deviceList != null) deviceList.Invalidate();
                    UpdateDeviceActionButtons();
                    break;
                }
        }
        if (fromQuery && code == -1 && !touchpadCacheTried)
        {
            touchpadCacheTried = true;
            Program.EnsureTouchpadCacheAsync(
                delegate { RefreshState(); });
        }
    }

    // 后台查询触控板状态码并投递回 UI 应用：单飞，查询中
    // 又收到刷新只记待重跑，完成后按最新状态再查一次；
    // 句柄未创建（构造期）记待重跑，Shown 时补查不丢弃
    private void QueueTouchpadStatusQuery()
    {
        if (touchpadStatusLabel == null || IsDisposed) return;
        if (!IsHandleCreated)
        {
            touchpadStatusQueryPending = true;
            return;
        }
        if (touchpadStatusQueryRunning)
        {
            touchpadStatusQueryPending = true;
            return;
        }
        touchpadStatusQueryRunning = true;
        touchpadStatusQueryPending = false;
        if (!Program.TryQueueWorkItem(delegate
        {
            int code = Program.CurrentTouchpadCode();
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    touchpadStatusQueryRunning = false;
                    if (IsDisposed) return;
                    touchpadStatusCode = code;
                    ApplyTouchpadStatusCode(code, true);
                    if (touchpadStatusQueryPending)
                    {
                        touchpadStatusQueryPending = false;
                        QueueTouchpadStatusQuery();
                    }
                }));
            }
            catch
            {
                // 投递失败（关窗竞态）：复位单飞，下次打开
                // 设置时 RefreshState 会重新查询
                touchpadStatusQueryRunning = false;
            }
        }, "设置页触控板状态查询"))
        {
            touchpadStatusQueryRunning = false;
            touchpadStatusQueryPending = false;
        }
    }

    // 全控件状态同步：配置/外部状态变化（托盘操作、自动化、导入、
    // 第二实例打开）后开着的设置窗实时对齐。程序化赋值全程
    // loading 守卫，不回写配置、不触发重建；主题/语言与构造时
    // 不一致说明配置被外部改过，排队重建整窗（保留页码等状态）。
    public void RefreshState()
    {
        if (globalHotkeyToggle == null) return;
        if (touchpadStatusLabel != null)
        {
            // 状态查询走后台：CurrentTouchpadCode 是同步 WMI
            // 查询，旧口径在 UI 线程执行，WMI 慢/卡时设置窗
            // 冻结。先按上次已知状态渲染，再后台查询投递回来
            ApplyTouchpadStatusCode(touchpadStatusCode, false);
            QueueTouchpadStatusQuery();
        }
        bool wasLoading = loading;
        loading = true;
        try
        {
            globalHotkeyToggle.Checked = Program.Config.HotkeyEnabled;
            ToggleSwitch traySwitch;
            if (trayIconSwitches.TryGetValue("触控板", out traySwitch))
                traySwitch.Checked = Program.Config.ShowTrayIcon;
            if (trayIconSwitches.TryGetValue("鼠标", out traySwitch))
                traySwitch.Checked = Program.Config.ShowMouseTrayIcon;
            if (trayIconSwitches.TryGetValue("麦克风", out traySwitch))
                traySwitch.Checked = Program.Config.ShowMicrophoneTrayIcon;
            if (trayIconSwitches.TryGetValue("扬声器", out traySwitch))
                traySwitch.Checked = Program.Config.ShowSpeakerTrayIcon;
            if (trayIconSwitches.TryGetValue("摄像头", out traySwitch))
                traySwitch.Checked = Program.Config.ShowCameraTrayIcon;
            if (startupCombo != null) startupCombo.SelectedIndex =
                Program.Config.StartupState == "enable" ? 1
                : Program.Config.StartupState == "disable" ? 2 : 0;
            if (permissionCombo != null) permissionCombo.SelectedIndex =
                Program.Config.PermissionMode == "uac" ? 1 : 0;
            if (clickCombo != null) clickCombo.SelectedIndex =
                Program.Config.ClickButton == "left" ? 1 : 0;
            if (powerPluggedCombo != null) powerPluggedCombo.SelectedIndex =
                Program.Config.PowerPluggedTouchpad == "enable" ? 1
                : Program.Config.PowerPluggedTouchpad == "disable" ? 2 : 0;
            if (powerBatteryCombo != null) powerBatteryCombo.SelectedIndex =
                Program.Config.PowerBatteryTouchpad == "enable" ? 1
                : Program.Config.PowerBatteryTouchpad == "disable" ? 2 : 0;
            if (autostartSwitch != null)
                autostartSwitch.Checked = Program.IsAutostartEnabled();
            if (autoMouseSwitch != null)
                autoMouseSwitch.Checked = Program.Config.AutoDisableWithMouse;
            if (themeCombo != null) themeCombo.SelectedIndex =
                Program.Config.Theme == "light" ? 1
                : Program.Config.Theme == "dark" ? 2 : 0;
            if (accentModeCombo != null) accentModeCombo.SelectedIndex =
                Program.Config.AccentMode == "custom" ? 1 : 0;
            if (languageCombo != null) languageCombo.SelectedIndex =
                LanguageIndex(Program.Config.Language);
        }
        finally { loading = wasLoading; }
        SyncAccentColorButton();
        SyncPowerBatteryRow(Program.HasSystemBattery());
        UpdateHistoryCard();
        if (!capturingDeviceHotkey) UpdateDeviceHotkeyControls();
        if (currentPage == pageDevices) SyncDeviceListIfStale();
        // 主题/语言被外部改动（导入之外的路径/系统强调色变化）：
        // 整窗重建对齐，状态保留走 ReopenSettings
        if (IsHandleCreated && Visible && !themeRebuildQueued
            && (I18n.Current != constructedLanguage
                || PaletteKey(ThemePalette.Resolve()) != constructedPaletteKey))
        {
            themeRebuildQueued = true;
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    themeRebuildQueued = false;
                    if (!IsDisposed) ReopenSettings();
                }));
            }
            catch { themeRebuildQueued = false; }
        }
    }
    // 设置窗口内按键优先级（高到低）：录制捕获 > 已启用设备
    // 快捷键（全局已注册时吞掉窗口按键、只让 WM_HOTKEY 触发，
    // 本地作用域在此直接触发）> Ctrl+1..5/Alt+1..5 切页、
    // Ctrl+F 搜索、Esc 分级（收下拉>清搜索词>关窗）。
    // 内置组合一律要求修饰键精确匹配（Win+Ctrl+1、Ctrl+Shift+F
    // 不误触内置功能，留给设备绑定/控件本身）。
    protected override bool ProcessKeyPreview(ref Message m)
    {
        if (m.Msg != 0x0100 && m.Msg != 0x0104)
            return base.ProcessKeyPreview(ref m);
        Keys key = (Keys)m.WParam.ToInt32();
        // 快捷键录制最优先：录制中所有按键（含 Esc/Ctrl+数字）
        // 都归录制，Esc 取消录制不关窗
        if (capturingDeviceHotkey)
            return CaptureDeviceHotkey(key, Control.ModifierKeys);
        // Tab/方向键等导航键记键盘模式，焦点环随之出现
        if (key == Keys.Tab || key == Keys.Up || key == Keys.Down
            || key == Keys.Left || key == Keys.Right || key == Keys.Space
            || key == Keys.Enter || key == Keys.Home || key == Keys.End
            || key == Keys.PageUp || key == Keys.PageDown)
            A11y.NoteKeyboard();
        int mods = CaptureModifierBits(Control.ModifierKeys);
        // 设备快捷键仲裁：与内置组合同键时设备绑定优先。
        // 全局绑定已注册时 WM_HOTKEY 会另行送达，这里只吞窗口
        // 按键防切页/搜索与设备切换双触发；全局绑定未注册
        // （被占用/独立设置进程）时不吞，内置功能照常可用。
        if (mods != 0 && Program.Config.HotkeyEnabled)
        {
            string boundId; bool boundGlobal;
            if (Program.TryFindEnabledHotkey(mods, (int)key,
                    out boundId, out boundGlobal))
            {
                if (boundGlobal)
                {
                    if (Program.IsDeviceHotkeyRegistered(boundId))
                        return true;
                }
                else
                {
                    TryTriggerLocalHotkey((int)key, boundId);
                    return true; // 触发或按住重复都吞掉，不连发
                }
            }
        }
        // Ctrl+1..5 / Alt+1..5 切页（小键盘数字同样）；焦点
        // 移到目标页导航按钮，键盘环可见、Tab 接着进页面
        int digit = key >= Keys.D1 && key <= Keys.D5
                ? (int)key - (int)Keys.D1
            : key >= Keys.NumPad1 && key <= Keys.NumPad5
                ? (int)key - (int)Keys.NumPad1 : -1;
        if (digit >= 0 && (mods == 2 || mods == 1)
            && navButtons != null && digit < navButtons.Length)
        {
            A11y.NoteKeyboard();
            FlowLayoutPanel[] pages = new FlowLayoutPanel[]
                { pageGeneral, pageDevices, pageAppearance, pageTray, pageAbout };
            ShowPage(pages[digit], pageTitleLabel,
                navButtons[digit], settingsSidebar);
            if (digit == 1) LayoutDevicePage();
            navButtons[digit].Focus();
            return true;
        }
        // Ctrl+F 聚焦全局搜索框并全选已有关键词（设置窗口内）
        if (key == Keys.F && mods == 2
            && globalSearchBox != null && !globalSearchBox.IsDisposed)
        {
            globalSearchBox.Focus();
            globalSearchBox.SelectAll();
            if (globalSearchBox.Text.Trim().Length > 0)
                UpdateSearchResults();
            return true;
        }
        // Esc 分级消费：搜索下拉开着先收下拉；搜索框有词先清词；
        // 其余关设置窗。带修饰键的 Esc 是组合键，不在此消费。
        if (key == Keys.Escape && mods == 0)
        {
            if (searchResults != null && searchResults.Visible)
            {
                if (globalSearchBox != null) globalSearchBox.Text = "";
                HideSearchResults();
                return true;
            }
            if (deviceSearchBox != null && deviceSearchBox.Focused
                && deviceSearchBox.Text.Length > 0)
            {
                deviceSearchBox.Text = "";
                return true;
            }
            if (globalSearchBox != null && globalSearchBox.Focused
                && globalSearchBox.Text.Length > 0)
            {
                globalSearchBox.Text = "";
                HideSearchResults();
                return true;
            }
            Close();
            return true;
        }
        return base.ProcessKeyPreview(ref m);
    }

    // 本地（仅设置窗口内）热键触发：按住主键期间的自动重复
    // 一律吞掉不连发（与全局 MOD_NOREPEAT 同口径），松开主键
    // 后下一次按下才再触发；快速连按（松开再按）每次都算，
    // 不用时间窗误杀奇偶。返回是否实际触发。
    private int heldLocalHotkeyKey;
    private bool TryTriggerLocalHotkey(int key, string deviceId)
    {
        if (heldLocalHotkeyKey == key) return false;
        heldLocalHotkeyKey = key;
        Program.HandleDeviceHotkey(deviceId);
        return true;
    }
    private void OnCaptureKeyUp(object sender, KeyEventArgs e)
    {
        if ((int)e.KeyCode == heldLocalHotkeyKey)
            heldLocalHotkeyKey = 0;
    }
    // 快捷键录制（触控板与每设备共用同一捕获路径）：
    // 按下组合键瞬间实时检测并在提示行反馈——与已有绑定同作用域冲突、
    // 系统保留组合、被其它程序占用都立即橙色提示，可用绿色提示；
    // 确认前（Enter 或再点录制按钮）不保存，Esc 取消，
    // 只按修饰键时等待主键。查重口径与保存时一致（不分作用域、
    // 只算已启用的其它设备绑定）；录制中可切换作用域并立即重检。
    private bool CaptureDeviceHotkey(Keys key,Keys pressed)
    {
        if(key==Keys.Escape&&CaptureModifierBits(pressed)==0){capturingDeviceHotkey=false;captureDeviceId=null;Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();return true;}
        if(key==Keys.ControlKey||key==Keys.LControlKey||key==Keys.RControlKey||key==Keys.Menu||key==Keys.LMenu||key==Keys.RMenu||key==Keys.ShiftKey||key==Keys.LShiftKey||key==Keys.RShiftKey||key==Keys.LWin||key==Keys.RWin)
        {
            // 新一轮尝试：清待确认组合，按钮显示已按下的修饰键等待主键
            pendingHotkeyModifiers=0;pendingHotkeyKey=0;pendingHotkeyAvailable=false;
            int mods=CaptureModifierBits(pressed);
            if(key==Keys.ControlKey||key==Keys.LControlKey||key==Keys.RControlKey)mods|=2;
            if(key==Keys.Menu||key==Keys.LMenu||key==Keys.RMenu)mods|=1;
            if(key==Keys.ShiftKey||key==Keys.LShiftKey||key==Keys.RShiftKey)mods|=4;
            if(key==Keys.LWin||key==Keys.RWin)mods|=8;
            deviceHotkeyButton.Text=FormatModifierPrefix(mods)+"…";
            SetCaptureHint(I18n.T("等待主键…（Esc 取消）"),0);
            return true;
        }
        int modifiers=CaptureModifierBits(pressed);
        if(modifiers==0)
        {
            // Enter 确认待确认组合（冲突时无效，提示保留）；其它普通键提示需修饰键
            if(key==Keys.Enter&&pendingHotkeyKey!=0)
            {
                if(pendingHotkeyAvailable)ConfirmCapturedHotkey();
                return true;
            }
            pendingHotkeyModifiers=0;pendingHotkeyKey=0;pendingHotkeyAvailable=false;
            deviceHotkeyButton.Text=Program.FormatHotkey(0,(int)key);
            SetCaptureHint(I18n.T("请同时按住 Ctrl、Alt、Shift 或 Win，再按主键"),1);
            return true;
        }
        if(!AppConfig.IsValidHotkeyKey((int)key))
        {
            pendingHotkeyModifiers=0;pendingHotkeyKey=0;pendingHotkeyAvailable=false;
            SetCaptureHint(I18n.T("⚠ 这个按键不能用作快捷键主键，请换一个组合键"),1);
            return true;
        }
        // 按住不放的重复 keydown 不重复检测/动画
        if(pendingHotkeyModifiers==modifiers&&pendingHotkeyKey==(int)key)return true;
        pendingHotkeyModifiers=modifiers;pendingHotkeyKey=(int)key;
        deviceHotkeyButton.Text=Program.FormatHotkey(modifiers,(int)key);
        EvaluatePendingHotkey();
        return true;
    }
    private int CaptureModifierBits(Keys pressed)
    {
        int modifiers=0;
        if((pressed&Keys.Control)==Keys.Control)modifiers|=2;
        if((pressed&Keys.Alt)==Keys.Alt)modifiers|=1;
        if((pressed&Keys.Shift)==Keys.Shift)modifiers|=4;
        if((GetKeyState(0x5B)&0x8000)!=0||(GetKeyState(0x5C)&0x8000)!=0)modifiers|=8;
        return modifiers;
    }
    private static string FormatModifierPrefix(int modifiers)
    {
        StringBuilder text=new StringBuilder();
        if((modifiers&2)!=0)text.Append("Ctrl+");
        if((modifiers&1)!=0)text.Append("Alt+");
        if((modifiers&4)!=0)text.Append("Shift+");
        if((modifiers&8)!=0)text.Append("Win+");
        return text.ToString();
    }
    // 实时评估待确认组合键并更新提示（按下瞬间调用，确认前可见）
    private void EvaluatePendingHotkey()
    {
        if(pendingHotkeyKey==0)return;
        string combo=Program.FormatHotkey(pendingHotkeyModifiers,pendingHotkeyKey);
        string existingBinding;
        if(!Program.Config.TryGetDeviceHotkey(captureDeviceId,out existingBinding)
            &&Program.Config.SnapshotDeviceHotkeys().Count>=64)
        {
            pendingHotkeyAvailable=false;
            SetCaptureHint(I18n.T("⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。"),1);
            return;
        }
        if(Program.IsSystemReservedHotkey(pendingHotkeyModifiers,pendingHotkeyKey))
        {
            pendingHotkeyAvailable=false;
            SetCaptureHint(String.Format(I18n.T("⚠ {0} 为系统保留组合键，无法注册"),combo),1);
            return;
        }
        // 与已有绑定查重：已启用、其它设备，不分作用域——全局与
        // 仅设置窗口内同组合在设置窗打开时会双触发两个设备
        string newScope=deviceHotkeyGlobal.Checked?"1":"0";
        string conflictId=Program.FindEnabledHotkeyConflict(
            captureDeviceId,pendingHotkeyModifiers,pendingHotkeyKey);
        if(conflictId!=null)
        {
            pendingHotkeyAvailable=false;
            SetCaptureHint(String.Format(I18n.T("⚠ 与 {0} 的快捷键冲突，请换一个组合键"),
                HotkeyConflictName(conflictId)),1);
            return;
        }
        // 全局作用域再试注册，实时发现被其它程序占用的组合
        // （录制期间自身全局快捷键已挂起，不会误报；仅设置窗口内不试）
        if(newScope=="1"&&!Program.CanRegisterHotkey(
                pendingHotkeyModifiers,pendingHotkeyKey,Handle))
        {
            pendingHotkeyAvailable=false;
            SetCaptureHint(String.Format(I18n.T("⚠ {0} 已被其他程序占用，请换一个组合键"),combo),1);
            return;
        }
        pendingHotkeyAvailable=true;
        SetCaptureHint(String.Format(I18n.T("✓ {0} 可用，按 Enter 确认（Esc 取消）"),combo),2);
    }
    // 确认保存待确认组合键：保存前按同一口径复检，变冲突则留在录制状态
    private void ConfirmCapturedHotkey()
    {
        if(pendingHotkeyKey==0)return;
        EvaluatePendingHotkey();
        if(!pendingHotkeyAvailable)return;
        string targetId=captureDeviceId;
        int modifiers=pendingHotkeyModifiers,key=pendingHotkeyKey;
        capturingDeviceHotkey=false;captureDeviceId=null;
        if(String.IsNullOrEmpty(targetId)){Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();return;}
        bool globalScope=deviceHotkeyGlobal.Checked;
        string oldBinding;
        bool hadBinding=Program.Config.TryGetDeviceHotkey(
            targetId,out oldBinding);
        if(!Program.Config.SetDeviceHotkey(targetId,modifiers+","+key+","+(globalScope?"1":"0")+",1"))
        {
            Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();
            MessageBox.Show(I18n.T("⚠ 快捷键已达上限（64 个）。请先清空一个设备的快捷键，再设置新的。"),"DevicePilot",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        if(!SaveOrRollback(delegate
            {
                // 保存失败恢复原绑定（或删掉新绑定），下方
                // EndDeviceHotkeyCapture 按恢复后的配置重注册
                if(hadBinding)
                    Program.Config.SetDeviceHotkey(targetId,oldBinding);
                else Program.Config.RemoveDeviceHotkey(targetId);
            }))
        {
            Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();
            return;
        }
        Program.EndDeviceHotkeyCapture();UpdateDeviceHotkeyControls();
        // 保存后生效状态反馈三态区分：总开关关（已保存待开启）、
        // 无托盘进程（已保存待注册）、被其它程序占用（注册失败），
        // 不误报冲突也不假报已生效
        if(!Program.Config.HotkeyEnabled)
            MessageBox.Show(I18n.T("快捷键已保存，但快捷键总开关已关闭；开启总开关后生效。"),"DevicePilot");
        else if(globalScope&&!Program.HasTrayHotkeyWindow)
            MessageBox.Show(I18n.T("快捷键已保存。当前没有托盘进程，启动托盘程序后将自动注册生效。"),"DevicePilot");
        else if(globalScope&&!Program.IsDeviceHotkeyRegistered(targetId))
            MessageBox.Show(I18n.T("快捷键注册失败，可能已被其他程序占用。建议：换一个组合键再试。"),"DevicePilot");
    }
    // 提示行与录制按钮同步变色：0=等待（muted）1=冲突/保留（橙）2=可用（绿），
    // 微交互档 140ms 颜色过渡走 Anim 引擎（从当前色续接），减少动画时直接到位
    private void SetCaptureHint(string text,int kind)
    {
        if(deviceHotkeyHint==null)return;
        string feedbackKey=kind+"|"+text;
        if(feedbackKey==captureFeedbackKey)return;
        captureFeedbackKey=feedbackKey;
        bool lightCard=(0.299*card.R+0.587*card.G+0.114*card.B)>170;
        Color orange=A11y.HighContrast?fg:lightCard?Color.FromArgb(166,94,0):Color.FromArgb(218,163,78);
        Color green=A11y.HighContrast?fg:lightCard?Color.FromArgb(27,122,67):Color.FromArgb(49,170,105);
        Color hintColor=kind==1?orange:kind==2?green:muted;
        Color buttonBack=A11y.HighContrast?field:kind==0?field:Anim.Blend(card,hintColor,0.18);
        Color buttonFore=kind==0?fg:hintColor;
        deviceHotkeyHint.Text=text;
        Color hintFrom=deviceHotkeyHint.ForeColor;
        Color backFrom=deviceHotkeyButton.BackColor;
        Color foreFrom=deviceHotkeyButton.ForeColor;
        Anim.Stop(ref captureAnimTimer);
        captureAnimTimer=Anim.Run(Anim.DurationMicro,delegate(double t)
        {
            double e=Anim.EaseOut(t);
            if(!deviceHotkeyHint.IsDisposed)deviceHotkeyHint.ForeColor=Anim.Blend(hintFrom,hintColor,e);
            if(!deviceHotkeyButton.IsDisposed)
            {
                Color back=Anim.Blend(backFrom,buttonBack,e);
                deviceHotkeyButton.BackColor=back;
                deviceHotkeyButton.FlatAppearance.MouseOverBackColor=back;
                deviceHotkeyButton.FlatAppearance.MouseDownBackColor=back;
                deviceHotkeyButton.ForeColor=Anim.Blend(foreFrom,buttonFore,e);
            }
        },delegate{captureAnimTimer=null;});
    }
    // 清录制提示与待确认状态（取消/确认/切换设备/失焦后收尾）
    private void ClearCaptureFeedback()
    {
        pendingHotkeyModifiers=0;pendingHotkeyKey=0;pendingHotkeyAvailable=false;
        captureFeedbackKey=null;
        Anim.Stop(ref captureAnimTimer);
        if(deviceHotkeyHint!=null){deviceHotkeyHint.Text="";deviceHotkeyHint.ForeColor=muted;}
    }
    private void OnCaptureKeyDown(object sender,KeyEventArgs e){
        A11y.NoteKeyboard();
        if(capturingDeviceHotkey){e.Handled=true;e.SuppressKeyPress=true;CaptureDeviceHotkey(e.KeyCode,Control.ModifierKeys);return;}
        HandleLocalDeviceHotkey(e);
    }
    // KeyDown 兜底（正常路径已在 ProcessKeyPreview 仲裁消费，
    // 这里防个别控件吞预览时本地热键失效）：同一口径——总开关、
    // 已启用本地绑定、按住防重复；全局绑定不在此触发（WM_HOTKEY）
    private void HandleLocalDeviceHotkey(KeyEventArgs e)
    {
        if (!Program.Config.HotkeyEnabled) return;
        int mods = CaptureModifierBits(Control.ModifierKeys);
        if (mods == 0) return;
        string boundId; bool boundGlobal;
        if (!Program.TryFindEnabledHotkey(mods, (int)e.KeyCode,
                out boundId, out boundGlobal) || boundGlobal) return;
        e.Handled = true;
        e.SuppressKeyPress = true;
        TryTriggerLocalHotkey((int)e.KeyCode, boundId);
    }
}
