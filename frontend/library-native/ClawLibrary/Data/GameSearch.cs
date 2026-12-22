// 游戏搜索的匹配和排序（12-22 jinyu：想要像谷歌 / 百度那样，记得个大概也能搜到）。全部在本机算，断网一样用。
// 每款游戏一组名字（显示名、原名、各语言名、别名简称），搜什么都和这组名字比，取最好的一次：
//   整名 > 开头 > 中间一段 > 拼音 / 首字母 / 英文缩写 > 简称（怪猎 ↔ 怪物猎人，两个方向）> 同音、平翘舌 / 前后鼻音不分 > 打错一两个字 > 开发商。
// 拼音、繁转简都用 Windows 自带的（icu.dll、LCMapStringEx），不带字典文件。这个文件不碰界面，tests/GameSearch 直接引用。
using System.Runtime.InteropServices;
using System.Text;

namespace ClawLibrary.Data;

public sealed class GameSearch
{
    /// <summary>Names：第一个是显示名。Extra：开发商这类，只在名字都对不上时算。Bonus：0–1，最近玩过 / 装着的靠前（只在差不多时起作用）。</summary>
    public sealed record Doc(string Id, IEnumerable<string?> Names, string? Extra, double Bonus, IEnumerable<string>? Tags = null);

    private sealed class Name
    {
        public required string Text;          // 归一化后去掉空格标点
        public required HashSet<int> Starts;  // 词首（空格 / 标点后、汉字、文字种类换了的地方）
        public required string Initials;      // 英文各词首字母（数字整个留下）：mhw、rdr2
        public required string[] Syl;         // 每个字的拼音；非汉字 = 它自己
        public required string Py, PyLoose, PyHead;   // 全拼、模糊音全拼、声母首字母
        public required HashSet<int> PyStarts, LooseStarts;
        public required string Rom;           // 罗马音写法统一后的样子（长音、shi / si 不分），4 个字母以上才有
        public required HashSet<int> RomStarts;
        public required bool Cjk;
        public double Weight;
    }

    private sealed class Entry { public required string Id; public required List<Name> Names; public required string Extra; public required List<string> Tags; public double Bonus; public int Order; }

    private readonly List<Entry> _all = new();
    private readonly HashSet<string> _tags;

    public GameSearch(IEnumerable<Doc> docs)
    {
        foreach (var d in docs)
        {
            var names = new List<Name>();
            var seen = new HashSet<string>();
            bool first = true;
            foreach (var raw in d.Names.Concat(d.Names.SelectMany(n => Nicknames(n)).ToList()))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var n = Parse(raw);
                if (n.Text.Length > 0 && seen.Add(n.Text)) { n.Weight = first ? 1 : 0.97; names.Add(n); }
                // 纯假名的名字多一个罗马音：モンスターハンター → monsutahanta
                if (n.Text.Any(Kana) && !n.Cjk && Parse(Latin.Kana(Normalize(raw))) is { Text.Length: > 2 } rom && seen.Add(rom.Text)) { rom.Weight = 0.95; names.Add(rom); }
                first = false;
            }
            _all.Add(new Entry { Id = d.Id, Names = names, Extra = Parse(d.Extra ?? "").Text, Tags = (d.Tags ?? Array.Empty<string>()).Select(t => Parse(t).Text).ToList(), Bonus = d.Bonus, Order = _all.Count });
        }
        _tags = _all.SelectMany(e => e.Tags).ToHashSet();
    }

    public List<string> Find(string query, int max = 60) => Ranked(query).Take(max).Select(r => r.Id).ToList();

    public List<(string Id, double Score)> Ranked(string query)
    {
        var q = Parse(query);
        if (q.Text.Length == 0) return new();
        // 空格分开的几个词：可以分别落在不同的名字上（monster world、怪猎 世界）
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Parse).Where(w => w.Text.Length > 0).ToList();
        var hits = new List<(Entry E, double S)>();
        var tags = TagQuery(q.Text);
        foreach (var e in _all)
        {
            double s = Best(q, e.Names);
            if (words.Count > 1)
            {
                double low = double.MaxValue;
                foreach (var w in words) low = Math.Min(low, Best(w, e.Names));
                s = Math.Max(s, low * 0.95);
            }
            if (s <= 0 && q.Text.Length >= 2 && e.Extra.Contains(q.Text, StringComparison.Ordinal)) s = 300;
            // 按类型找：「赛车」「种田游戏」「僵尸射击」；标签越靠前（越能代表这款游戏）越靠前
            if (s < 560 && tags.Count > 0)
            {
                int far = 0;
                foreach (var alt in tags) { int at = e.Tags.FindIndex(alt.Contains); if (at < 0) { far = -1; break; } far = Math.Max(far, at); }
                if (far >= 0) s = Math.Max(s, 560 - Math.Min(19, far));
            }
            if (s > 0) hits.Add((e, s));
        }
        if (hits.Count == 0) return Pieces(q);
        // 有对得很准的就不把「可能打错字」「开发商」那些凑进来
        double top = hits.Max(h => h.S), floor = top >= 700 ? 540 : top >= 540 ? 400 : top * 0.6;
        return hits.Where(h => h.S >= floor).OrderByDescending(h => h.S + h.E.Bonus * 30).ThenBy(h => h.E.Order).Select(h => (h.E.Id, h.S)).ToList();
    }

    /// <summary>整句对不上时，看搜的话有多大一部分是由某个名字里的几段拼出来的（联机饥荒、死亡搁浅导演剪辑版）：短的至少六成、四个字以上至少四成，盖得越多越靠前。</summary>
    private List<(string Id, double Score)> Pieces(Name q)
    {
        string a = q.Text;
        if (a.Length < 4) return new();
        int Covered(string b)
        {
            int sum = 0;
            for (int i = 0; i < a.Length;)
            {
                int len = 0;
                while (i + len < a.Length && b.Contains(a.Substring(i, len + 1), StringComparison.Ordinal)) len++;
                bool han = len > 0 && a[i] >= 0x2E80;
                if (len >= (han ? 2 : 4) && (han || q.Starts.Contains(i))) { sum += len; i += len; } else i++;
            }
            return sum;
        }
        var hits = _all.Select(e => (E: e, C: e.Names.Count == 0 ? 0 : e.Names.Max(n => Covered(n.Text)))).Where(h => h.C >= 4 || h.C >= 3 && q.Cjk).Where(h => h.C * 10 >= a.Length * (h.C >= 4 ? 4 : 6)).ToList();
        if (hits.Count == 0) return new();
        int top = hits.Max(h => h.C);
        return hits.Where(h => h.C == top).OrderByDescending(h => h.E.Bonus).ThenBy(h => h.E.Order).Select(h => (h.E.Id, 200 + 100.0 * h.C / a.Length)).ToList();
    }

    /// <summary>口语里的类型 → Steam 商店标签。</summary>
    private static readonly Dictionary<string, string[]> TagWords = new()
    {
        ["种田"] = new[] { "农场模拟", "农业", "农场管理" }, ["赛车"] = new[] { "竞速", "驾驶" }, ["修仙"] = new[] { "仙侠" }, ["吃鸡"] = new[] { "大逃杀" }, ["枪战"] = new[] { "射击" },
        ["打枪"] = new[] { "射击" }, ["肉鸽"] = new[] { "类rogue", "轻度rogue", "动作类rogue" }, ["rogue"] = new[] { "类rogue", "轻度rogue", "动作类rogue" }, ["魂类"] = new[] { "类魂系列" }, ["类魂"] = new[] { "类魂系列" },
        ["恋爱"] = new[] { "恋爱模拟", "爱情" }, ["gal"] = new[] { "视觉小说" }, ["galgame"] = new[] { "视觉小说" }, ["美少女"] = new[] { "视觉小说" }, ["解密"] = new[] { "解谜" }, ["益智"] = new[] { "解谜" }, ["双人"] = new[] { "本地合作", "在线合作", "合作" },
        ["联机"] = new[] { "多人", "在线合作" }, ["做饭"] = new[] { "烹饪" }, ["格斗"] = new[] { "格斗", "2d格斗", "3d格斗" }, ["恐怖"] = new[] { "恐怖", "心理恐怖", "生存恐怖" }, ["rpg"] = new[] { "角色扮演", "动作角色扮演", "日系角色扮演" },
        ["fps"] = new[] { "第一人称射击" }, ["moba"] = new[] { "多人在线战术竞技" }, ["银河城"] = new[] { "类银河战士恶魔城" }, ["二次元"] = new[] { "动漫" }, ["卡牌"] = new[] { "卡牌游戏", "卡牌战斗" }, ["像素"] = new[] { "像素图形" },
    };

    /// <summary>搜的话整个由类型词拼成时，返回每个词对应的标签（都要有）；否则空。</summary>
    private List<HashSet<string>> TagQuery(string q)
    {
        foreach (var tail in new[] { "的游戏", "类游戏", "游戏" }) if (q.Length > tail.Length + 1 && q.EndsWith(tail, StringComparison.Ordinal)) { q = q[..^tail.Length]; break; }
        List<HashSet<string>>? Go(int i)
        {
            if (i == q.Length) return new();
            for (int len = q.Length - i; len >= 2; len--)
            {
                string w = q.Substring(i, len);
                var set = new HashSet<string>();
                if (_tags.Contains(w)) set.Add(w);
                if (TagWords.TryGetValue(w, out var more)) set.UnionWith(more);
                if (set.Count > 0 && Go(i + len) is { } rest) { rest.Insert(0, set); return rest; }
            }
            return null;
        }
        return Go(0) ?? new();
    }

    private static double Best(Name q, List<Name> names)
    {
        double best = 0;
        foreach (var n in names) best = Math.Max(best, Score(q, n) * n.Weight);
        return best;
    }

    // ---------------- 一个搜索词对一个名字 ----------------

    private static double Score(Name q, Name n)
    {
        string a = q.Text, b = n.Text;
        if (a == b) return 1000;
        double near = 40.0 * Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length);   // 长度越接近越靠前
        int at = IndexAt(b, a, n.Starts);
        if (at == 0) return 900 + near;
        if (at > 0) return 820 + near;
        bool word = q.Cjk || a.Length >= 3;
        if (word && b.Contains(a, StringComparison.Ordinal)) return 700 + near;
        double s = 0;
        if (!q.Cjk)
        {
            // 英文缩写、拼音首字母、全拼
            if (a.Length >= 2 && n.Initials.Length >= 2 && n.Initials.StartsWith(a, StringComparison.Ordinal)) s = Math.Max(s, (n.Initials.Length == a.Length ? 800 : 740) + near);
            if (q.Rom.Length >= 4 && n.Rom.Length >= 4 && IndexAt(n.Rom, q.Rom, n.RomStarts) is >= 0 and var rp) s = Math.Max(s, (rp == 0 ? 680 : 610) + near);
            if (n.Cjk)
            {
                string pq = a.Replace("lv", "lu").Replace("nv", "nu");
                if (a.Length >= 2)
                {
                    int h = n.PyHead.IndexOf(pq, StringComparison.Ordinal);
                    if (h >= 0 && (h == 0 || a.Length >= 3)) s = Math.Max(s, (h == 0 ? 760 : 640) + near);
                }
                if (a.Length >= 2)
                {
                    int p = IndexAt(n.Py, pq, n.PyStarts);
                    if (p >= 0) s = Math.Max(s, (p == 0 ? 780 : 700) + near);
                    string lq = Loose(pq);
                    p = lq.Length >= 3 ? IndexAt(n.PyLoose, lq, n.LooseStarts) : -1;
                    if (p >= 0) s = Math.Max(s, (p == 0 ? 640 : 600) + near);
                    if (a.Length >= 3 && Abbrev(pq, n.Syl)) s = Math.Max(s, 620 + near);   // 全拼和首字母混着打：guaiwlr
                }
            }
        }
        else
        {
            // 简称：怪猎 → 怪物猎人；反过来名字本身是简称：怪物猎人 → 怪猎
            if (a.Length >= 2 && a.Length < b.Length && Sub(a, b, n.Starts) is >= 0 and var gap) s = Math.Max(s, 660 - Math.Min(60, gap * 10) + near);
            if (n.Cjk && b.Length >= 2 && b.Length < a.Length)
            {
                if (a.StartsWith(b, StringComparison.Ordinal)) s = Math.Max(s, 680 + near);
                else if (b[0] == a[0] && Sub(b, a, q.Starts) is >= 0 and var g2) s = Math.Max(s, 620 - Math.Min(60, g2 * 10) + near);
            }
            // 输入法选错字（同音）、平翘舌 / 前后鼻音
            if (n.Cjk && a.Length >= 2)
            {
                int p = IndexAt(n.Py, q.Py, n.PyStarts);
                if (p >= 0) s = Math.Max(s, (p == 0 ? 690 : 640) + near);
                else if ((p = IndexAt(n.PyLoose, q.PyLoose, n.LooseStarts)) >= 0) s = Math.Max(s, (p == 0 ? 600 : 560) + near);
            }
        }
        // 名字整个出现在搜的话里：「艾尔登法环 黄金树」「elden ring dlc」
        if (s < 650 && (n.Cjk ? b.Length >= 3 : b.Length >= 5) && IndexAt(a, b, q.Starts) >= 0) s = Math.Max(s, 650 + near);
        if (s > 0) return s;
        // 打错一两个字：和名字里从词首开始的一段比
        int allow = q.Cjk ? (a.Length >= 6 ? 2 : a.Length >= 3 ? 1 : 0) : a.Length >= 8 ? 2 : a.Length >= 4 ? 1 : 0;
        if (allow > 0)
        {
            int d = Fuzzy(a, b, n.Starts, allow);
            if (d >= 0) s = 520 - 50 * d + near;
            else if (n.Cjk && !q.Cjk && a.Length >= 6 && (d = Fuzzy(a, n.Py, n.PyStarts, allow)) >= 0) s = 500 - 50 * d + near;
        }
        return s;
    }

    /// <summary>needle 从 hay 的某个词首开始出现的位置；没有 = -1。</summary>
    private static int IndexAt(string hay, string needle, HashSet<int> starts)
    {
        if (needle.Length == 0) return -1;
        for (int i = hay.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = i + 1 < hay.Length ? hay.IndexOf(needle, i + 1, StringComparison.Ordinal) : -1)
            if (starts.Contains(i)) return i;
        return -1;
    }

    /// <summary>a 的字按顺序都在 b 里（简称），而且从 b 的开头开始；返回中间跳过几个字，不是 = -1。</summary>
    private static int Sub(string a, string b, HashSet<int> starts)
    {
        if (a[0] != b[0]) return -1;
        int j = 1, last = 0;
        for (int i = 1; i < a.Length; i++)
        {
            while (j < b.Length && b[j] != a[i]) j++;
            if (j >= b.Length || j - last > 4) return -1;   // 简称的字不会隔太远
            last = j++;
        }
        return last + 1 - a.Length;
    }

    /// <summary>每个字打全拼、开头几个字母或只打首字母都行，从第一个字起。</summary>
    private static bool Abbrev(string q, string[] syl)
    {
        bool Go(int i, int k)
        {
            if (i == q.Length) return k >= 2;
            if (k == syl.Length) return false;
            var s = syl[k];
            for (int len = Math.Min(s.Length, q.Length - i); len >= 1; len--)
                if (string.CompareOrdinal(q, i, s, 0, len) == 0 && Go(i + len, k + 1)) return true;
            return false;
        }
        return Go(0, 0);
    }

    /// <summary>q 和 b 中从词首开始的一段最少差几处（错字、漏字、多字、相邻颠倒）；超过 max = -1。</summary>
    private static int Fuzzy(string q, string b, HashSet<int> starts, int max)
    {
        int best = max + 1;
        foreach (int st in starts)
        {
            int len = Math.Min(b.Length - st, q.Length + max);
            if (len < q.Length - max) continue;
            var d = new int[q.Length + 1, len + 1];
            for (int i = 0; i <= q.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= len; j++) d[0, j] = j;
            for (int i = 1; i <= q.Length; i++)
                for (int j = 1; j <= len; j++)
                {
                    char x = q[i - 1], y = b[st + j - 1];
                    int v = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (x == y ? 0 : 1));
                    if (i > 1 && j > 1 && x == b[st + j - 2] && q[i - 2] == y) v = Math.Min(v, d[i - 2, j - 2] + 1);
                    d[i, j] = v;
                }
            for (int j = Math.Max(1, q.Length - max); j <= len; j++) best = Math.Min(best, d[q.Length, j]);
        }
        return best <= max ? best : -1;
    }

    // ---------------- 归一化 ----------------

    private static bool Han(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
    private static bool Kana(char c) => c is >= '\u3040' and <= '\u30ff';

    /// <summary>全角转半角、繁转简、小写、去音标和 ™ ®、标点变空格、罗马数字变阿拉伯数字。</summary>
    internal static string Normalize(string s)
    {
        s = Simplify(s.Replace("™", "").Replace("®", "").Replace("©", "").Normalize(NormalizationForm.FormKC)).ToLowerInvariant();
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Normalize(NormalizationForm.FormD))
        {
            if (c is >= '\u0300' and <= '\u036f' or '\'' or '’') continue;   // é → e；don't → dont
            sb.Append(char.IsLetterOrDigit(c) || char.IsSurrogate(c) || c is '\u3099' or '\u309a' ? c : ' ');
        }
        var words = sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < words.Length; i++)
            words[i] = words[i] switch { "ii" => "2", "iii" => "3", "iv" => "4", "v" => "5", "vi" => "6", "vii" => "7", "viii" => "8", "ix" => "9", "xi" => "11", "xii" => "12", "xiii" => "13", "xiv" => "14", "xv" => "15", "xvi" => "16", var w => w };
        return string.Join(' ', words);
    }

    private static Name Parse(string raw)
    {
        string norm = Normalize(raw);
        var text = new StringBuilder(); var ini = new StringBuilder();
        var starts = new HashSet<int>();
        char prev = ' ';
        static int Kind(char c) => Han(c) ? 1 : Kana(c) ? 2 : char.IsDigit(c) ? 3 : 4;
        foreach (char c in norm)
        {
            if (c == ' ') { prev = c; continue; }
            bool start = prev == ' ' || Han(c) || Kind(c) != Kind(prev);
            if (start) starts.Add(text.Length);
            if (start && !Han(c) && !Kana(c) || char.IsDigit(c)) ini.Append(c);
            text.Append(c);
            prev = c;
        }
        string t = text.ToString();
        var syl = new string[t.Length];
        var py = new StringBuilder(); var loose = new StringBuilder(); var head = new StringBuilder();
        var ps = new HashSet<int>(); var ls = new HashSet<int>();
        for (int i = 0; i < t.Length; i++)
        {
            syl[i] = Han(t[i]) ? Pinyin.Of(t, i) : t[i].ToString();
            if (starts.Contains(i)) { ps.Add(py.Length); ls.Add(loose.Length); }
            py.Append(syl[i]); head.Append(syl[i][0]);
            loose.Append(Han(t[i]) ? Loose(syl[i]) : syl[i]);
        }
        // 罗马音按词统一，词首的位置跟着换算
        var rm = new StringBuilder(); var rs = new HashSet<int>();
        bool latin = t.Length >= 4 && !t.Any(c => c > 0x7f);
        if (latin) foreach (var w in norm.Split(' ')) { rs.Add(rm.Length); rm.Append(RomLoose(w)); }
        return new Name { Rom = rm.ToString(), RomStarts = rs, Text = t, Starts = starts, Initials = ini.ToString(), Syl = syl, Py = py.ToString(), PyLoose = loose.ToString(), PyHead = head.ToString(), PyStarts = ps, LooseStarts = ls, Cjk = t.Any(Han) };
    }

    /// <summary>罗马音的几种写法归成一种：长音不分（ou / oo / oh → o），shi = si、tsu = tu、fu = hu、ja = zya，mb = nb。</summary>
    private static string RomLoose(string s)
    {
        foreach (var (a, b) in Rom) s = s.Replace(a, b);
        return s;
    }
    private static readonly (string, string)[] Rom =
    {
        ("ou", "o"), ("oo", "o"), ("uu", "u"), ("shi", "si"), ("sh", "sy"), ("chi", "ti"), ("tchi", "tti"), ("ch", "ty"), ("tsu", "tu"), ("fu", "hu"),
        ("ji", "zi"), ("ja", "zya"), ("ju", "zyu"), ("jo", "zyo"), ("mb", "nb"), ("mp", "np"), ("wo", "o"),
    };

    /// <summary>平翘舌、前后鼻音不分。</summary>
    private static string Loose(string py) => py.Replace("zh", "z").Replace("ch", "c").Replace("sh", "s").Replace("ang", "an").Replace("eng", "en").Replace("ing", "in");

    private static string Simplify(string s)
    {
        if (!s.Any(Han)) return s;
        var buf = new char[s.Length * 2];
        int n = LCMapStringEx("zh-CN", 0x02000000 /* LCMAP_SIMPLIFIED_CHINESE */, s, s.Length, buf, buf.Length, 0, 0, 0);
        return n > 0 ? new string(buf, 0, n) : s;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int LCMapStringEx(string locale, uint flags, string src, int srcLen, [Out] char[] dst, int dstLen, nint version, nint reserved, nint sort);

    // ---------------- 圈内叫法 ----------------

    /// <summary>查不到别名数据时也认得的叫法：名字里有左边任意一个，就多出右边这些名字（后面的「世界」「2」照样接上）。</summary>
    private static readonly (string[] In, string[] Add)[] Nick =
    {
        (new[] { "怪物猎人", "monster hunter" }, new[] { "怪猎", "猛汉", "mh", "モンハン" }),
        (new[] { "艾尔登法环", "elden ring" }, new[] { "老头环", "法环" }),
        (new[] { "荒野大镖客", "red dead redemption" }, new[] { "大表哥", "大镖客" }),
        (new[] { "侠盗猎车手", "grand theft auto" }, new[] { "给他爱", "gta" }),
        (new[] { "黑神话", "black myth" }, new[] { "黑猴", "黑悟空" }),
        (new[] { "赛博朋克 2077", "cyberpunk 2077" }, new[] { "2077", "赛博朋克" }),
        (new[] { "使命召唤", "call of duty" }, new[] { "cod" }),
        (new[] { "反恐精英", "counter strike" }, new[] { "cs" }),
        (new[] { "刺客信条", "assassins creed" }, new[] { "ac" }),
        (new[] { "最终幻想", "final fantasy" }, new[] { "ff", "太空战士" }),
        (new[] { "生化危机", "resident evil", "biohazard" }, new[] { "生化", "恶灵古堡", "re" }),
        (new[] { "黑暗之魂", "dark souls" }, new[] { "黑魂" }),
        (new[] { "只狼", "sekiro" }, new[] { "隻狼", "影逝二度" }),
        (new[] { "女神异闻录", "persona" }, new[] { "p" }),
        (new[] { "巫师", "the witcher" }, new[] { "猎魔人" }),
        (new[] { "文明", "civilization" }, new[] { "civ" }),
        (new[] { "幻兽帕鲁", "palworld" }, new[] { "帕鲁" }),
        (new[] { "博德之门", "baldurs gate" }, new[] { "博德", "bg" }),
        (new[] { "鬼泣", "devil may cry" }, new[] { "dmc" }),
        (new[] { "极限竞速 地平线", "forza horizon" }, new[] { "地平线", "fh" }),
        (new[] { "双人成行", "it takes two" }, new[] { "双人成行" }),
        (new[] { "空洞骑士", "hollow knight" }, new[] { "小骑士" }),
        (new[] { "泰拉瑞亚", "terraria" }, new[] { "泰拉" }),
        (new[] { "饥荒", "dont starve" }, new[] { "饥荒" }),
        (new[] { "战神", "god of war" }, new[] { "奎爷" }),
        (new[] { "死亡搁浅", "death stranding" }, new[] { "送快递" }),
        (new[] { "星露谷物语", "stardew valley" }, new[] { "星露谷" }),
        (new[] { "欧洲卡车模拟", "euro truck simulator" }, new[] { "欧卡" }),
        (new[] { "求生之路", "left 4 dead" }, new[] { "l4d" }),
        (new[] { "无人深空", "no mans sky" }, new[] { "无人深空" }),
        (new[] { "真三国无双", "dynasty warriors" }, new[] { "三国无双" }),
        (new[] { "死或生", "dead or alive" }, new[] { "doa" }),
        (new[] { "辐射", "fallout" }, new[] { "辐射" }),
        (new[] { "人中之龙", "如龙", "yakuza", "like a dragon", "龍が如く" }, new[] { "ryu ga gotoku" }),
        (new[] { "弹丸论破", "danganronpa" }, new[] { "弹丸" }),
        (new[] { "植物大战僵尸", "plants vs zombies" }, new[] { "pvz" }),
        (new[] { "古墓丽影", "tomb raider" }, new[] { "古墓" }),
        (new[] { "孤岛惊魂", "far cry" }, new[] { "孤岛惊魂" }),
        (new[] { "全面战争", "total war" }, new[] { "全战" }),
        (new[] { "塞尔达传说", "the legend of zelda" }, new[] { "塞尔达", "zelda" }),
        (new[] { "小丑牌", "balatro" }, new[] { "小丑牌" }),
        (new[] { "杀戮尖塔", "slay the spire" }, new[] { "尖塔" }),
    };

    private static readonly (string[] In, string[] Add)[] NickNorm = Nick.Select(n => (n.In.Select(Normalize).ToArray(), n.Add)).ToArray();

    private static IEnumerable<string> Nicknames(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) yield break;
        string t = Normalize(name);
        foreach (var (ins, add) in NickNorm)
            // 名字自己就是简称（怪猎：荒野）也认
            foreach (var i in ins.Concat(add.Where(x => x.Length >= 2 && x.All(Han))))
            {
                if (!t.StartsWith(i, StringComparison.Ordinal)) continue;
                string rest = t[i.Length..].Trim();
                if (!Han(i[^1]) && rest.Length > 0 && t[i.Length] != ' ') continue;
                foreach (var a in add) yield return rest.Length > 0 ? a + " " + rest : a;
                // 同一个系列的中英文名也互相认：monster hunter ↔ 怪物猎人
                foreach (var o in ins) if (o != i) yield return rest.Length > 0 ? o + " " + rest : o;
                break;
            }
    }
}

/// <summary>假名 → 罗马音，用 Windows 自带的 ICU。</summary>
internal static class Latin
{
    private static readonly object Gate = new();
    private static nint _t;
    private static bool _tried;

    public static string Kana(string s)
    {
        lock (Gate)
        {
            if (!_tried) { _tried = true; _t = Icu.Open("Katakana-Latin; Hiragana-Latin; Latin-ASCII"); }
            return Icu.Run(_t, s);
        }
    }
}

internal static class Icu
{
    public static nint Open(string id)
    {
        try { nint t = utrans_openU(id, -1, 0, 0, 0, 0, out int e); return e > 0 ? 0 : t; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    public static string Run(nint t, string s)
    {
        if (t == 0 || s.Length == 0) return "";
        var b = new char[s.Length * 6 + 16];
        s.CopyTo(0, b, 0, s.Length);
        int len = s.Length, limit = s.Length;
        utrans_transUChars(t, b, ref len, b.Length, 0, ref limit, out int st);
        return st > 0 ? "" : new string(b, 0, len).Trim().ToLowerInvariant();
    }

    [DllImport("icu.dll", CharSet = CharSet.Unicode)]
    private static extern nint utrans_openU(string id, int idLen, int dir, nint rules, int rulesLen, nint parseError, out int status);
    [DllImport("icu.dll", CharSet = CharSet.Unicode)]
    private static extern void utrans_transUChars(nint t, [In, Out] char[] text, ref int len, int cap, int start, ref int limit, out int status);
}

/// <summary>汉字 → 不带声调的拼音，用 Windows 自带的 ICU；游戏名里常见的多音字按词改正。</summary>
internal static class Pinyin
{
    private static readonly Dictionary<char, string> Cache = new();
    private static nint _t;
    private static bool _tried;

    private static readonly (string Word, int At, string Py)[] Fix =
    {
        ("重生", 0, "chong"), ("重制", 0, "chong"), ("重启", 0, "chong"), ("重返", 0, "chong"), ("重逢", 0, "chong"), ("重装", 0, "chong"), ("重聚", 0, "chong"),
        ("成长", 1, "zhang"), ("长大", 0, "zhang"), ("队长", 1, "zhang"), ("音乐", 1, "yue"), ("乐队", 0, "yue"), ("乐章", 0, "yue"), ("乐团", 0, "yue"),
        ("银行", 1, "hang"), ("水浒传", 2, "zhuan"), ("外传", 1, "zhuan"), ("列传", 1, "zhuan"), ("英雄传", 2, "zhuan"), ("剑侠传", 2, "zhuan"), ("奇侠传", 2, "zhuan"),
        ("宝藏", 1, "zang"), ("西藏", 1, "zang"), ("子弹", 1, "dan"), ("弹丸", 0, "dan"), ("炸弹", 1, "dan"), ("弹幕", 0, "dan"), ("王朝", 1, "chao"), ("朝代", 0, "chao"),
        ("首都", 1, "du"), ("都市", 0, "du"), ("古都", 1, "du"), ("魔都", 1, "du"), ("人参", 1, "shen"), ("角色", 0, "jue"), ("模样", 0, "mu"), ("地狱", 0, "di"),
    };

    public static string Of(string s, int i)
    {
        foreach (var (w, at, py) in Fix)
            if (w[at] == s[i] && i >= at && string.CompareOrdinal(s, i - at, w, 0, w.Length) == 0) return py;
        lock (Cache)
        {
            if (!Cache.TryGetValue(s[i], out var v)) Cache[s[i]] = v = Convert(s[i]);
            return v;
        }
    }

    private static string Convert(char c)
    {
        if (!_tried) { _tried = true; _t = Icu.Open("Han-Latin; Latin-ASCII"); }
        string r = Icu.Run(_t, c.ToString());
        return r.Length > 0 && r.All(char.IsAsciiLetter) ? r : c.ToString();
    }
}
