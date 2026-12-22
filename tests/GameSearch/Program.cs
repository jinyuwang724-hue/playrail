// dotnet run：用固定的一组游戏检查搜索（断网可跑）。
// dotnet run -- live <search-names.json 路径> 词…：用本机 Steam 库试搜（会联网补别名）。
using System.Diagnostics;
using ClawLibrary.Data;
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length > 1 && args[0] == "live")
{
    var root = Steam.Root()!;
    var apps = Steam.ReadOwnedApps(root).Where(a => a.Type.Equals("game", StringComparison.OrdinalIgnoreCase)).ToList();
    var sw = Stopwatch.StartNew();
    var local = Steam.LocalizedNames(root, apps.Select(a => a.Id).ToHashSet());
    Console.WriteLine($"{apps.Count} games, steam names {sw.ElapsedMilliseconds} ms");
    sw.Restart();
    bool ok = await SearchNames.FillAsync(args[1], apps.Select(a => new SearchNames.Query(a.Id, a.Name, a.Id, null)).ToList());
    Console.WriteLine($"fill {ok} {sw.ElapsedMilliseconds} ms, with aliases {apps.Count(a => SearchNames.Of(args[1], a.Id).Count > 0)}");
    sw.Restart();
    await SearchNames.FillTagsAsync(args[1] + ".tags"); var tags = SearchNames.Tags(args[1] + ".tags");
    var gs = new GameSearch(apps.Select(a => new GameSearch.Doc(a.Id, new[] { a.Name }.Concat(local.GetValueOrDefault(a.Id).Names ?? new()).Concat(SearchNames.Of(args[1], a.Id)), a.Developer, 0,
        (local.GetValueOrDefault(a.Id).Tags ?? new()).Select(t => tags.GetValueOrDefault(t)).OfType<string>())));
    Console.WriteLine($"index {sw.ElapsedMilliseconds} ms");
    var byId = apps.ToDictionary(a => a.Id, a => a.Name);
    if (args.Length == 3 && File.Exists(args[2]))   // 一批真实搜法（real-queries.txt）：统计排第一 / 前五的比例
    {
        int one = 0, five = 0, n = 0; double worst = 0;
        foreach (var line in File.ReadLines(args[2]).Where(l => l.Contains('|') && l[0] != '#'))
        {
            var c = line.Split('|'); var want = c[2].Split(',');
            sw.Restart(); var r = gs.Ranked(c[1]); worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
            int at = r.FindIndex(x => want.Contains(x.Id));
            n++; if (at == 0) one++; if (at is >= 0 and < 5) five++;
            Console.WriteLine($"{(at < 0 ? "-" : (at + 1).ToString())}|{c[0]}|{c[1]}|{string.Join(" / ", r.Take(3).Select(x => $"{byId[x.Id]} {x.Score:0}"))}");
        }
        Console.WriteLine($"queries {n}, first {one}, top5 {five}, slowest {worst:0.0} ms");
        return 0;
    }
    foreach (var q in args.Skip(2))
    {
        sw.Restart(); var r = gs.Ranked(q); double ms = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"[{q}] {r.Count} ({ms:0.0} ms): " + string.Join(" | ", r.Take(6).Select(x => $"{byId[x.Id]} {x.Score:0}")));
    }
    if (args.Length == 2) foreach (var a in apps) Console.WriteLine($"{a.Id} {a.Name}  <- {string.Join(" / ", (local.GetValueOrDefault(a.Id).Names ?? new()).Concat(SearchNames.Of(args[1], a.Id)).Distinct())}");
    return 0;
}

string[][] games =
{
    new[] { "怪物猎人：世界", "Monster Hunter: World" }, new[] { "怪物猎人：崛起", "MONSTER HUNTER RISE" }, new[] { "怪猎：荒野" }, new[] { "艾尔登法环", "ELDEN RING" },
    new[] { "Red Dead Redemption 2", "荒野大镖客：救赎 2" }, new[] { "赛博朋克 2077", "Cyberpunk 2077" }, new[] { "黑神话：悟空", "Black Myth: Wukong" },
    new[] { "Grand Theft Auto V" }, new[] { "Counter-Strike 2" }, new[] { "星露谷物语", "Stardew Valley" }, new[] { "空洞骑士", "Hollow Knight" },
    new[] { "Hades II" }, new[] { "使命召唤®", "Call of Duty®" }, new[] { "酒鬼女神的酒诡" }, new[] { "千恋＊万花", "Senren＊Banka" }, new[] { "最终幻想 VII 重制版", "FINAL FANTASY VII REMAKE" },
    new[] { "Lossless Scaling" }, new[] { "Wallpaper Engine：壁纸引擎" }, new[] { "魔物獵人 物語" }, new[] { "Pokémon Showdown" }, new[] { "魔法使之夜", "Mahoutsukai no Yoru" }, new[] { "塞尔达传说", "ゼルダのでんせつ" },
};
var s = new GameSearch(games.Select((g, i) => new GameSearch.Doc(i.ToString(), g, i == 0 ? "CAPCOM" : null, 0)));
int bad = 0;
void Check(string q, params string[] want)   // 前几名依次是这些（开头匹配）
{
    var r = s.Ranked(q);
    var got = r.Select(x => games[int.Parse(x.Id)][0]).ToList();
    bool ok = want.Length == 0 ? got.Count == 0 : got.Count >= want.Length && got.Take(want.Length).ToHashSet().SetEquals(want) && got[0] == want[0];
    if (!ok) bad++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {q} -> {string.Join(" | ", r.Take(5).Select(x => $"{games[int.Parse(x.Id)][0]} {x.Score:0}"))}");
}
const string W = "怪物猎人：世界", R = "怪物猎人：崛起", L = "怪猎：荒野";
Check("怪物猎人", W, R, L); Check("怪猎", L, W, R); Check("怪猎世界", W); Check("怪物猎人荒野", L); Check("怪猎 世界", W); Check("世界", W);
Check("guaiwulieren", W, R); Check("gwlr", W, R); Check("guaiwlr", W, R); Check("gwlrsj", W); Check("怪物列人", W, R); Check("怪物猎入", W, R); Check("guaiwuliern", W, R);
Check("monster hunter", W, R, L); Check("mhw", W); Check("mhr", R); Check("monstr hunter", W, R); Check("monster world", W); Check("魔物獵人", "魔物獵人 物語");
Check("老头环", "艾尔登法环"); Check("法环", "艾尔登法环"); Check("elden", "艾尔登法环"); Check("eldenring", "艾尔登法环"); Check("aierdeng", "艾尔登法环"); Check("艾尔登法环 黄金树", "艾尔登法环"); Check("艾尔登法還", "艾尔登法环");
Check("大表哥", "Red Dead Redemption 2"); Check("大表哥2", "Red Dead Redemption 2"); Check("rdr2", "Red Dead Redemption 2"); Check("荒野大镖客", "Red Dead Redemption 2");
Check("gta", "Grand Theft Auto V"); Check("gta5", "Grand Theft Auto V"); Check("侠盗猎车手", "Grand Theft Auto V"); Check("2077", "赛博朋克 2077"); Check("黑猴", "黑神话：悟空"); Check("wukong", "黑神话：悟空");
Check("cs2", "Counter-Strike 2"); Check("cod", "使命召唤®"); Check("星露谷", "星露谷物语"); Check("xinglugu", "星露谷物语"); Check("星路谷", "星露谷物语"); Check("kongdongqishi", "空洞骑士"); Check("hollow knigt", "空洞骑士");
Check("hades 2", "Hades II"); Check("千恋万花", "千恋＊万花"); Check("最终幻想7", "最终幻想 VII 重制版"); Check("ff7", "最终幻想 VII 重制版"); Check("chongzhi", "最终幻想 VII 重制版"); Check("pokemon", "Pokémon Showdown");
Check("mahotsukai", "魔法使之夜"); Check("mahoutukai no yoru", "魔法使之夜"); Check("zeruda", "塞尔达传说"); Check("ゼルダ", "塞尔达传说"); Check("densetsu", "塞尔达传说"); Check("saierda", "塞尔达传说"); Check("capcom", W); Check("不存在的游戏名"); Check("zzzz"); Check("！？");
Console.WriteLine(bad == 0 ? "all passed" : $"{bad} failed");
return bad;
