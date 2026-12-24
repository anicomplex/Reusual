using System;
using System.Linq;

namespace Reusual.Core
{
    /// <summary>
    /// 命令面板的匹配规则：中文标题、同义词、拼音首字母（“清空打印队列”可以输入 qkdl 或 清队列）。
    /// </summary>
    public static class PaletteMatcher
    {
        /// <summary>返回 0 表示不匹配；分数越高越靠前。keywords 用空格分隔。</summary>
        public static int Score(string query, string title, string keywords)
        {
            var q = Normalize(query);
            if (q.Length == 0) return 1;
            var t = Normalize(title);
            if (t == q) return 100;
            if (t.StartsWith(q, StringComparison.Ordinal)) return 90;
            var words = (keywords ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).ToArray();
            if (words.Any(w => w == q)) return 85;
            if (t.Contains(q)) return 80;
            if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 70;
            if (words.Any(w => w.Contains(q))) return 55;
            // 跳字匹配：“清队列” → “清空打印队列”；至少两个字，避免单字母乱配
            if (q.Length >= 2 && IsSubsequence(q, t)) return 45;
            return 0;
        }

        private static string Normalize(string s)
            => new string((s ?? "").Where(c => !char.IsWhiteSpace(c) && c != '·' && c != '-').Select(char.ToLowerInvariant).ToArray());

        private static bool IsSubsequence(string q, string t)
        {
            int i = 0;
            foreach (var c in t) if (i < q.Length && c == q[i]) i++;
            return i == q.Length;
        }
    }
}
