# 本地游戏刮削流程原型

独立脚本，还没有接进游戏库。用来在真实游戏文件夹上调准规则，确定以后游戏库里的刮削模块怎么做。

## 六步流程

1. **收集线索**（代码）：exe 文件名、exe 文件说明 / 产品名 / 公司名、引擎指纹（KIRIKIRI、CatSystem2、BGI、Artemis、Siglus、YU-RIS、NScripter、AI6WIN、Ren'Py、RPG Maker、Unity、Unreal），以及现成编号（`steam_appid.txt`、GOG 的 info 文件、文件夹名里的 RJ 号和 `(v12345)`）。没有游戏程序的文件夹（图片、压缩包）跳过。
2. **名称清洗**（规则；填了 AI key 时由 AI 补充各语言标题）：全角转半角，去掉标签、版本号、汉化 / 硬盘 / Crack 这类词；去版本词（10周年、PE、序章）另生成一个候选名；续作标记（数字、Vol、SS、FD、+、Plus、II）保留。exe 文件说明和 exe 文件名也作为候选名。
3. **查数据库**（代码）：视觉小说和引擎不明的查 VNDB；所有游戏都查 Steam 国区和美区；拉丁字母名再查 SteamGridDB 和 LaunchBox 本地索引。
4. **判定**（规则；填了 key 时由 AI 在候选里选，代码复核）：
   - 完全一致 100 分，去版本词后一致 90 分，去 Vol / 第 N 卷后一致 90 分，包含 75 分，前缀 62 分，其余按相似度最多 80 分。
   - 硬规则：续作标记对不上的，最多 40 分；只靠短 exe 文件名（少于 8 个字符）匹配的，最多 70 分。
   - 多个名字都指向同一款的优先；匹配用的名字越长越优先；开发商和 exe 里的公司名一致加 5 分。
   - 90 分以上并且没有同分的对手才自动写入；60–89 分进待确认；更低算没找到。
   - AI 选定的结果，要和文件夹名、exe 文件说明或 AI 给的标题达到 75 分以上，才会自动写入。
5. **按编号取资料和图**（代码）：Steam 中文商店资料 → VNDB（原名、开发商、日期）→ Bangumi（用日文原名精确匹配，取中文简介）；图片按 Steam 官方 → SteamGridDB（用英文名 / 罗马音精确匹配）→ VNDB 封面和截图（过滤成人内容）。每个字段记下来源。
6. **编号表**：输出里的 `id_table`，每款记下 Steam / VNDB / SteamGridDB / Bangumi 编号。以后重刮直接从第 5 步开始。

## 运行

```
python scrape_proto.py D:\gal --out results.json --cache cache.json --launchbox <LaunchBox windows.json> [--no-ai] [--only 关键字]
```

AI（可选，OpenAI 兼容接口，例如 DeepSeek、通义千问、OpenAI）：

```
PLAYRAIL_AI_BASE_URL=https://api.deepseek.com/v1
PLAYRAIL_AI_KEY=...
PLAYRAIL_AI_MODEL=deepseek-chat
```

AI 只返回名字和编号，不写任何资料文字。没设这三个变量时，AI 那两步自动跳过。
