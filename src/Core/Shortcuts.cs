using System.Collections.Generic;
using System.Linq;

namespace Reusual.Core
{
    public sealed class ShortcutInfo
    {
        public ShortcutInfo(string keys, string description, string sidebarKeys = null, string sidebarText = null, int sidebarPriority = 99)
        {
            Keys = keys;
            Description = description;
            SidebarKeys = sidebarKeys;
            SidebarText = sidebarText;
            SidebarPriority = sidebarPriority;
        }

        /// <summary>完整写法，如 "Ctrl + Shift + L"。</summary>
        public string Keys { get; }
        public string Description { get; }
        /// <summary>侧边栏中的紧凑写法；为 null 时不在侧边栏显示。</summary>
        public string SidebarKeys { get; }
        public string SidebarText { get; }
        /// <summary>侧边栏空间不足时按此顺序保留（数字越小越重要）。</summary>
        public int SidebarPriority { get; }
        /// <summary>侧边栏中逐个绘制成键帽的按键，如 ["Ctrl", "R"]。</summary>
        public string[] SidebarKeyParts => SidebarKeys?.Split('+') ?? new string[0];
        public bool InSidebar => SidebarKeys != null;
    }

    /// <summary>快捷键清单：侧边栏、F1 对话框、设置页共用同一份数据。</summary>
    public static class ShortcutCatalog
    {
        public static readonly IReadOnlyList<ShortcutInfo> All = new[]
        {
            new ShortcutInfo("F5", "诊断当前页（概览页为全面体检）", "F5", "诊断 / 体检", 1),
            new ShortcutInfo("Ctrl + R", "一键修复当前页（概览页为修复全部）", "Ctrl+R", "一键修复", 2),
            new ShortcutInfo("Ctrl + K", "打开命令面板，输入“清队列”“修蓝牙”等直接执行", "Ctrl+K", "命令面板", 2),
            new ShortcutInfo("Ctrl + 1 … 8", "切换页面：概览 / 蓝牙 / 打印机 / 共享打印 / 时间线 / 驱动 / 日志 / 设置", "Ctrl+1…8", "切换页面", 3),
            new ShortcutInfo("Ctrl + E", "导出 HTML 诊断报告", "Ctrl+E", "导出报告", 6),
            new ShortcutInfo("Ctrl + S", "保存日志", "Ctrl+S", "保存日志", 8),
            new ShortcutInfo("Ctrl + T", "切换亮色 / 暗色", "Ctrl+T", "切换主题", 7),
            new ShortcutInfo("Ctrl + Shift + L", "清空日志"),
            new ShortcutInfo("Tab / Shift + Tab", "在控件间移动焦点，Enter / Space 执行", "Tab", "移动焦点", 4),
            new ShortcutInfo("Enter / Space", "执行当前焦点所在的按钮或开关", "Enter", "执行 / 切换", 5),
            new ShortcutInfo("Esc", "关闭对话框或命令面板"),
            new ShortcutInfo("Ctrl + Alt + R", "后台守护弹出提醒时，在任何软件里按下即可开始修复"),
            new ShortcutInfo("F1", "显示快捷键帮助", "F1", "全部快捷键", 0),
        };

        public static IEnumerable<ShortcutInfo> Sidebar => All.Where(s => s.InSidebar);
    }
}
